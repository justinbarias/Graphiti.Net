namespace Graphiti.SqlServer;

using System.Globalization;
using Graphiti.Core;
using Graphiti.Core.Driver;
using Graphiti.Core.Search;
using Graphiti.PyCompat;
using Microsoft.Data.SqlClient;

/// <summary>The search statements of the store.</summary>
internal sealed partial class SqlServerStore
{
    /// <summary>Gets or sets the longest time that a full-text search waits for the index, in milliseconds.</summary>
    internal int FullTextWaitMilliseconds
    {
        get => Db.FullTextWaitMilliseconds;
        set => Db.FullTextWaitMilliseconds = value;
    }

    /// <summary>
    /// Gets or sets a value that selects the exact-term form of the full-text search, which is the default. The
    /// exact-term form is <c>CONTAINSTABLE</c> with each word of the query in quotes and <c>OR</c> between them. It
    /// finds only the words of the query, as Lucene does. The other form is <c>FREETEXTTABLE</c>, which ranks with
    /// BM25 and also finds other forms of a word ("shoe" for "shoes"). The memory that SQL Server uses for one
    /// <c>FREETEXTTABLE</c> query grows with the count of words in the query: 123 MB for 100 words in the
    /// measurement of plan 0008. The parallel searches of one episode then use up the memory of the server.
    /// </summary>
    internal bool FullTextExactTerms { get; set; } = true;

    // ------------------------------------------------------------------ filters

    private sealed class Filter
    {
        internal List<string> Clauses { get; } = [];

        internal List<SqlParameter> Parameters { get; } = [];

        private readonly HashSet<string> names = new(StringComparer.Ordinal);

        internal void Add(string clause, params SqlParameter[] parameters)
        {
            Clauses.Add(clause);
            foreach (var parameter in parameters)
            {
                Set(parameter);
            }
        }

        // A second value for one name replaces the first one, as an assignment to a dictionary key does.
        internal void Set(SqlParameter parameter)
        {
            if (!names.Add(parameter.ParameterName))
            {
                Parameters.RemoveAll(p => p.ParameterName == parameter.ParameterName);
            }

            Parameters.Add(parameter);
        }

        internal string Where(string first = " WHERE ") =>
            Clauses.Count == 0 ? string.Empty : first + string.Join(" AND ", Clauses);
    }

    private static string HasLabel(string alias, string parameter) =>
        $"EXISTS (SELECT 1 FROM OPENJSON({alias}.labels) AS l WHERE l.[value] COLLATE {C} IN {Items(parameter)})";

    /// <summary><c>node_search_filter_query_constructor</c>: the node must have one of the labels.</summary>
    private static Filter NodeFilter(SearchFilters filters, List<string>? groupIds)
    {
        var filter = new Filter();
        if (filters.NodeLabels is not null)
        {
            Helpers.ValidateNodeLabels(filters.NodeLabels);
            filter.Add(HasLabel("n", "node_labels"), SqlServerDb.Json("node_labels", filters.NodeLabels));
        }

        if (groupIds is not null)
        {
            filter.Add($"n.group_id IN {Items("group_ids")}", SqlServerDb.Json("group_ids", groupIds));
        }

        return filter;
    }

    /// <summary>
    /// <c>edge_search_filter_query_constructor</c>. The edge is <c>e</c>, its source node <c>n</c>, and its target
    /// node <c>m</c>. A date parameter has the name of its field and its place in the inner list only, as upstream
    /// has it, so a later inner list replaces the dates of an earlier one.
    /// </summary>
    private static Filter EdgeFilter(SearchFilters filters, List<string>? groupIds)
    {
        var filter = new Filter();
        if (filters.EdgeTypes is not null)
        {
            filter.Add($"e.name IN {Items("edge_types")}", SqlServerDb.Json("edge_types", filters.EdgeTypes));
        }

        if (filters.EdgeUuids is not null)
        {
            filter.Add($"e.uuid IN {Items("edge_uuids")}", SqlServerDb.Json("edge_uuids", filters.EdgeUuids));
        }

        if (filters.EdgeSourceNodeUuids is not null)
        {
            filter.Add(
                $"n.uuid IN {Items("edge_source_node_uuids")}",
                SqlServerDb.Json("edge_source_node_uuids", filters.EdgeSourceNodeUuids));
        }

        if (filters.EdgeTargetNodeUuids is not null)
        {
            filter.Add(
                $"m.uuid IN {Items("edge_target_node_uuids")}",
                SqlServerDb.Json("edge_target_node_uuids", filters.EdgeTargetNodeUuids));
        }

        if (filters.NodeLabels is not null)
        {
            Helpers.ValidateNodeLabels(filters.NodeLabels);
            filter.Add(
                HasLabel("n", "node_labels") + " AND " + HasLabel("m", "node_labels"),
                SqlServerDb.Json("node_labels", filters.NodeLabels));
        }

        DateClause(filter, "valid_at", filters.ValidAt);
        DateClause(filter, "invalid_at", filters.InvalidAt);
        DateClause(filter, "created_at", filters.CreatedAt);
        DateClause(filter, "expired_at", filters.ExpiredAt);

        if (groupIds is not null)
        {
            filter.Add($"e.group_id IN {Items("group_ids")}", SqlServerDb.Json("group_ids", groupIds));
        }

        return filter;
    }

    private static void DateClause(Filter filter, string field, List<List<DateFilter>>? orLists)
    {
        if (orLists is null || orLists.Count == 0)
        {
            return;
        }

        var alternatives = new List<string>();
        foreach (var andList in orLists)
        {
            var parts = new List<string>();
            foreach (var (j, dateFilter) in andList.Index())
            {
                var op = (string)Py.EnumValue(dateFilter.ComparisonOperator);
                if (dateFilter.ComparisonOperator is ComparisonOperator.IsNull or ComparisonOperator.IsNotNull)
                {
                    parts.Add($"(e.{field} {op})");
                }
                else
                {
                    var name = field + "_" + Py.Str((long)j);
                    filter.Set(SqlServerDb.Time(name, dateFilter.Date));
                    parts.Add($"(e.{field} {op} @{name})");
                }
            }

            alternatives.Add(string.Join(" AND ", parts));
        }

        filter.Clauses.Add("(" + string.Join(" OR ", alternatives) + ")");
    }

    // ------------------------------------------------------------------ full-text search

    /// <summary>
    /// The statements that wait until the full-text index of a table holds each change that was committed before the
    /// search. A full-text index of SQL Server fills after the commit, and Graphiti searches for the rows that it wrote
    /// a moment before.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The wait ends at the first of two states. The first state is a quiet index: no pending change and no running
    /// population. The second state serves a table that another caller writes with no pause, where the index is
    /// never quiet. SQL Server fills the index in crawls, one after the other, and <c>sys.fulltext_indexes</c> gives
    /// the start and the end of the last crawl. A crawl that starts after this statement started reads each change
    /// that was committed before this statement. So the wait also ends when such a crawl ended. A crawl writes its
    /// start time a moment after it reads the changes. For that reason the statement counts a crawl only if it
    /// started after the end of a crawl that this statement saw. This rule is an assumption about the crawl, which
    /// the documentation of SQL Server does not state. The tests of the driver search directly after a write while
    /// another group writes with no pause, and each search finds its row.
    /// </para>
    /// <para>
    /// When the limit of the wait passes first, the statement ends with error 50010, which <see cref="SqlServerDb"/>
    /// reports as <see cref="TimeoutException"/>. A search on an index that lacks a committed row gives a wrong
    /// answer with no sign, and the deduplication of an ingestion depends on that answer. A limit of 0 turns the wait
    /// off: the search then reads what the index holds at that moment.
    /// </para>
    /// </remarks>
    internal string WaitForIndex(string table)
    {
        if (FullTextWaitMilliseconds <= 0)
        {
            return "SET NOCOUNT ON;\n";
        }

        var milliseconds = FullTextWaitMilliseconds.ToString(CultureInfo.InvariantCulture);
        var seconds = (FullTextWaitMilliseconds / 1000.0).ToString("0.###", CultureInfo.InvariantCulture);
        return SqlServerDb.FullTextWaitMark + $"""

            SET NOCOUNT ON;
            -- @ft_done is 1 when the wait ends at a quiet index and 2 when it ends after the crawls.
            -- The limit is a time and not a count of rounds, because a delay can take longer than its 20 ms on a busy server.
            DECLARE @ft_object int = OBJECT_ID(N'graphiti.{table}'), @ft_done tinyint = 0;
            DECLARE @ft_limit datetime2(3) = DATEADD(millisecond, {milliseconds}, SYSUTCDATETIME());
            DECLARE @ft_start datetime, @ft_end datetime, @ft_last datetime, @ft_new int = 0, @ft_need int;
            SELECT @ft_last = crawl_start_date, @ft_end = crawl_end_date FROM sys.fulltext_indexes WHERE object_id = @ft_object;
            -- A crawl that runs now ends after this moment, so the next crawl reads each earlier change: 1 new crawl.
            -- With no running crawl, the next crawl can have read the changes a moment before this one: 2 new crawls.
            SET @ft_need = IIF(@ft_last IS NOT NULL AND @ft_end IS NULL, 1, 2);
            WHILE @ft_done = 0
            BEGIN
                IF OBJECTPROPERTYEX(@ft_object, 'TableFulltextPendingChanges') = 0
                   AND OBJECTPROPERTYEX(@ft_object, 'TableFulltextPopulateStatus') = 0
                    SET @ft_done = 1;
                ELSE
                BEGIN
                    SELECT @ft_start = crawl_start_date, @ft_end = crawl_end_date FROM sys.fulltext_indexes WHERE object_id = @ft_object;
                    IF @ft_start IS NOT NULL AND (@ft_last IS NULL OR @ft_start <> @ft_last)
                        SELECT @ft_new += 1, @ft_last = @ft_start;
                    IF @ft_new - IIF(@ft_end IS NULL, 1, 0) >= @ft_need
                        SET @ft_done = 2;
                    ELSE IF SYSUTCDATETIME() >= @ft_limit
                        THROW {SqlServerDb.FullTextWaitError}, N'The full-text index of graphiti.{table} did not hold each change after {seconds} seconds.', 1;
                    ELSE
                        WAITFOR DELAY '00:00:00.020';
                END;
            END;

            """;
    }

    /// <summary>
    /// The text for <c>FREETEXTTABLE</c>, or null when the query has no word. <c>FREETEXTTABLE</c> matches a row that
    /// has one or more of the words, and ranks with the Okapi BM25 formula, as the Lucene query of Neo4j does.
    /// A double quote marks a phrase, so it becomes a space.
    /// </summary>
    internal static string? FullTextQuery(string query)
    {
        var text = query.Replace('"', ' ');
        return text.Any(char.IsLetterOrDigit) ? text : null;
    }

    /// <summary>
    /// The search condition of <c>CONTAINSTABLE</c> for the words of a query: each word in quotes, with <c>OR</c>
    /// between the words. A word is a run of characters with no white space that holds a letter or a digit. The
    /// condition has at most 4,000 characters, which is the limit of the parameter, so a very long query loses its
    /// last words.
    /// </summary>
    private static IEnumerable<string> Terms(string query)
    {
        var start = -1;
        for (var i = 0; i <= query.Length; i++)
        {
            var inside = i < query.Length && (char.IsLetterOrDigit(query[i])
                || char.IsSurrogate(query[i])
                || char.GetUnicodeCategory(query[i]) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark
                || "'\u2019._:-".Contains(query[i], StringComparison.Ordinal)
                || (query[i] == ',' && i > 0 && i + 1 < query.Length && char.IsDigit(query[i - 1]) && char.IsDigit(query[i + 1])));
            if (inside && start < 0)
            {
                start = i;
            }
            else if (!inside && start >= 0)
            {
                yield return query[start..i];
                start = -1;
            }
        }
    }

    internal static string? ExactTermsQuery(string query)
    {
        var condition = new System.Text.StringBuilder();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // A term in quotation marks is a phrase: SQL Server breaks "alpha/beta" into two words and then asks for
        // both, one after the other. Lucene asks for one of them. So the query is cut into terms where Lucene cuts
        // it. A letter, a digit, a combining mark, and the characters of "alice's", "e-mail", "example.com",
        // "foo_bar", "12:30", and "1,000" stay together. Each other character ends a term, also a quotation mark
        // and a star: a star at the end of a term in quotation marks asks for each word with that start.
        foreach (var word in Terms(query))
        {
            if (!word.Any(char.IsLetterOrDigit) || !seen.Add(word))
            {
                continue;
            }

            var term = (condition.Length == 0 ? "\"" : " OR \"") + word + "\"";
            if (condition.Length + term.Length > 4000)
            {
                // The condition holds at most 4,000 characters. A word that does not fit is left out, and a shorter
                // word after it can still fit.
                continue;
            }

            condition.Append(term);
        }

        return condition.Length == 0 ? null : condition.ToString();
    }

    private string? SearchCondition(string query) => FullTextExactTerms ? ExactTermsQuery(query) : FullTextQuery(query);

    // The full-text query of Neo4j returns the best @limit rows of the groups, and the other filters come after it.
    // Lucene gives a row the sum of its scores in each field. One FREETEXTTABLE call for all columns gives one rank
    // for the row as a whole, so a row that has the word in two columns gets no more than a row with one. Thus each
    // column has its own call, and the score of a row is the sum.
    //
    // The rank of SQL Server is 0 for a word that more than half of the rows hold, so many rows of a small graph get
    // the same score. BM25 gives the shorter text the higher score when all else is equal, so the length of the
    // indexed text decides between rows with the same score, and the uuid decides after that.
    private string Hits(string table, string columns, List<string>? groupIds)
    {
        var function = FullTextExactTerms ? "CONTAINSTABLE" : "FREETEXTTABLE";
        var names = columns.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var ranked = string.Join(
            " UNION ALL ",
            names.Select(column => $"SELECT [KEY] AS uuid, [RANK] AS score FROM {function}(graphiti.{table}, ({column}), @query)"));
        var size = string.Join(" + ", names.Select(column => $"LEN(ISNULL(x.{column}, N''))"));
        return $"""
            ;WITH ranked AS (
                {ranked}
            ), hits AS (
                SELECT TOP (@limit) x.uuid, SUM(r.score) AS score, MIN({size}) AS size
                FROM ranked AS r
                JOIN graphiti.{table} AS x ON x.uuid = r.uuid
                {(groupIds is null ? string.Empty : $"WHERE x.group_id IN {Items("group_ids")}")}
                GROUP BY x.uuid
                ORDER BY SUM(r.score) DESC, MIN({size}), x.uuid
            )

            """;
    }

    private static List<SqlParameter> FullTextParameters(string text, long limit, List<string>? groupIds, Filter? filter = null)
    {
        var all = new Filter();
        foreach (var parameter in filter?.Parameters ?? [])
        {
            all.Set(parameter);
        }

        all.Set(SqlServerDb.ShortText("query", text));
        all.Set(SqlServerDb.Number("limit", limit));
        if (groupIds is not null)
        {
            all.Set(SqlServerDb.Json("group_ids", groupIds));
        }

        return all.Parameters;
    }

    internal async Task<List<EntityNode>> NodeFulltextSearchAsync(
        string query, SearchFilters searchFilter, List<string>? groupIds, long limit, CancellationToken cancellationToken)
    {
        if (SearchCondition(query) is not { } text)
        {
            return [];
        }

        var filter = NodeFilter(searchFilter, groupIds);
        var sql = WaitForIndex("entity_node") + Hits("entity_node", "name, summary", groupIds)
            + $"SELECT TOP (@limit) {EntityNodeColumns} FROM hits AS h JOIN graphiti.entity_node AS n ON n.uuid = h.uuid"
            + filter.Where() + " ORDER BY h.score DESC, h.size, n.uuid";
        var records = await Db.QueryAsync(null, sql, FullTextParameters(text, limit, groupIds, filter), cancellationToken);
        return records.Select(RecordParsers.EntityNodeFromRecord).ToList();
    }

    internal Task<List<EntityEdge>> EdgeFulltextSearchAsync(
        string query, SearchFilters searchFilter, List<string>? groupIds, long limit, CancellationToken cancellationToken)
    {
        if (SearchCondition(query) is not { } text)
        {
            return Task.FromResult<List<EntityEdge>>([]);
        }

        var filter = EdgeFilter(searchFilter, groupIds);
        return EntityEdgesAsync(
            null,
            "FROM hits AS h JOIN graphiti.entity_edge AS e ON e.uuid = h.uuid "
            + "JOIN graphiti.entity_node AS n ON n.uuid = e.source_node_uuid "
            + "JOIN graphiti.entity_node AS m ON m.uuid = e.target_node_uuid"
            + filter.Where() + " ORDER BY h.score DESC, h.size, e.uuid",
            FullTextParameters(text, limit, groupIds, filter),
            cancellationToken,
            "TOP (@limit)",
            prefix: WaitForIndex("entity_edge") + Hits("entity_edge", "name, fact", groupIds));
    }

    internal async Task<List<EpisodicNode>> EpisodeFulltextSearchAsync(
        string query, List<string>? groupIds, long limit, CancellationToken cancellationToken)
    {
        if (SearchCondition(query) is not { } text)
        {
            return [];
        }

        var sql = WaitForIndex("episodic_node") + Hits("episodic_node", "content, source, source_description", groupIds)
            + $"SELECT TOP (@limit) {EpisodicNodeColumns} FROM hits AS h JOIN graphiti.episodic_node AS e ON e.uuid = h.uuid "
            + "ORDER BY h.score DESC, h.size, e.uuid";
        var records = await Db.QueryAsync(null, sql, FullTextParameters(text, limit, groupIds), cancellationToken);
        return records.Select(RecordParsers.EpisodicNodeFromRecord).ToList();
    }

    internal async Task<List<CommunityNode>> CommunityFulltextSearchAsync(
        string query, List<string>? groupIds, long limit, CancellationToken cancellationToken)
    {
        if (SearchCondition(query) is not { } text)
        {
            return [];
        }

        var sql = WaitForIndex("community_node") + Hits("community_node", "name", groupIds)
            + $"SELECT TOP (@limit) {CommunityNodeColumns} FROM hits AS h JOIN graphiti.community_node AS c ON c.uuid = h.uuid "
            + "ORDER BY h.score DESC, h.size, c.uuid";
        var records = await Db.QueryAsync(null, sql, FullTextParameters(text, limit, groupIds), cancellationToken);
        return records.Select(RecordParsers.CommunityNodeFromRecord).ToList();
    }

    // ------------------------------------------------------------------ similarity search

    // The score of Neo4j's vector.similarity.cosine: 1 for the same direction, 0 for the opposite one.
    private string Score(string column) =>
        $"1 - VECTOR_DISTANCE('cosine', {column}, CAST(@search_vector AS {VectorType})) / 2";

    private static List<SqlParameter> VectorParameters(List<double> searchVector, long limit, double minScore, Filter filter)
    {
        filter.Set(SqlServerDb.Vector("search_vector", searchVector));
        filter.Set(SqlServerDb.Number("limit", limit));
        filter.Set(SqlServerDb.Real("min_score", minScore));
        return filter.Parameters;
    }

    internal async Task<List<EntityNode>> NodeSimilaritySearchAsync(
        List<double> searchVector, SearchFilters searchFilter, List<string>? groupIds, long limit, double minScore, CancellationToken cancellationToken)
    {
        var filter = NodeFilter(searchFilter, groupIds);
        var sql = $"SELECT TOP (@limit) {EntityNodeColumns} FROM ("
            + $"SELECT n.*, {Score("n.name_embedding")} AS score FROM graphiti.entity_node AS n{filter.Where()}) AS n "
            + "WHERE n.score > @min_score ORDER BY n.score DESC, n.uuid";
        var records = await Db.QueryAsync(null, sql, VectorParameters(searchVector, limit, minScore, filter), cancellationToken);
        return records.Select(RecordParsers.EntityNodeFromRecord).ToList();
    }

    internal Task<List<EntityEdge>> EdgeSimilaritySearchAsync(
        List<double> searchVector,
        string? sourceNodeUuid,
        string? targetNodeUuid,
        SearchFilters searchFilter,
        List<string>? groupIds,
        long limit,
        double minScore,
        CancellationToken cancellationToken)
    {
        var filter = EdgeFilter(searchFilter, groupIds);

        // Upstream reads the two node filters only when the caller gives groups.
        if (groupIds is not null)
        {
            if (sourceNodeUuid is not null)
            {
                filter.Add("n.uuid = @source_uuid", SqlServerDb.Text("source_uuid", sourceNodeUuid));
            }

            if (targetNodeUuid is not null)
            {
                filter.Add("m.uuid = @target_uuid", SqlServerDb.Text("target_uuid", targetNodeUuid));
            }
        }

        return EntityEdgesAsync(
            null,
            $"FROM (SELECT e.*, {Score("e.fact_embedding")} AS score {EntityEdgeFrom}{filter.Where()}) AS e "
            + "WHERE e.score > @min_score ORDER BY e.score DESC, e.uuid",
            VectorParameters(searchVector, limit, minScore, filter),
            cancellationToken,
            "TOP (@limit)");
    }

    internal async Task<List<CommunityNode>> CommunitySimilaritySearchAsync(
        List<double> searchVector, List<string>? groupIds, long limit, double minScore, CancellationToken cancellationToken)
    {
        var filter = new Filter();
        if (groupIds is not null)
        {
            filter.Add($"c.group_id IN {Items("group_ids")}", SqlServerDb.Json("group_ids", groupIds));
        }

        var sql = $"SELECT TOP (@limit) {CommunityNodeColumns} FROM ("
            + $"SELECT c.*, {Score("c.name_embedding")} AS score FROM graphiti.community_node AS c{filter.Where()}) AS c "
            + "WHERE c.score > @min_score ORDER BY c.score DESC, c.uuid";
        var records = await Db.QueryAsync(null, sql, VectorParameters(searchVector, limit, minScore, filter), cancellationToken);
        return records.Select(RecordParsers.CommunityNodeFromRecord).ToList();
    }

    // ------------------------------------------------------------------ breadth-first search

    /// <summary>
    /// The statements that fill <c>@reach</c> with each node that a path of 1 to <c>@depth</c> edges reaches from an
    /// origin. A path follows <c>RELATES_TO</c> and <c>MENTIONS</c> edges in their direction. One row is one pair of
    /// an origin and a node, with the length of the shortest path, so a loop of the graph adds no row twice.
    /// </summary>
    private static string Reach() =>
        $"""
        SET NOCOUNT ON;
        DECLARE @origin TABLE (uuid nvarchar(255) COLLATE {C} PRIMARY KEY, group_id nvarchar(128) COLLATE {C} NULL);
        INSERT @origin (uuid, group_id)
        SELECT o.v, COALESCE(en.group_id, ep.group_id)
        FROM (SELECT DISTINCT [value] COLLATE {C} AS v FROM OPENJSON(@origins)) AS o
        LEFT JOIN graphiti.entity_node AS en ON en.uuid = o.v
        LEFT JOIN graphiti.episodic_node AS ep ON ep.uuid = o.v
        WHERE en.uuid IS NOT NULL OR ep.uuid IS NOT NULL;

        DECLARE @reach TABLE (
            origin nvarchar(255) COLLATE {C} NOT NULL, node nvarchar(255) COLLATE {C} NOT NULL, depth int NOT NULL,
            PRIMARY KEY (origin, node));
        DECLARE @level int = 0, @added int = 1;
        WHILE @added > 0 AND @level < @depth
        BEGIN
            INSERT @reach (origin, node, depth)
            SELECT DISTINCT f.origin, s.target_node_uuid, @level + 1
            FROM (
                SELECT uuid AS origin, uuid AS node FROM @origin WHERE @level = 0
                UNION ALL
                SELECT origin, node FROM @reach WHERE depth = @level AND @level > 0
            ) AS f
            JOIN (
                SELECT source_node_uuid, target_node_uuid FROM graphiti.entity_edge
                UNION ALL
                SELECT source_node_uuid, target_node_uuid FROM graphiti.episodic_edge
            ) AS s ON s.source_node_uuid = f.node
            WHERE NOT EXISTS (SELECT 1 FROM @reach AS r WHERE r.origin = f.origin AND r.node = s.target_node_uuid);
            SET @added = @@ROWCOUNT;
            SET @level += 1;
        END;

        """;

    internal async Task<List<EntityNode>> NodeBfsSearchAsync(
        List<string>? originUuids, SearchFilters searchFilter, long maxDepth, List<string>? groupIds, long limit, CancellationToken cancellationToken)
    {
        if (originUuids is null || originUuids.Count == 0 || maxDepth < 1)
        {
            return [];
        }

        var filter = NodeFilter(searchFilter, groupIds);
        var originGroups = groupIds is null ? string.Empty : $" AND o.group_id IN {Items("group_ids")}";
        filter.Clauses.Insert(
            0,
            "EXISTS (SELECT 1 FROM @reach AS r JOIN @origin AS o ON o.uuid = r.origin "
            + $"WHERE r.node = n.uuid AND o.group_id = n.group_id{originGroups})");
        filter.Set(SqlServerDb.Json("origins", originUuids));
        filter.Set(SqlServerDb.Number("depth", maxDepth));
        filter.Set(SqlServerDb.Number("limit", limit));
        var sql = Reach() + $"SELECT TOP (@limit) {EntityNodeColumns} FROM graphiti.entity_node AS n{filter.Where()} ORDER BY n.uuid";
        var records = await Db.QueryAsync(null, sql, filter.Parameters, cancellationToken);
        return records.Select(RecordParsers.EntityNodeFromRecord).ToList();
    }

    internal Task<List<EntityEdge>> EdgeBfsSearchAsync(
        List<string>? originUuids, long maxDepth, SearchFilters searchFilter, List<string>? groupIds, long limit, CancellationToken cancellationToken)
    {
        if (originUuids is null || originUuids.Count == 0 || maxDepth < 1)
        {
            return Task.FromResult<List<EntityEdge>>([]);
        }

        // A RELATES_TO edge is on a path of at most @depth edges when its source node is an origin, or when a path
        // of at most @depth - 1 edges reaches its source node.
        var filter = EdgeFilter(searchFilter, groupIds);
        filter.Clauses.Insert(
            0,
            "(e.source_node_uuid IN (SELECT uuid FROM @origin) OR e.source_node_uuid IN (SELECT node FROM @reach))");
        filter.Set(SqlServerDb.Json("origins", originUuids));
        filter.Set(SqlServerDb.Number("depth", maxDepth - 1));
        filter.Set(SqlServerDb.Number("limit", limit));
        return EntityEdgesAsync(
            null,
            EntityEdgeFrom + filter.Where() + " ORDER BY e.uuid",
            filter.Parameters,
            cancellationToken,
            "TOP (@limit)",
            prefix: Reach());
    }

    // ------------------------------------------------------------------ nodes by edges

    /// <summary>The entity nodes that one or more of the episodes mention.</summary>
    internal Task<List<EntityNode>> MentionedNodesAsync(List<string> episodeUuids, CancellationToken cancellationToken) =>
        EntityNodesAsync(
            null,
            $"EXISTS (SELECT 1 FROM graphiti.episodic_edge AS r WHERE r.target_node_uuid = n.uuid AND r.source_node_uuid IN {Items("uuids")})",
            [SqlServerDb.Json("uuids", episodeUuids)],
            cancellationToken);

    /// <summary>The communities that have one or more of the entity nodes as a member.</summary>
    internal Task<List<CommunityNode>> CommunitiesByNodesAsync(List<string> nodeUuids, CancellationToken cancellationToken) =>
        CommunityNodesAsync(
            null,
            "FROM graphiti.community_node AS c WHERE EXISTS (SELECT 1 FROM graphiti.community_edge AS h "
            + "JOIN graphiti.entity_node AS m ON m.uuid = h.target_node_uuid "
            + $"WHERE h.source_node_uuid = c.uuid AND m.uuid IN {Items("uuids")})",
            [SqlServerDb.Json("uuids", nodeUuids)],
            cancellationToken);
}

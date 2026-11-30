namespace Graphiti.SqlServer;

using System.Globalization;
using System.Text.RegularExpressions;
using Graphiti.Core.Driver;
using Graphiti.Core.Search;
using Graphiti.PyCompat;
using Microsoft.Data.SqlClient;
using Dict = OrderedDictionary<string, object?>;

/// <summary>
/// The three functions of <c>search/search_utils.py</c> that put the text of a search filter into their Cypher:
/// <c>get_relevant_nodes</c>, <c>get_relevant_edges</c>, and <c>get_edge_invalidation_candidates</c>.
/// The filter text has one fixed form, which <c>search_filters.py</c> builds. The shim reads that form and no other
/// Cypher: a filter text with any other part throws <see cref="NotSupportedException"/>.
/// </summary>
internal static partial class CypherShim
{
    private delegate Task<List<Dict>> TextHandler(
        SqlServerStore store, Transaction? tx, string text, Dict parameters, CancellationToken cancellationToken);

    // The start of each text, with each run of white space as one space.
    private static readonly (string Start, TextHandler Run)[] KnownWithFilter =
    [
        ("UNWIND $nodes AS node MATCH (n:Entity {group_id: $group_id})", RelevantNodesAsync),
        ("UNWIND $edges AS edge MATCH (n:Entity {uuid: edge.source_node_uuid})-[e:RELATES_TO {group_id: edge.group_id}]-(m:Entity {uuid: edge.target_node_uuid})", RelevantEdgesAsync),
        ("UNWIND $edges AS edge MATCH (n:Entity)-[e:RELATES_TO {group_id: edge.group_id}]->(m:Entity) WHERE n.uuid IN [edge.source_node_uuid, edge.target_node_uuid] OR m.uuid IN [edge.target_node_uuid, edge.source_node_uuid]", EdgeInvalidationCandidatesAsync),
    ];

    private const string EdgeInput =
        "OPENJSON(@edges) WITH (uuid nvarchar(255) '$.uuid', group_id nvarchar(128) '$.group_id', "
        + "source_node_uuid nvarchar(255) '$.source_node_uuid', target_node_uuid nvarchar(255) '$.target_node_uuid', "
        + "fact_embedding nvarchar(max) '$.fact_embedding' AS JSON) AS q";

    [GeneratedRegex(@"\b([nm]):([A-Za-z_][A-Za-z0-9_]*(?:\|[A-Za-z_][A-Za-z0-9_]*)*)")]
    private static partial Regex LabelAtom();

    [GeneratedRegex(@"\b([enm])\.(name|uuid) (?:in|IN) \$(edge_types|edge_uuids|edge_source_node_uuids|edge_target_node_uuids)\b")]
    private static partial Regex ListAtom();

    [GeneratedRegex(@"\(e\.(valid_at|invalid_at|created_at|expired_at) (=|<>|>=|<=|>|<) \$((?:valid_at|invalid_at|created_at|expired_at)_[0-9]+)\)")]
    private static partial Regex DateAtom();

    [GeneratedRegex(@"\(e\.(valid_at|invalid_at|created_at|expired_at) (IS NULL|IS NOT NULL)\)")]
    private static partial Regex NullAtom();

    [GeneratedRegex(@"^(?:\s|AND\b|OR\b|\(|\)|\u0001[0-9]+\u0001)*$")]
    private static partial Regex OnlyJoins();

    /// <summary>
    /// The SQL condition for the filter text between two fixed parts of a Cypher text. The text holds label tests,
    /// list tests, and date tests, joined by AND, OR, and round brackets. Each value is a parameter. A label name is
    /// in the text itself, and it holds only letters, digits, and the underscore, so it is safe in a text literal.
    /// </summary>
    private static string FilterSql(string text, string after, string before, Dict parameters, List<SqlParameter> sql)
    {
        var start = text.IndexOf(after, StringComparison.Ordinal);
        var end = start < 0 ? -1 : text.IndexOf(before, start + after.Length, StringComparison.Ordinal);
        if (end < 0)
        {
            throw new NotSupportedException("The SQL Server driver does not know this form of the query: " + Short(text));
        }

        var fragment = text[(start + after.Length)..end].Trim();
        if (fragment.StartsWith("WHERE ", StringComparison.Ordinal))
        {
            fragment = fragment[6..];
        }
        else if (fragment.StartsWith("AND ", StringComparison.Ordinal))
        {
            fragment = fragment[4..];
        }

        if (fragment.Length == 0)
        {
            return string.Empty;
        }

        var atoms = new List<string>();
        string Keep(string atom)
        {
            atoms.Add(atom);
            return "\u0001" + (atoms.Count - 1).ToString(CultureInfo.InvariantCulture) + "\u0001";
        }

        if (fragment.Contains('\u0001'))
        {
            throw new NotSupportedException("The SQL Server driver does not know this search filter: " + Short(fragment));
        }

        fragment = ListAtom().Replace(fragment, match =>
        {
            var name = match.Groups[3].Value;
            if (sql.All(p => p.ParameterName != "@" + name))
            {
                sql.Add(SqlServerDb.Json(name, List(parameters, name)));
            }

            return Keep($"{match.Groups[1].Value}.{match.Groups[2].Value} IN (SELECT [value] COLLATE {C} FROM OPENJSON(@{name}))");
        });
        fragment = DateAtom().Replace(fragment, match =>
        {
            var name = match.Groups[3].Value;
            if (sql.All(p => p.ParameterName != "@" + name))
            {
                sql.Add(SqlServerDb.Time(name, parameters[name] is PyDateTime time ? time : null));
            }

            return Keep($"(e.{match.Groups[1].Value} {match.Groups[2].Value} @{name})");
        });
        fragment = NullAtom().Replace(fragment, match => Keep(match.Value));
        fragment = LabelAtom().Replace(fragment, match =>
        {
            var labels = string.Join(", ", match.Groups[2].Value.Split('|').Select(label => "N'" + label + "'"));
            return Keep(
                $"EXISTS (SELECT 1 FROM OPENJSON({match.Groups[1].Value}.labels) AS l WHERE l.[value] COLLATE {C} IN ({labels}))");
        });

        if (!OnlyJoins().IsMatch(fragment))
        {
            throw new NotSupportedException("The SQL Server driver does not know this search filter: " + Short(fragment));
        }

        for (var i = 0; i < atoms.Count; i++)
        {
            fragment = fragment.Replace("\u0001" + i.ToString(CultureInfo.InvariantCulture) + "\u0001", atoms[i], StringComparison.Ordinal);
        }

        return fragment;
    }

    private static string Short(string text) => text.Length > 200 ? text[..200] + "..." : text;

    // `collect(...)[..$limit]` of Cypher: a negative limit counts from the end of the list.
    private static int SliceEnd(int count, long limit) =>
        (int)(limit >= 0 ? Math.Min(limit, count) : Math.Max(0, count + limit));

    // The start of the Lucene query that the core builds for one group: group_id:"g" AND (words).
    [GeneratedRegex("^group_id:\"([^\"]*)\" AND ")]
    private static partial Regex QueryGroup();

    private static string Score(SqlServerStore store, string column, string input) =>
        $"1 - VECTOR_DISTANCE('cosine', {column}, CAST({input} AS {store.VectorTypeName})) / 2";

    // One record for each search uuid that has a match, with its matches in the order of the rows up to the limit.
    // The Cypher texts of the two edge functions return no reference_time, so the record has none.
    private static List<Dict> Grouped(List<Dict> rows, string key, long limit)
    {
        var groups = new OrderedDictionary<string, List<object?>>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            var search = SqlServerDb.Required<string>(row, key);
            row.Remove(key);
            row.Remove("score");
            row.Remove("reference_time");
            if (!groups.TryGetValue(search, out var matches))
            {
                groups[search] = matches = [];
            }

            matches.Add(row);
        }

        return
        [
            .. groups.Select(group => new Dict
            {
                [key] = group.Key,
                ["matches"] = group.Value.GetRange(0, SliceEnd(group.Value.Count, limit)),
            }),
        ];
    }

    private static List<SqlParameter> EdgeParameters(Dict parameters) =>
    [
        SqlServerDb.Json("edges", List(parameters, "edges")),
        SqlServerDb.Real("min_score", Py.AsDouble(parameters["min_score"])),
    ];

    /// <summary>
    /// <c>get_relevant_edges</c>: for each given edge, the stored edges between its two end nodes, in one of the two
    /// directions, whose fact vector is near the vector of the given edge. The best match is first.
    /// </summary>
    private static async Task<List<Dict>> RelevantEdgesAsync(
        SqlServerStore store, Transaction? tx, string text, Dict parameters, CancellationToken cancellationToken)
    {
        var sql = EdgeParameters(parameters);
        var filter = FilterSql(text, "(m:Entity {uuid: edge.target_node_uuid})", "WITH e, edge,", parameters, sql);
        var rows = await store.Db.QueryAsync(
            tx,
            $"SELECT q.uuid AS search_edge_uuid, {SqlServerStore.EntityEdgeColumns}{SqlServerStore.EntityEdgeEmbedding}, s.score AS score "
            + $"FROM {EdgeInput} "
            + $"JOIN graphiti.entity_node AS n ON n.uuid = q.source_node_uuid COLLATE {C} "
            + $"JOIN graphiti.entity_node AS m ON m.uuid = q.target_node_uuid COLLATE {C} "
            + $"JOIN graphiti.entity_edge AS e ON e.group_id = q.group_id COLLATE {C} AND ("
            + "(e.source_node_uuid = n.uuid AND e.target_node_uuid = m.uuid) OR (e.source_node_uuid = m.uuid AND e.target_node_uuid = n.uuid)) "
            + $"CROSS APPLY (SELECT {Score(store, "e.fact_embedding", "q.fact_embedding")} AS score) AS s "
            + "WHERE s.score > @min_score" + (filter.Length == 0 ? string.Empty : $" AND ({filter})")
            + " ORDER BY q.uuid, s.score DESC, e.uuid",
            sql,
            cancellationToken);
        return Grouped(rows, "search_edge_uuid", Py.AsLong(parameters["limit"]));
    }

    /// <summary>
    /// <c>get_edge_invalidation_candidates</c>: for each given edge, the stored edges of its group that have one of
    /// its two end nodes, and whose fact vector is near the vector of the given edge. The best match is first.
    /// </summary>
    private static async Task<List<Dict>> EdgeInvalidationCandidatesAsync(
        SqlServerStore store, Transaction? tx, string text, Dict parameters, CancellationToken cancellationToken)
    {
        var sql = EdgeParameters(parameters);
        var filter = FilterSql(
            text, "OR m.uuid IN [edge.target_node_uuid, edge.source_node_uuid]", "WITH edge, e,", parameters, sql);

        // The Cypher text is `WHERE a OR b AND filter`. AND binds first, so the filter holds only for the test of the
        // target node. The statement keeps that order.
        var ends = $"n.uuid IN (q.source_node_uuid COLLATE {C}, q.target_node_uuid COLLATE {C}) OR "
            + $"m.uuid IN (q.target_node_uuid COLLATE {C}, q.source_node_uuid COLLATE {C})"
            + (filter.Length == 0 ? string.Empty : $" AND {filter}");
        var rows = await store.Db.QueryAsync(
            tx,
            $"SELECT q.uuid AS search_edge_uuid, {SqlServerStore.EntityEdgeColumns}{SqlServerStore.EntityEdgeEmbedding}, s.score AS score "
            + $"FROM {EdgeInput} "
            + $"JOIN graphiti.entity_edge AS e ON e.group_id = q.group_id COLLATE {C} "
            + "JOIN graphiti.entity_node AS n ON n.uuid = e.source_node_uuid "
            + "JOIN graphiti.entity_node AS m ON m.uuid = e.target_node_uuid "
            + $"CROSS APPLY (SELECT {Score(store, "e.fact_embedding", "q.fact_embedding")} AS score) AS s "
            + $"WHERE ({ends}) AND s.score > @min_score "
            + "ORDER BY q.uuid, s.score DESC, e.uuid",
            sql,
            cancellationToken);
        return Grouped(rows, "search_edge_uuid", Py.AsLong(parameters["limit"]));
    }

    /// <summary>
    /// <c>get_relevant_nodes</c>: for each given node, the nodes of the group whose name vector is near its vector,
    /// and then the nodes that a full-text search for its name finds. The Cypher text gives no row for a node with no
    /// vector match or with no full-text match, and this function does the same.
    /// </summary>
    private static async Task<List<Dict>> RelevantNodesAsync(
        SqlServerStore store, Transaction? tx, string text, Dict parameters, CancellationToken cancellationToken)
    {
        var limit = Py.AsLong(parameters["limit"]);
        var groupId = Text(parameters, "group_id");
        var sql = new List<SqlParameter>
        {
            SqlServerDb.Json("nodes", List(parameters, "nodes")),
            SqlServerDb.Text("group_id", groupId),
            SqlServerDb.Real("min_score", Py.AsDouble(parameters["min_score"])),
        };
        var filter = FilterSql(text, "MATCH (n:Entity {group_id: $group_id})", "WITH node, n,", parameters, sql);

        // The Cypher text has no order for the vector matches. This statement has the best match first.
        var near = await store.Db.QueryAsync(
            tx,
            "SELECT q.uuid AS search_node_uuid, n.uuid AS uuid "
            + "FROM OPENJSON(@nodes) WITH (uuid nvarchar(255) '$.uuid', name_embedding nvarchar(max) '$.name_embedding' AS JSON) AS q "
            + "JOIN graphiti.entity_node AS n ON n.group_id = @group_id "
            + $"CROSS APPLY (SELECT {Score(store, "n.name_embedding", "q.name_embedding")} AS score) AS s "
            + "WHERE s.score > @min_score" + (filter.Length == 0 ? string.Empty : $" AND ({filter})")
            + " ORDER BY q.uuid, s.score DESC, n.uuid",
            sql,
            cancellationToken);
        var nearBy = new OrderedDictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var row in near)
        {
            var search = SqlServerDb.Required<string>(row, "search_node_uuid");
            if (!nearBy.TryGetValue(search, out var uuids))
            {
                nearBy[search] = uuids = [];
            }

            uuids.Add(SqlServerDb.Required<string>(row, "uuid"));
        }

        var matches = new OrderedDictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var node in List(parameters, "nodes").Select(Py.AsDict))
        {
            var uuid = Py.AsString(node["uuid"]);
            if (!nearBy.TryGetValue(uuid, out var vectorUuids) || matches.ContainsKey(uuid))
            {
                continue;
            }

            // The parameter holds a Lucene query for the group of this node, or no text for a name with too many
            // words. The words are the name. The Cypher text keeps only the matches of $group_id, which is the group
            // of the first node. A node of another group thus has no full-text match.
            var lucene = Py.AsString(node["fulltext_query"]);
            var ownGroup = QueryGroup().Match(lucene) is { Success: true } group ? group.Groups[1].Value : null;
            var found = lucene.Length == 0 || !string.Equals(ownGroup, groupId, StringComparison.Ordinal)
                ? []
                : await store.NodeFulltextSearchAsync(Py.AsString(node["name"]), new SearchFilters(), [groupId], limit, cancellationToken);
            if (found.Count == 0)
            {
                continue;
            }

            var vector = new HashSet<string>(vectorUuids, StringComparer.Ordinal);
            List<string> combined = [.. vectorUuids.Take(SliceEnd(vectorUuids.Count, limit))];
            combined.AddRange(found.Select(n => n.Uuid).Where(found => !vector.Contains(found)));
            matches[uuid] = [.. combined.Distinct(StringComparer.Ordinal)];
        }

        if (matches.Count == 0)
        {
            return [];
        }

        var records = await store.Db.QueryAsync(
            tx,
            $"SELECT {SqlServerStore.EntityNodeColumnsWithEmbedding} FROM graphiti.entity_node AS n "
            + $"WHERE n.uuid IN (SELECT [value] COLLATE {C} FROM OPENJSON(@uuids))",
            [SqlServerDb.Json("uuids", matches.Values.SelectMany(uuids => uuids).Distinct(StringComparer.Ordinal).ToList())],
            cancellationToken);
        var byUuid = records.ToDictionary(record => SqlServerDb.Required<string>(record, "uuid"), StringComparer.Ordinal);
        return
        [
            .. matches.Select(match => new Dict
            {
                ["search_node_uuid"] = match.Key,
                //// A record goes to one parser call, which changes it, so each match gets a copy.
                ["matches"] = match.Value.Where(byUuid.ContainsKey).Select(uuid => (object?)Copy(byUuid[uuid])).ToList(),
            }),
        ];
    }

    private static Dict Copy(Dict record)
    {
        var copy = new Dict();
        foreach (var (key, value) in record)
        {
            copy[key] = value switch
            {
                Dict map => new Dict(map),
                List<object?> list => new List<object?>(list),
                _ => value,
            };
        }

        return copy;
    }
}

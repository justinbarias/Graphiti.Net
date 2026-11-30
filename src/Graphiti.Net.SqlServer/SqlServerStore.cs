namespace Graphiti.SqlServer;

using System.Globalization;
using System.Text;
using Graphiti.Core;
using Graphiti.Core.Driver;
using Graphiti.PyCompat;
using Microsoft.Data.SqlClient;

/// <summary>
/// The SQL statements of the driver. Each method does the work of one Cypher query of the Neo4j driver.
/// A write takes its rows as one JSON parameter, so a bulk save is one statement and stays under the limit of 2,100
/// parameters. A read gives records with the keys of the Cypher <c>RETURN</c> clause, and the record parsers of the
/// core build the models from them.
/// </summary>
internal sealed partial class SqlServerStore(SqlServerDb db, int embeddingDimensions)
{
    internal const int MaxUuidLength = 255;
    internal const int MaxGroupIdLength = 128;

    private const string C = SqlServerDb.Collation;

    // The five edge tables. A node delete removes the edges at the node first, as DETACH DELETE does.
    private static readonly string[] EdgeTables =
        ["entity_edge", "episodic_edge", "community_edge", "has_episode_edge", "next_episode_edge"];

    private static readonly string[] NodeTables = ["entity_node", "episodic_node", "community_node", "saga_node"];

    internal SqlServerDb Db { get; } = db;

    private string VectorType { get; } = "vector(" + embeddingDimensions.ToString(CultureInfo.InvariantCulture) + ")";

    /// <summary>The type of a vector column, for a statement outside this class.</summary>
    internal string VectorTypeName => VectorType;

    /// <summary>The rows of a JSON array of strings, with the collation of the key columns.</summary>
    private static string Items(string parameter) => $"(SELECT [value] COLLATE {C} AS v FROM OPENJSON(@{parameter}))";

    // ------------------------------------------------------------------ checks

    private static string Key(object? value, string field, int limit)
    {
        var text = value as string ?? throw new ArgumentException($"The field {field} must be a string.");
        if (text.Length > limit)
        {
            throw new ArgumentException(
                $"The field {field} has {text.Length} characters. The SQL Server driver holds at most {limit}.");
        }

        // SQL Server compares two texts with no regard to the spaces at their ends, also with a binary collation.
        // Neo4j compares each character. A stored key with a space at its end is thus one key with the text
        // without the space, so the driver does not store such a key.
        if (text.EndsWith(' '))
        {
            throw new ArgumentException(
                $"The field {field} ends with a space. The SQL Server driver does not store such a value, because SQL Server compares texts with no regard to the spaces at their ends.");
        }

        return text;
    }

    private static string Uuid(object? value, string field = "uuid") => Key(value, field, MaxUuidLength);

    private static string Group(object? value) => Key(value, "group_id", MaxGroupIdLength);

    /// <summary>
    /// The rows of a bulk save with one row for each uuid. A later row replaces an earlier one, as in Neo4j.
    /// With <paramref name="unionLabels"/>, the row keeps the labels of each earlier row with its uuid, because
    /// <c>SET n:Label</c> adds a label and removes none.
    /// </summary>
    private static List<object?> LastOfEachUuid(IEnumerable<OrderedDictionary<string, object?>> rows, bool unionLabels = false)
    {
        var byUuid = new OrderedDictionary<string, object?>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            var uuid = SqlServerDb.Required<string>(row, "uuid");
            if (unionLabels && byUuid.TryGetValue(uuid, out var earlier) && earlier is OrderedDictionary<string, object?> before)
            {
                var labels = SqlServerDb.Required<List<object?>>(before, "labels");
                row["labels"] = (List<object?>)[.. labels, .. SqlServerDb.Required<List<object?>>(row, "labels").Where(label => !labels.Contains(label))];
            }

            byUuid.Remove(uuid);
            byUuid[uuid] = row;
        }

        return [.. byUuid.Values];
    }

    /// <summary>
    /// The rows of a bulk save of edges, each with its place in the list. The statement leaves out a row with a missing
    /// end node first, and then takes the last row of each uuid. An earlier row with both end nodes is thus stored
    /// when a later row with its uuid has none, as in Neo4j.
    /// </summary>
    private static List<object?> WithPlace(IEnumerable<OrderedDictionary<string, object?>> rows)
    {
        var result = new List<object?>();
        foreach (var row in rows)
        {
            row["ord"] = (long)result.Count;
            result.Add(row);
        }

        return result;
    }

    // An attribute with no value is not stored: SET n = $map of Neo4j removes a property whose value is null.
    private static OrderedDictionary<string, object?> Rest(OrderedDictionary<string, object?> data, HashSet<string> known)
    {
        var rest = new OrderedDictionary<string, object?>();
        foreach (var (key, value) in data)
        {
            if (!known.Contains(key) && value is not null)
            {
                rest[key] = value;
            }
        }

        return rest;
    }

    private static List<object?>? Numbers(object? value) => value switch
    {
        null => null,
        IEnumerable<double> doubles => [.. doubles.Select(x => (object?)x)],
        System.Collections.IEnumerable items => [.. items.Cast<object?>()],
        _ => throw new ArgumentException("An embedding must be a list of numbers."),
    };

    private static string? Date(object? value) => value switch
    {
        null => null,
        PyDateTime time => SqlServerDb.Iso(time),
        string text => SqlServerDb.Iso(PyDateTime.FromIsoFormat(text)),
        _ => throw new ArgumentException("A date field must be a date."),
    };

    private static List<object?> Strings(object? value) => value switch
    {
        null => [],
        System.Collections.IEnumerable items and not string => [.. items.Cast<object?>()],
        _ => throw new ArgumentException("A list field must be a list."),
    };

    // ------------------------------------------------------------------ entity nodes

    private static readonly HashSet<string> EntityNodeFields =
        new(StringComparer.Ordinal) { "uuid", "name", "group_id", "summary", "created_at", "name_embedding", "labels" };

    private const string EntityNodeColumns =
        "n.uuid AS uuid, n.name AS name, n.group_id AS group_id, n.created_at AS created_at, n.summary AS summary, "
        + "n.labels AS [labels$json], n.attributes AS [attributes$json]";

    private const string EntityNodeEmbedding = ", CAST(n.name_embedding AS nvarchar(max)) AS [name_embedding$json]";

    internal const string EntityNodeColumnsWithEmbedding = EntityNodeColumns + EntityNodeEmbedding;

    internal static OrderedDictionary<string, object?> EntityNodeData(EntityNode node)
    {
        var data = new OrderedDictionary<string, object?>
        {
            ["uuid"] = node.Uuid,
            ["name"] = node.Name,
            ["group_id"] = node.GroupId,
            ["summary"] = node.Summary,
            ["created_at"] = node.CreatedAt,
            ["name_embedding"] = node.NameEmbedding,
            ["labels"] = new PySet<string>(["Entity", .. node.Labels]).ToList(),
        };
        foreach (var (key, value) in node.Attributes)
        {
            data.TryAdd(key, value);
        }

        return data;
    }

    /// <summary>
    /// Saves entity nodes from the dictionaries of the bulk save: the fixed fields, and each other key as an attribute.
    /// The labels of a stored node stay, and the new labels are added, as <c>SET n:Label</c> does.
    /// With <paramref name="insert"/> false the statement changes only the nodes that exist.
    /// </summary>
    internal async Task SaveEntityNodesAsync(
        Transaction? tx,
        IEnumerable<OrderedDictionary<string, object?>> nodes,
        bool insert,
        CancellationToken cancellationToken)
    {
        var rows = LastOfEachUuid(nodes.Select(node => new OrderedDictionary<string, object?>
        {
            ["uuid"] = Uuid(node["uuid"]),
            ["group_id"] = Group(node["group_id"]),
            ["name"] = node["name"],
            ["summary"] = node["summary"],
            ["labels"] = Strings(Py.Get(node, "labels")),
            ["attributes"] = Rest(node, EntityNodeFields),
            ["name_embedding"] = Numbers(Py.Get(node, "name_embedding")),
            ["created_at"] = Date(node["created_at"]),
        }), unionLabels: true);
        if (rows.Count == 0)
        {
            return;
        }

        var insertClause = insert
            ? "WHEN NOT MATCHED THEN INSERT (uuid, group_id, name, summary, labels, attributes, name_embedding, created_at) "
                + $"VALUES (s.uuid, s.group_id, s.name, s.summary, s.labels, s.attributes, CAST(s.name_embedding AS {VectorType}), s.created_at)"
            : string.Empty;
        var sql = $"""
            MERGE graphiti.entity_node WITH (HOLDLOCK) AS t
            USING (
                SELECT j.uuid COLLATE {C} AS uuid, j.group_id, j.name, j.summary, j.labels, j.attributes, j.name_embedding, j.created_at
                FROM OPENJSON(@items) WITH (
                    uuid nvarchar(255) '$.uuid', group_id nvarchar(128) '$.group_id', name nvarchar(max) '$.name',
                    summary nvarchar(max) '$.summary', labels nvarchar(max) '$.labels' AS JSON,
                    attributes nvarchar(max) '$.attributes' AS JSON, name_embedding nvarchar(max) '$.name_embedding' AS JSON,
                    created_at datetimeoffset(7) '$.created_at') AS j
            ) AS s ON t.uuid = s.uuid
            WHEN MATCHED THEN UPDATE SET
                group_id = s.group_id, name = s.name, summary = s.summary, attributes = s.attributes,
                name_embedding = CAST(s.name_embedding AS {VectorType}), created_at = s.created_at,
                labels = (
                    SELECT COALESCE(N'[' + STRING_AGG(CAST(N'"' + STRING_ESCAPE(u.v, 'json') + N'"' AS nvarchar(max)), N',')
                        WITHIN GROUP (ORDER BY u.o) + N']', N'[]')
                    FROM (
                        SELECT x.v, MIN(x.o) AS o
                        FROM (
                            SELECT [value] AS v, CAST([key] AS int) AS o FROM OPENJSON(t.labels)
                            UNION ALL
                            SELECT [value], 1000000 + CAST([key] AS int) FROM OPENJSON(s.labels)
                        ) AS x
                        GROUP BY x.v
                    ) AS u)
            {insertClause};
            """;
        await Db.ExecuteAsync(tx, sql, [SqlServerDb.Json("items", rows)], cancellationToken);
    }

    internal async Task<List<EntityNode>> EntityNodesAsync(
        Transaction? tx,
        string where,
        IReadOnlyList<SqlParameter> parameters,
        CancellationToken cancellationToken,
        string tail = "",
        string top = "",
        bool withEmbedding = false)
    {
        var sql = $"SELECT {top} {EntityNodeColumns}{(withEmbedding ? EntityNodeEmbedding : string.Empty)} "
            + $"FROM graphiti.entity_node AS n WHERE {where} {tail}";
        var records = await Db.QueryAsync(tx, sql, parameters, cancellationToken);
        return records.Select(RecordParsers.EntityNodeFromRecord).ToList();
    }

    internal Task<List<EntityNode>> EntityNodesByUuidsAsync(List<string> uuids, string? groupId, CancellationToken cancellationToken) =>
        EntityNodesAsync(
            null,
            $"n.uuid IN {Items("uuids")}" + (groupId is null ? string.Empty : " AND n.group_id = @group_id"),
            groupId is null
                ? [SqlServerDb.Json("uuids", uuids)]
                : [SqlServerDb.Json("uuids", uuids), SqlServerDb.Text("group_id", groupId)],
            cancellationToken);

    internal Task<List<EntityNode>> EntityNodesByGroupIdsAsync(
        List<string> groupIds, long? limit, string? uuidCursor, bool withEmbedding, CancellationToken cancellationToken)
    {
        var (where, top, parameters) = GroupPage("n", groupIds, limit, uuidCursor);
        return EntityNodesAsync(null, where, parameters, cancellationToken, "ORDER BY n.uuid DESC", top, withEmbedding);
    }

    internal Task<List<EntityNode>> EntityNodesByNamesAsync(List<string> names, List<string> groupIds, CancellationToken cancellationToken) =>
        EntityNodesAsync(
            null,
            $"n.group_id IN {Items("group_ids")} AND EXISTS (SELECT 1 FROM {Items("names")} AS w "
            + "WHERE n.name_hash = HASHBYTES('SHA2_256', CAST(w.v AS nvarchar(max))) AND n.name = w.v)",
            [SqlServerDb.Json("group_ids", groupIds), SqlServerDb.Json("names", names)],
            cancellationToken);

    /// <summary>
    /// The entity nodes of a group that have each given attribute value and each given label:
    /// <c>EntityNode.get_by_attribute_values</c>. A null value matches no node, as a comparison with null in Cypher.
    /// </summary>
    internal Task<List<EntityNode>> EntityNodesByAttributeValuesAsync(
        string groupId, OrderedDictionary<string, object?> attributes, List<string>? nodeLabels, long limit, CancellationToken cancellationToken)
    {
        var parameters = new List<SqlParameter> { SqlServerDb.Text("group_id", groupId), SqlServerDb.Number("limit", limit) };
        var where = "n.group_id = @group_id";
        foreach (var (i, (key, value)) in attributes.Index())
        {
            var index = i.ToString(CultureInfo.InvariantCulture);
            parameters.Add(SqlServerDb.Text("attribute_key_" + index, key));
            var match = $"a.[key] COLLATE {C} = @attribute_key_{index} AND ";
            switch (value)
            {
                case string text:
                    match += $"a.[type] = 1 AND a.[value] COLLATE {C} = @attribute_{index}";
                    parameters.Add(SqlServerDb.Text("attribute_" + index, text));
                    break;
                case bool flag:
                    match += "a.[type] = 3 AND a.[value] = " + (flag ? "N'true'" : "N'false'");
                    break;
                case long or int or double or float:
                    // The value goes as its JSON text, so that the comparison reads both numbers in the same way.
                    match += $"a.[type] = 2 AND {NumbersEqual("a.[value]", "@attribute_" + index)}";
                    parameters.Add(SqlServerDb.Text("attribute_" + index, SqlServerDb.ToJson(value)));
                    break;
                case System.Collections.IDictionary:
                    // Neo4j stores no map as a property, so no node has such a value.
                    match += "1 = 0";
                    break;
                case System.Collections.IEnumerable:
                    // Two lists are equal when they have the same length and each pair of items is equal. Two numbers
                    // compare as numbers, so 1 is equal to 1.0 and 0.0 is equal to -0.0, as in Cypher. A null item is
                    // equal to nothing. A list or a map inside the list compares by its JSON text. Each test gives
                    // true or false and never the unknown value of SQL, because NOT of the unknown value selects no row.
                    match += $"a.[type] = 4 AND NOT EXISTS (SELECT 1 FROM OPENJSON(a.[value]) AS x "
                        + $"FULL JOIN OPENJSON(@attribute_{index}) AS y ON x.[key] = y.[key] "
                        + "WHERE x.[key] IS NULL OR y.[key] IS NULL OR x.[type] <> y.[type] OR x.[type] = 0 OR NOT ("
                        + $"(x.[type] = 2 AND {NumbersEqual("x.[value]", "y.[value]")}) "
                        + $"OR (x.[type] <> 2 AND x.[value] COLLATE {C} = y.[value] COLLATE {C})))";
                    parameters.Add(SqlServerDb.Json("attribute_" + index, value));
                    break;
                default:
                    match += "1 = 0";
                    break;
            }

            where += $" AND EXISTS (SELECT 1 FROM OPENJSON(n.attributes) AS a WHERE {match})";
        }

        foreach (var (i, label) in (nodeLabels ?? []).Index())
        {
            var name = "label_" + i.ToString(CultureInfo.InvariantCulture);
            parameters.Add(SqlServerDb.Text(name, label));
            where += $" AND EXISTS (SELECT 1 FROM OPENJSON(n.labels) AS l WHERE l.[value] COLLATE {C} = @{name})";
        }

        return EntityNodesAsync(null, where, parameters, cancellationToken, top: "TOP (@limit)");
    }

    /// <summary>
    /// The SQL test that two JSON number texts are the same number, as Cypher compares numbers: 1 is equal to 1.0,
    /// 0.0 is equal to -0.0, and two numbers that differ are not equal, also above 2^53. A text with no point and
    /// no exponent is a whole number of 64 bits, and each other text is a 64-bit float. The JSON writer gives one
    /// text for one number, so two equal texts are equal numbers, and two whole numbers with different texts are
    /// not equal. Two floats compare as <c>float</c>. A whole number n and a float d are equal when n as a float is
    /// d and d as a whole number is n: the first test alone takes 2^53 + 1 for 2^53. SQL Server reads a float
    /// below the smallest normal float as zero, so a float that reads as zero is equal to zero only when its text
    /// has no digit from 1 to 9. The test gives true or false and never the unknown value of SQL.
    /// </summary>
    private static string NumbersEqual(string x, string y)
    {
        const string Float = "LIKE '%[.eE]%'";

        // The float is the first argument and the whole number is the second.
        static string Mixed(string d, string n) =>
            $"IIF(TRY_CONVERT(float, {d}) = TRY_CONVERT(float, {n}) "
            + $"AND TRY_CONVERT(bigint, TRY_CONVERT(float, {d})) = TRY_CONVERT(bigint, {n}) "
            + $"AND (TRY_CONVERT(float, {d}) <> 0 OR {d} NOT LIKE '%[1-9]%'), 1, 0)";

        return $"CASE WHEN {x} COLLATE {C} = {y} COLLATE {C} THEN 1 "
            + $"WHEN {x} NOT {Float} AND {y} NOT {Float} THEN 0 "
            + $"WHEN {x} {Float} AND {y} {Float} THEN IIF(TRY_CONVERT(float, {x}) = TRY_CONVERT(float, {y}) "
            + $"AND (TRY_CONVERT(float, {x}) <> 0 OR ({x} NOT LIKE '%[1-9]%' AND {y} NOT LIKE '%[1-9]%')), 1, 0) "
            + $"WHEN {x} {Float} THEN {Mixed(x, y)} ELSE {Mixed(y, x)} END = 1";
    }

    /// <summary>The embeddings of entity nodes by uuid. A node with no stored embedding has the value null.</summary>
    internal Task<OrderedDictionary<string, List<double>?>> EntityNodeEmbeddingsAsync(List<string> uuids, CancellationToken cancellationToken) =>
        EmbeddingsAsync("entity_node", "name_embedding", uuids, cancellationToken);

    // ------------------------------------------------------------------ episodic nodes

    private const string EpisodicNodeColumns =
        "e.content AS content, e.created_at AS created_at, e.valid_at AS valid_at, e.uuid AS uuid, e.name AS name, "
        + "e.group_id AS group_id, e.source_description AS source_description, e.source AS source, "
        + "e.entity_edges AS [entity_edges$json]";

    internal static OrderedDictionary<string, object?> EpisodicNodeData(EpisodicNode node) => new()
    {
        ["uuid"] = node.Uuid,
        ["name"] = node.Name,
        ["group_id"] = node.GroupId,
        ["source_description"] = node.SourceDescription,
        ["source"] = Py.Str(Py.EnumValue(node.Source)),
        ["content"] = node.Content,
        ["entity_edges"] = node.EntityEdges,
        ["created_at"] = node.CreatedAt,
        ["valid_at"] = node.ValidAt,
    };

    internal async Task SaveEpisodicNodesAsync(
        Transaction? tx,
        IEnumerable<OrderedDictionary<string, object?>> nodes,
        CancellationToken cancellationToken)
    {
        var rows = LastOfEachUuid(nodes.Select(node => new OrderedDictionary<string, object?>
        {
            ["uuid"] = Uuid(node["uuid"]),
            ["group_id"] = Group(node["group_id"]),
            ["name"] = node["name"],
            ["source"] = node["source"] is string source ? source : Py.Str(Py.EnumValue(Py.AsEnum<EpisodeType>(node["source"]))),
            ["source_description"] = node["source_description"],
            ["content"] = node["content"],
            ["entity_edges"] = Strings(Py.Get(node, "entity_edges")),
            ["created_at"] = Date(node["created_at"]),
            ["valid_at"] = Date(node["valid_at"]),
        }));
        if (rows.Count == 0)
        {
            return;
        }

        var sql = $"""
            MERGE graphiti.episodic_node WITH (HOLDLOCK) AS t
            USING (
                SELECT j.uuid COLLATE {C} AS uuid, j.group_id, j.name, j.source, j.source_description, j.content, j.entity_edges, j.created_at, j.valid_at
                FROM OPENJSON(@items) WITH (
                    uuid nvarchar(255) '$.uuid', group_id nvarchar(128) '$.group_id', name nvarchar(max) '$.name',
                    source nvarchar(64) '$.source', source_description nvarchar(max) '$.source_description',
                    content nvarchar(max) '$.content', entity_edges nvarchar(max) '$.entity_edges' AS JSON,
                    created_at datetimeoffset(7) '$.created_at', valid_at datetimeoffset(7) '$.valid_at') AS j
            ) AS s ON t.uuid = s.uuid
            WHEN MATCHED THEN UPDATE SET
                group_id = s.group_id, name = s.name, source = s.source, source_description = s.source_description,
                content = s.content, entity_edges = s.entity_edges, created_at = s.created_at, valid_at = s.valid_at
            WHEN NOT MATCHED THEN INSERT (uuid, group_id, name, source, source_description, content, entity_edges, created_at, valid_at)
                VALUES (s.uuid, s.group_id, s.name, s.source, s.source_description, s.content, s.entity_edges, s.created_at, s.valid_at);
            """;
        await Db.ExecuteAsync(tx, sql, [SqlServerDb.Json("items", rows)], cancellationToken);
    }

    internal async Task<List<EpisodicNode>> EpisodicNodesAsync(
        Transaction? tx,
        string from,
        IReadOnlyList<SqlParameter> parameters,
        CancellationToken cancellationToken,
        string top = "",
        bool distinct = false)
    {
        // DISTINCT cannot compare nvarchar(max) columns of large rows fast, so it works on the uuid.
        var sql = distinct
            ? $"SELECT {top} {EpisodicNodeColumns} FROM graphiti.episodic_node AS e WHERE e.uuid IN (SELECT e.uuid {from})"
            : $"SELECT {top} {EpisodicNodeColumns} {from}";
        var records = await Db.QueryAsync(tx, sql, parameters, cancellationToken);
        return records.Select(RecordParsers.EpisodicNodeFromRecord).ToList();
    }

    internal Task<List<EpisodicNode>> EpisodicNodesByUuidsAsync(List<string> uuids, CancellationToken cancellationToken) =>
        EpisodicNodesAsync(
            null,
            $"FROM graphiti.episodic_node AS e WHERE e.uuid IN {Items("uuids")}",
            [SqlServerDb.Json("uuids", uuids)],
            cancellationToken);

    internal Task<List<EpisodicNode>> EpisodicNodesByGroupIdsAsync(
        List<string> groupIds, long? limit, string? uuidCursor, CancellationToken cancellationToken)
    {
        var (where, top, parameters) = GroupPage("e", groupIds, limit, uuidCursor);
        return EpisodicNodesAsync(
            null, $"FROM graphiti.episodic_node AS e WHERE {where} ORDER BY e.uuid DESC", parameters, cancellationToken, top);
    }

    internal Task<List<EpisodicNode>> EpisodicNodesByEntityNodeUuidAsync(string entityNodeUuid, CancellationToken cancellationToken) =>
        EpisodicNodesAsync(
            null,
            "FROM graphiti.episodic_node AS e JOIN graphiti.episodic_edge AS r ON r.source_node_uuid = e.uuid "
            + "WHERE r.target_node_uuid = @entity_node_uuid",
            [SqlServerDb.Text("entity_node_uuid", entityNodeUuid)],
            cancellationToken,
            distinct: true);

    /// <summary>
    /// The last <paramref name="lastN"/> episodes at or before the reference time, oldest first:
    /// <c>retrieve_episodes</c> of <c>graph_data_operations.py</c>.
    /// </summary>
    /// <remarks>
    /// With <paramref name="operationsForm"/>, the function follows <c>retrieve_episodes</c> of the Neo4j operations
    /// class: the result is newest first, an empty source is no filter, and a saga with no group is no filter.
    /// </remarks>
    internal async Task<List<EpisodicNode>> RetrieveEpisodesAsync(
        PyDateTime referenceTime,
        long lastN,
        List<string>? groupIds,
        string? source,
        string? saga,
        CancellationToken cancellationToken,
        bool operationsForm = false)
    {
        if (operationsForm)
        {
            source = string.IsNullOrEmpty(source) ? null : source;
            saga = groupIds is { Count: > 0 } ? saga : null;
        }

        var parameters = new List<SqlParameter>
        {
            SqlServerDb.Time("reference_time", referenceTime),
            SqlServerDb.Number("num_episodes", lastN),
        };
        var filter = string.Empty;
        if (source is not null)
        {
            filter += " AND e.source = @source";
            parameters.Add(SqlServerDb.Text("source", source));
        }

        string from;
        if (saga is not null)
        {
            // The Cypher query compares the group with a null parameter when the caller gives no group, and finds nothing.
            parameters.Add(SqlServerDb.Text("saga_name", saga));
            parameters.Add(SqlServerDb.Text("group_id", groupIds is { Count: > 0 } ? groupIds[0] : null));
            from = "FROM graphiti.saga_node AS s JOIN graphiti.has_episode_edge AS h ON h.source_node_uuid = s.uuid "
                + "JOIN graphiti.episodic_node AS e ON e.uuid = h.target_node_uuid "
                + "WHERE s.group_id = @group_id AND s.name_hash = HASHBYTES('SHA2_256', @saga_name) AND s.name = @saga_name "
                + "AND e.valid_at <= @reference_time" + filter;
        }
        else
        {
            if (groupIds is { Count: > 0 })
            {
                filter += $" AND e.group_id IN {Items("group_ids")}";
                parameters.Add(SqlServerDb.Json("group_ids", groupIds));
            }

            from = "FROM graphiti.episodic_node AS e WHERE e.valid_at <= @reference_time" + filter;
        }

        var episodes = await EpisodicNodesAsync(
            null, from + " ORDER BY e.valid_at DESC, e.created_at DESC", parameters, cancellationToken, "TOP (@num_episodes)");
        if (!operationsForm)
        {
            episodes.Reverse();
        }

        return episodes;
    }

    // ------------------------------------------------------------------ community nodes

    private const string CommunityNodeColumns =
        "c.uuid AS uuid, c.name AS name, c.group_id AS group_id, c.created_at AS created_at, "
        + "CAST(c.name_embedding AS nvarchar(max)) AS [name_embedding$json], c.summary AS summary";

    internal static OrderedDictionary<string, object?> CommunityNodeData(CommunityNode node) => new()
    {
        ["uuid"] = node.Uuid,
        ["name"] = node.Name,
        ["group_id"] = node.GroupId,
        ["summary"] = node.Summary,
        ["created_at"] = node.CreatedAt,
        ["name_embedding"] = node.NameEmbedding,
    };

    internal async Task SaveCommunityNodesAsync(
        Transaction? tx, IEnumerable<OrderedDictionary<string, object?>> nodes, CancellationToken cancellationToken)
    {
        var rows = LastOfEachUuid(nodes.Select(node => new OrderedDictionary<string, object?>
        {
            ["uuid"] = Uuid(node["uuid"]),
            ["group_id"] = Group(node["group_id"]),
            ["name"] = node["name"],
            ["summary"] = Py.Get(node, "summary") ?? string.Empty,
            ["name_embedding"] = Numbers(Py.Get(node, "name_embedding")),
            ["created_at"] = Date(node["created_at"]),
        }));
        if (rows.Count == 0)
        {
            return;
        }

        var sql = $"""
            MERGE graphiti.community_node WITH (HOLDLOCK) AS t
            USING (
                SELECT j.uuid COLLATE {C} AS uuid, j.group_id, j.name, j.summary, j.name_embedding, j.created_at
                FROM OPENJSON(@items) WITH (
                    uuid nvarchar(255) '$.uuid', group_id nvarchar(128) '$.group_id', name nvarchar(max) '$.name',
                    summary nvarchar(max) '$.summary', name_embedding nvarchar(max) '$.name_embedding' AS JSON,
                    created_at datetimeoffset(7) '$.created_at') AS j
            ) AS s ON t.uuid = s.uuid
            WHEN MATCHED THEN UPDATE SET
                group_id = s.group_id, name = s.name, summary = s.summary,
                name_embedding = CAST(s.name_embedding AS {VectorType}), created_at = s.created_at
            WHEN NOT MATCHED THEN INSERT (uuid, group_id, name, summary, name_embedding, created_at)
                VALUES (s.uuid, s.group_id, s.name, s.summary, CAST(s.name_embedding AS {VectorType}), s.created_at);
            """;
        await Db.ExecuteAsync(tx, sql, [SqlServerDb.Json("items", rows)], cancellationToken);
    }

    internal async Task<List<CommunityNode>> CommunityNodesAsync(
        Transaction? tx,
        string from,
        IReadOnlyList<SqlParameter> parameters,
        CancellationToken cancellationToken,
        string top = "")
    {
        var records = await Db.QueryAsync(tx, $"SELECT {top} {CommunityNodeColumns} {from}", parameters, cancellationToken);
        return records.Select(RecordParsers.CommunityNodeFromRecord).ToList();
    }

    internal Task<List<CommunityNode>> CommunityNodesByUuidsAsync(List<string> uuids, CancellationToken cancellationToken) =>
        CommunityNodesAsync(
            null,
            $"FROM graphiti.community_node AS c WHERE c.uuid IN {Items("uuids")}",
            [SqlServerDb.Json("uuids", uuids)],
            cancellationToken);

    internal Task<List<CommunityNode>> CommunityNodesByGroupIdsAsync(
        List<string> groupIds, long? limit, string? uuidCursor, CancellationToken cancellationToken)
    {
        var (where, top, parameters) = GroupPage("c", groupIds, limit, uuidCursor);
        return CommunityNodesAsync(
            null, $"FROM graphiti.community_node AS c WHERE {where} ORDER BY c.uuid DESC", parameters, cancellationToken, top);
    }

    internal Task<OrderedDictionary<string, List<double>?>> CommunityNodeEmbeddingsAsync(List<string> uuids, CancellationToken cancellationToken) =>
        EmbeddingsAsync("community_node", "name_embedding", uuids, cancellationToken);

    // ------------------------------------------------------------------ saga nodes

    internal const string SagaNodeColumns =
        "s.uuid AS uuid, s.name AS name, s.group_id AS group_id, s.created_at AS created_at, s.summary AS summary, "
        + "s.first_episode_uuid AS first_episode_uuid, s.last_episode_uuid AS last_episode_uuid, "
        + "s.last_summarized_at AS last_summarized_at, s.last_summarized_episode_valid_at AS last_summarized_episode_valid_at";

    internal static OrderedDictionary<string, object?> SagaNodeData(SagaNode node) => new()
    {
        ["uuid"] = node.Uuid,
        ["name"] = node.Name,
        ["group_id"] = node.GroupId,
        ["created_at"] = node.CreatedAt,
        ["summary"] = node.Summary,
        ["first_episode_uuid"] = node.FirstEpisodeUuid,
        ["last_episode_uuid"] = node.LastEpisodeUuid,
        ["last_summarized_at"] = node.LastSummarizedAt,
        ["last_summarized_episode_valid_at"] = node.LastSummarizedEpisodeValidAt,
    };

    internal async Task SaveSagaNodesAsync(
        Transaction? tx, IEnumerable<OrderedDictionary<string, object?>> nodes, CancellationToken cancellationToken)
    {
        var rows = LastOfEachUuid(nodes.Select(node => new OrderedDictionary<string, object?>
        {
            ["uuid"] = Uuid(node["uuid"]),
            ["group_id"] = Group(node["group_id"]),
            ["name"] = node["name"],
            ["summary"] = Py.Get(node, "summary") ?? string.Empty,
            ["first_episode_uuid"] = Py.Get(node, "first_episode_uuid"),
            ["last_episode_uuid"] = Py.Get(node, "last_episode_uuid"),
            ["last_summarized_at"] = Date(Py.Get(node, "last_summarized_at")),
            ["last_summarized_episode_valid_at"] = Date(Py.Get(node, "last_summarized_episode_valid_at")),
            ["created_at"] = Date(node["created_at"]),
        }));
        if (rows.Count == 0)
        {
            return;
        }

        var sql = $"""
            MERGE graphiti.saga_node WITH (HOLDLOCK) AS t
            USING (
                SELECT j.uuid COLLATE {C} AS uuid, j.group_id, j.name, j.summary, j.first_episode_uuid, j.last_episode_uuid,
                    j.last_summarized_at, j.last_summarized_episode_valid_at, j.created_at
                FROM OPENJSON(@items) WITH (
                    uuid nvarchar(255) '$.uuid', group_id nvarchar(128) '$.group_id', name nvarchar(max) '$.name',
                    summary nvarchar(max) '$.summary', first_episode_uuid nvarchar(255) '$.first_episode_uuid',
                    last_episode_uuid nvarchar(255) '$.last_episode_uuid', last_summarized_at datetimeoffset(7) '$.last_summarized_at',
                    last_summarized_episode_valid_at datetimeoffset(7) '$.last_summarized_episode_valid_at',
                    created_at datetimeoffset(7) '$.created_at') AS j
            ) AS s ON t.uuid = s.uuid
            WHEN MATCHED THEN UPDATE SET
                group_id = s.group_id, name = s.name, summary = s.summary, first_episode_uuid = s.first_episode_uuid,
                last_episode_uuid = s.last_episode_uuid, last_summarized_at = s.last_summarized_at,
                last_summarized_episode_valid_at = s.last_summarized_episode_valid_at, created_at = s.created_at
            WHEN NOT MATCHED THEN INSERT (uuid, group_id, name, summary, first_episode_uuid, last_episode_uuid,
                    last_summarized_at, last_summarized_episode_valid_at, created_at)
                VALUES (s.uuid, s.group_id, s.name, s.summary, s.first_episode_uuid, s.last_episode_uuid,
                    s.last_summarized_at, s.last_summarized_episode_valid_at, s.created_at);
            """;
        await Db.ExecuteAsync(tx, sql, [SqlServerDb.Json("items", rows)], cancellationToken);
    }

    internal async Task<List<SagaNode>> SagaNodesAsync(
        Transaction? tx,
        string from,
        IReadOnlyList<SqlParameter> parameters,
        CancellationToken cancellationToken,
        string top = "")
    {
        var records = await Db.QueryAsync(tx, $"SELECT {top} {SagaNodeColumns} {from}", parameters, cancellationToken);
        return records.Select(Nodes.GetSagaNodeFromRecord).ToList();
    }

    internal Task<List<SagaNode>> SagaNodesByUuidsAsync(List<string> uuids, CancellationToken cancellationToken) =>
        SagaNodesAsync(
            null, $"FROM graphiti.saga_node AS s WHERE s.uuid IN {Items("uuids")}", [SqlServerDb.Json("uuids", uuids)], cancellationToken);

    internal Task<List<SagaNode>> SagaNodesByGroupIdsAsync(
        List<string> groupIds, long? limit, string? uuidCursor, CancellationToken cancellationToken)
    {
        var (where, top, parameters) = GroupPage("s", groupIds, limit, uuidCursor);
        return SagaNodesAsync(null, $"FROM graphiti.saga_node AS s WHERE {where} ORDER BY s.uuid DESC", parameters, cancellationToken, top);
    }

    /// <summary>The uuid of the episode of a saga that came before the current one, or null.</summary>
    internal async Task<string?> SagaPreviousEpisodeUuidAsync(string sagaUuid, string currentEpisodeUuid, CancellationToken cancellationToken)
    {
        var records = await Db.QueryAsync(
            null,
            "SELECT TOP (1) e.uuid AS uuid FROM graphiti.has_episode_edge AS h "
            + "JOIN graphiti.episodic_node AS e ON e.uuid = h.target_node_uuid "
            + "WHERE h.source_node_uuid = @saga_uuid AND e.uuid <> @current_episode_uuid "
            + "ORDER BY e.valid_at DESC, e.created_at DESC",
            [SqlServerDb.Text("saga_uuid", sagaUuid), SqlServerDb.Text("current_episode_uuid", currentEpisodeUuid)],
            cancellationToken);
        return records.Count > 0 ? (string?)records[0]["uuid"] : null;
    }

    /// <summary>The content and the two dates of the episodes of a saga, oldest first.</summary>
    internal Task<List<OrderedDictionary<string, object?>>> SagaEpisodeContentsAsync(
        string sagaUuid, PyDateTime? since, long limit, CancellationToken cancellationToken)
    {
        var parameters = new List<SqlParameter> { SqlServerDb.Text("saga_uuid", sagaUuid), SqlServerDb.Number("limit", limit) };
        var filter = string.Empty;
        if (since is not null)
        {
            filter = " AND e.created_at > @since";
            parameters.Add(SqlServerDb.Time("since", since));
        }

        return Db.QueryAsync(
            null,
            "SELECT TOP (@limit) e.content AS content, e.valid_at AS valid_at, e.created_at AS created_at "
            + "FROM graphiti.saga_node AS s JOIN graphiti.has_episode_edge AS h ON h.source_node_uuid = s.uuid "
            + "JOIN graphiti.episodic_node AS e ON e.uuid = h.target_node_uuid "
            + "WHERE s.uuid = @saga_uuid AND e.group_id = s.group_id" + filter
            + " ORDER BY e.created_at ASC, e.valid_at ASC",
            parameters,
            cancellationToken);
    }

    // ------------------------------------------------------------------ shared reads and deletes

    private static (string Where, string Top, List<SqlParameter> Parameters) GroupPage(
        string alias, List<string> groupIds, long? limit, string? uuidCursor)
    {
        var parameters = new List<SqlParameter> { SqlServerDb.Json("group_ids", groupIds) };
        var where = $"{alias}.group_id IN {Items("group_ids")}";
        if (!string.IsNullOrEmpty(uuidCursor))
        {
            where += $" AND {alias}.uuid < @uuid";
            parameters.Add(SqlServerDb.Text("uuid", uuidCursor));
        }

        var top = string.Empty;
        if (limit is { } count)
        {
            top = "TOP (@limit)";
            parameters.Add(SqlServerDb.Number("limit", count));
        }

        return (where, top, parameters);
    }

    private async Task<OrderedDictionary<string, List<double>?>> EmbeddingsAsync(
        string table, string column, List<string> uuids, CancellationToken cancellationToken)
    {
        var records = await Db.QueryAsync(
            null,
            $"SELECT x.uuid AS uuid, CAST(x.{column} AS nvarchar(max)) AS [embedding$json] FROM graphiti.{table} AS x WHERE x.uuid IN {Items("uuids")}",
            [SqlServerDb.Json("uuids", uuids)],
            cancellationToken);
        var result = new OrderedDictionary<string, List<double>?>(StringComparer.Ordinal);
        foreach (var record in records)
        {
            result[SqlServerDb.Required<string>(record, "uuid")] = record["embedding"] is List<object?> items
                ? [.. items.Select(Py.AsDouble)]
                : null;
        }

        return result;
    }

    // The node table of each end of each edge table. Two node tables can hold the same uuid, so a node delete
    // removes an edge only where the end of the edge is a node of the deleted kind.
    private static readonly (string Table, string[] Source, string[] Target)[] EdgeEnds =
    [
        ("entity_edge", ["entity_node"], ["entity_node"]),
        ("episodic_edge", ["episodic_node"], ["entity_node"]),
        ("community_edge", ["community_node"], ["entity_node", "community_node"]),
        ("has_episode_edge", ["saga_node"], ["episodic_node"]),
        ("next_episode_edge", ["episodic_node"], ["episodic_node"]),
    ];

    /// <summary>
    /// Deletes the nodes of one or more node tables that a condition selects, with each edge at such a node:
    /// <c>DETACH DELETE</c>. The condition reads the node as <c>n</c>.
    /// </summary>
    internal Task DeleteNodesAsync(
        Transaction? tx,
        IReadOnlyList<string> tables,
        string where,
        IReadOnlyList<SqlParameter> parameters,
        CancellationToken cancellationToken)
    {
        var select = string.Join(
            " UNION ALL ",
            tables.Select(table => $"SELECT N'{table}', n.uuid FROM graphiti.{table} AS n WHERE {where}"));

        static string Ids(IEnumerable<string> kinds) =>
            "(SELECT uuid FROM @ids WHERE kind IN (" + string.Join(", ", kinds.Select(kind => $"N'{kind}'")) + "))";

        var deletes = new StringBuilder();
        foreach (var (table, source, target) in EdgeEnds)
        {
            var ends = new List<string>();
            if (source.Intersect(tables).ToList() is { Count: > 0 } sources)
            {
                ends.Add($"e.source_node_uuid IN {Ids(sources)}");
            }

            if (target.Intersect(tables).ToList() is { Count: > 0 } targets)
            {
                // The target of a community edge is an entity or a community, and the edge does not store which.
                // When a node of another kind has the uuid and stays, the edge stays with it.
                foreach (var kind in targets)
                {
                    var others = target.Where(other => other != kind).Select(other =>
                        $" AND NOT EXISTS (SELECT 1 FROM graphiti.{other} AS o WHERE o.uuid = e.target_node_uuid AND o.uuid NOT IN {Ids([other])})");
                    ends.Add($"(e.target_node_uuid IN {Ids([kind])}{string.Concat(others)})");
                }
            }

            if (ends.Count > 0)
            {
                deletes.Append(CultureInfo.InvariantCulture, $"DELETE e FROM graphiti.{table} AS e WHERE {string.Join(" OR ", ends)};\n");
            }
        }

        var nodes = string.Concat(tables.Select(table =>
            $"DELETE n FROM graphiti.{table} AS n WHERE n.uuid IN {Ids([table])};\n"));
        var body = $"DECLARE @ids TABLE (kind nvarchar(32) NOT NULL, uuid nvarchar(255) COLLATE {C} NOT NULL, PRIMARY KEY (kind, uuid));\n"
            + $"INSERT @ids (kind, uuid) {select};\n{deletes}{nodes}";
        return Db.ExecuteAsync(tx, Atomic(tx, body), parameters, cancellationToken);
    }

    /// <summary>Deletes nodes by uuid. With a group, only a node of that group goes.</summary>
    internal Task DeleteNodesByUuidsAsync(
        Transaction? tx, IReadOnlyList<string> tables, List<string> uuids, CancellationToken cancellationToken, string? groupId = null)
    {
        var parameters = new List<SqlParameter> { SqlServerDb.Json("uuids", uuids) };
        var where = $"n.uuid IN {Items("uuids")}";
        if (groupId is not null)
        {
            where += " AND n.group_id = @group_id";
            parameters.Add(SqlServerDb.Text("group_id", groupId));
        }

        return DeleteNodesAsync(tx, tables, where, parameters, cancellationToken);
    }

    internal Task DeleteNodesByGroupIdsAsync(Transaction? tx, IReadOnlyList<string> tables, List<string> groupIds, CancellationToken cancellationToken) =>
        DeleteNodesAsync(tx, tables, $"n.group_id IN {Items("group_ids")}", [SqlServerDb.Json("group_ids", groupIds)], cancellationToken);

    /// <summary>Deletes each row of each table: <c>MATCH (n) DETACH DELETE n</c>.</summary>
    internal Task DeleteAllAsync(Transaction? tx, CancellationToken cancellationToken)
    {
        var body = string.Concat(EdgeTables.Concat(NodeTables).Select(table => $"DELETE FROM graphiti.{table};\n"));
        return Db.ExecuteAsync(tx, Atomic(tx, body), [], cancellationToken);
    }

    internal static IReadOnlyList<string> AllNodeTables => NodeTables;

    // A batch of statements with no transaction of the caller runs in a transaction of its own.
    private static string Atomic(Transaction? tx, string body) =>
        tx is not null ? body : "SET XACT_ABORT ON;\nBEGIN TRANSACTION;\n" + body + "COMMIT TRANSACTION;";
}

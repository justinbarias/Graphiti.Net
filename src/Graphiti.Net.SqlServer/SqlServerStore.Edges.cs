namespace Graphiti.SqlServer;

using Graphiti.Core;
using Graphiti.Core.Driver;
using Graphiti.PyCompat;
using Microsoft.Data.SqlClient;

/// <summary>The edge statements of the store.</summary>
internal sealed partial class SqlServerStore
{
    // ------------------------------------------------------------------ entity edges

    private static readonly HashSet<string> EntityEdgeFields = new(StringComparer.Ordinal)
    {
        "uuid", "source_node_uuid", "target_node_uuid", "name", "fact", "group_id", "episodes", "created_at",
        "expired_at", "valid_at", "invalid_at", "reference_time", "fact_embedding",
    };

    internal const string EntityEdgeColumns =
        "e.uuid AS uuid, e.source_node_uuid AS source_node_uuid, e.target_node_uuid AS target_node_uuid, "
        + "e.group_id AS group_id, e.name AS name, e.fact AS fact, e.episodes AS [episodes$json], "
        + "e.created_at AS created_at, e.expired_at AS expired_at, e.valid_at AS valid_at, e.invalid_at AS invalid_at, "
        + "e.reference_time AS reference_time, e.attributes AS [attributes$json]";

    internal const string EntityEdgeEmbedding = ", CAST(e.fact_embedding AS nvarchar(max)) AS [fact_embedding$json]";

    /// <summary>An entity edge with its two end nodes, for a filter that reads the nodes.</summary>
    internal const string EntityEdgeFrom =
        "FROM graphiti.entity_edge AS e JOIN graphiti.entity_node AS n ON n.uuid = e.source_node_uuid "
        + "JOIN graphiti.entity_node AS m ON m.uuid = e.target_node_uuid";

    internal static OrderedDictionary<string, object?> EntityEdgeData(EntityEdge edge)
    {
        var data = new OrderedDictionary<string, object?>
        {
            ["uuid"] = edge.Uuid,
            ["source_node_uuid"] = edge.SourceNodeUuid,
            ["target_node_uuid"] = edge.TargetNodeUuid,
            ["name"] = edge.Name,
            ["fact"] = edge.Fact,
            ["group_id"] = edge.GroupId,
            ["episodes"] = edge.Episodes,
            ["created_at"] = edge.CreatedAt,
            ["expired_at"] = edge.ExpiredAt,
            ["valid_at"] = edge.ValidAt,
            ["invalid_at"] = edge.InvalidAt,
            ["reference_time"] = edge.ReferenceTime,
            ["fact_embedding"] = edge.FactEmbedding,
        };
        foreach (var (key, value) in edge.Attributes)
        {
            data.TryAdd(key, value);
        }

        return data;
    }

    /// <summary>
    /// Saves entity edges from the dictionaries of the bulk save. An edge with an end node that is not stored is left
    /// out with no error, as the Cypher query matches both nodes before it merges the edge.
    /// With <paramref name="insert"/> false the statement changes only the edges that exist.
    /// </summary>
    internal async Task SaveEntityEdgesAsync(
        Transaction? tx,
        IEnumerable<OrderedDictionary<string, object?>> edges,
        bool insert,
        CancellationToken cancellationToken)
    {
        var rows = WithPlace(edges.Select(edge => new OrderedDictionary<string, object?>
        {
            ["uuid"] = Uuid(edge["uuid"]),
            ["group_id"] = Group(edge["group_id"]),
            ["source_node_uuid"] = Uuid(edge["source_node_uuid"], "source_node_uuid"),
            ["target_node_uuid"] = Uuid(edge["target_node_uuid"], "target_node_uuid"),
            ["name"] = edge["name"],
            ["fact"] = edge["fact"],
            ["fact_embedding"] = Numbers(Py.Get(edge, "fact_embedding")),
            ["episodes"] = Strings(Py.Get(edge, "episodes")),
            ["attributes"] = Rest(edge, EntityEdgeFields),
            ["created_at"] = Date(edge["created_at"]),
            ["expired_at"] = Date(Py.Get(edge, "expired_at")),
            ["valid_at"] = Date(Py.Get(edge, "valid_at")),
            ["invalid_at"] = Date(Py.Get(edge, "invalid_at")),
            ["reference_time"] = Date(Py.Get(edge, "reference_time")),
        }));
        if (rows.Count == 0)
        {
            return;
        }

        var insertClause = insert
            ? "WHEN NOT MATCHED THEN INSERT (uuid, group_id, source_node_uuid, target_node_uuid, name, fact, fact_embedding, "
                + "episodes, attributes, created_at, expired_at, valid_at, invalid_at, reference_time) "
                + $"VALUES (s.uuid, s.group_id, s.source_node_uuid, s.target_node_uuid, s.name, s.fact, CAST(s.fact_embedding AS {VectorType}), "
                + "s.episodes, s.attributes, s.created_at, s.expired_at, s.valid_at, s.invalid_at, s.reference_time)"
            : string.Empty;
        var sql = $"""
            MERGE graphiti.entity_edge WITH (HOLDLOCK) AS t
            USING (
                SELECT r.* FROM (
                SELECT j.uuid COLLATE {C} AS uuid, j.group_id, j.source_node_uuid COLLATE {C} AS source_node_uuid,
                    j.target_node_uuid COLLATE {C} AS target_node_uuid, j.name, j.fact, j.fact_embedding, j.episodes,
                    j.attributes, j.created_at, j.expired_at, j.valid_at, j.invalid_at, j.reference_time,
                    ROW_NUMBER() OVER (PARTITION BY j.uuid COLLATE {C} ORDER BY j.ord DESC) AS place
                FROM OPENJSON(@items) WITH (
                    ord bigint '$.ord',
                    uuid nvarchar(255) '$.uuid', group_id nvarchar(128) '$.group_id',
                    source_node_uuid nvarchar(255) '$.source_node_uuid', target_node_uuid nvarchar(255) '$.target_node_uuid',
                    name nvarchar(max) '$.name', fact nvarchar(max) '$.fact', fact_embedding nvarchar(max) '$.fact_embedding' AS JSON,
                    episodes nvarchar(max) '$.episodes' AS JSON, attributes nvarchar(max) '$.attributes' AS JSON,
                    created_at datetimeoffset(7) '$.created_at', expired_at datetimeoffset(7) '$.expired_at',
                    valid_at datetimeoffset(7) '$.valid_at', invalid_at datetimeoffset(7) '$.invalid_at',
                    reference_time datetimeoffset(7) '$.reference_time') AS j
                WHERE EXISTS (SELECT 1 FROM graphiti.entity_node AS a WHERE a.uuid = j.source_node_uuid COLLATE {C})
                  AND EXISTS (SELECT 1 FROM graphiti.entity_node AS b WHERE b.uuid = j.target_node_uuid COLLATE {C})
            ) AS r WHERE r.place = 1
            ) AS s ON t.uuid = s.uuid
            WHEN MATCHED THEN UPDATE SET
                group_id = s.group_id, source_node_uuid = s.source_node_uuid, target_node_uuid = s.target_node_uuid,
                name = s.name, fact = s.fact, fact_embedding = CAST(s.fact_embedding AS {VectorType}), episodes = s.episodes,
                attributes = s.attributes, created_at = s.created_at, expired_at = s.expired_at, valid_at = s.valid_at,
                invalid_at = s.invalid_at, reference_time = s.reference_time
            {insertClause};
            """;
        await Db.ExecuteAsync(tx, sql, [SqlServerDb.Json("items", rows)], cancellationToken);
    }

    /// <summary>Reads entity edges. The text after the columns starts at <c>FROM</c> and reads the edge as <c>e</c>.</summary>
    internal async Task<List<EntityEdge>> EntityEdgesAsync(
        Transaction? tx,
        string from,
        IReadOnlyList<SqlParameter> parameters,
        CancellationToken cancellationToken,
        string top = "",
        bool withEmbedding = false,
        string prefix = "")
    {
        var sql = $"{prefix}SELECT {top} {EntityEdgeColumns}{(withEmbedding ? EntityEdgeEmbedding : string.Empty)} {from}";
        var records = await Db.QueryAsync(tx, sql, parameters, cancellationToken);
        return records.Select(RecordParsers.EntityEdgeFromRecord).ToList();
    }

    internal Task<List<EntityEdge>> EntityEdgesByUuidsAsync(List<string> uuids, CancellationToken cancellationToken) =>
        EntityEdgesAsync(
            null,
            $"FROM graphiti.entity_edge AS e WHERE e.uuid IN {Items("uuids")}",
            [SqlServerDb.Json("uuids", uuids)],
            cancellationToken);

    internal Task<List<EntityEdge>> EntityEdgesByGroupIdsAsync(
        List<string> groupIds, long? limit, string? uuidCursor, bool withEmbedding, CancellationToken cancellationToken)
    {
        var (where, top, parameters) = GroupPage("e", groupIds, limit, uuidCursor);
        return EntityEdgesAsync(
            null, $"FROM graphiti.entity_edge AS e WHERE {where} ORDER BY e.uuid DESC", parameters, cancellationToken, top, withEmbedding);
    }

    internal Task<List<EntityEdge>> EntityEdgesBetweenNodesAsync(string sourceNodeUuid, string targetNodeUuid, CancellationToken cancellationToken) =>
        EntityEdgesAsync(
            null,
            "FROM graphiti.entity_edge AS e WHERE e.source_node_uuid = @source_node_uuid AND e.target_node_uuid = @target_node_uuid",
            [SqlServerDb.Text("source_node_uuid", sourceNodeUuid), SqlServerDb.Text("target_node_uuid", targetNodeUuid)],
            cancellationToken);

    // The Cypher pattern has no direction: each edge at the node, one time.
    internal Task<List<EntityEdge>> EntityEdgesByNodeUuidAsync(string nodeUuid, CancellationToken cancellationToken) =>
        EntityEdgesAsync(
            null,
            "FROM graphiti.entity_edge AS e WHERE e.source_node_uuid = @node_uuid OR e.target_node_uuid = @node_uuid",
            [SqlServerDb.Text("node_uuid", nodeUuid)],
            cancellationToken);

    internal Task<OrderedDictionary<string, List<double>?>> EntityEdgeEmbeddingsAsync(List<string> uuids, CancellationToken cancellationToken) =>
        EmbeddingsAsync("entity_edge", "fact_embedding", uuids, cancellationToken);

    // ------------------------------------------------------------------ edges with no text

    /// <summary>
    /// An edge table with no text: its two end tables, and whether each end node must be in the group of the edge.
    /// </summary>
    internal sealed record SimpleEdgeKind(string Table, string SourceTable, string[] TargetTables, bool SameGroup);

    internal static readonly SimpleEdgeKind EpisodicEdges = new("episodic_edge", "episodic_node", ["entity_node"], false);

    internal static readonly SimpleEdgeKind CommunityEdges = new("community_edge", "community_node", ["entity_node", "community_node"], false);

    internal static readonly SimpleEdgeKind HasEpisodeEdges = new("has_episode_edge", "saga_node", ["episodic_node"], true);

    internal static readonly SimpleEdgeKind NextEpisodeEdges = new("next_episode_edge", "episodic_node", ["episodic_node"], true);

    private const string SimpleEdgeColumns =
        "e.uuid AS uuid, e.group_id AS group_id, e.source_node_uuid AS source_node_uuid, "
        + "e.target_node_uuid AS target_node_uuid, e.created_at AS created_at";

    internal static OrderedDictionary<string, object?> SimpleEdgeData(Edge edge) => new()
    {
        ["uuid"] = edge.Uuid,
        ["group_id"] = edge.GroupId,
        ["source_node_uuid"] = edge.SourceNodeUuid,
        ["target_node_uuid"] = edge.TargetNodeUuid,
        ["created_at"] = edge.CreatedAt,
    };

    /// <summary>Saves edges with no text. An edge with an end node that is not stored is left out with no error.</summary>
    internal async Task SaveSimpleEdgesAsync(
        Transaction? tx,
        SimpleEdgeKind kind,
        IEnumerable<OrderedDictionary<string, object?>> edges,
        CancellationToken cancellationToken)
    {
        var rows = WithPlace(edges.Select(edge => new OrderedDictionary<string, object?>
        {
            ["uuid"] = Uuid(edge["uuid"]),
            ["group_id"] = Group(edge["group_id"]),
            ["source_node_uuid"] = Uuid(edge["source_node_uuid"], "source_node_uuid"),
            ["target_node_uuid"] = Uuid(edge["target_node_uuid"], "target_node_uuid"),
            ["created_at"] = Date(edge["created_at"]),
        }));
        if (rows.Count == 0)
        {
            return;
        }

        var group = kind.SameGroup ? " AND x.group_id = j.group_id" : string.Empty;
        var source = $"EXISTS (SELECT 1 FROM graphiti.{kind.SourceTable} AS x WHERE x.uuid = j.source_node_uuid COLLATE {C}{group})";
        var target = string.Join(" OR ", kind.TargetTables.Select(table =>
            $"EXISTS (SELECT 1 FROM graphiti.{table} AS x WHERE x.uuid = j.target_node_uuid COLLATE {C}{group})"));
        var sql = $"""
            MERGE graphiti.{kind.Table} WITH (HOLDLOCK) AS t
            USING (
                SELECT r.* FROM (
                SELECT j.uuid COLLATE {C} AS uuid, j.group_id, j.source_node_uuid COLLATE {C} AS source_node_uuid,
                    j.target_node_uuid COLLATE {C} AS target_node_uuid, j.created_at,
                    ROW_NUMBER() OVER (PARTITION BY j.uuid COLLATE {C} ORDER BY j.ord DESC) AS place
                FROM OPENJSON(@items) WITH (
                    ord bigint '$.ord',
                    uuid nvarchar(255) '$.uuid', group_id nvarchar(128) '$.group_id',
                    source_node_uuid nvarchar(255) '$.source_node_uuid', target_node_uuid nvarchar(255) '$.target_node_uuid',
                    created_at datetimeoffset(7) '$.created_at') AS j
                WHERE {source} AND ({target})
            ) AS r WHERE r.place = 1
            ) AS s ON t.uuid = s.uuid
            WHEN MATCHED THEN UPDATE SET
                group_id = s.group_id, source_node_uuid = s.source_node_uuid, target_node_uuid = s.target_node_uuid,
                created_at = s.created_at
            WHEN NOT MATCHED THEN INSERT (uuid, group_id, source_node_uuid, target_node_uuid, created_at)
                VALUES (s.uuid, s.group_id, s.source_node_uuid, s.target_node_uuid, s.created_at);
            """;
        await Db.ExecuteAsync(tx, sql, [SqlServerDb.Json("items", rows)], cancellationToken);
    }

    internal Task<List<OrderedDictionary<string, object?>>> SimpleEdgesByUuidsAsync(
        SimpleEdgeKind kind, List<string> uuids, CancellationToken cancellationToken) =>
        Db.QueryAsync(
            null,
            $"SELECT {SimpleEdgeColumns} FROM graphiti.{kind.Table} AS e WHERE e.uuid IN {Items("uuids")}",
            [SqlServerDb.Json("uuids", uuids)],
            cancellationToken);

    internal Task<List<OrderedDictionary<string, object?>>> SimpleEdgesByGroupIdsAsync(
        SimpleEdgeKind kind, List<string> groupIds, long? limit, string? uuidCursor, CancellationToken cancellationToken)
    {
        var (where, top, parameters) = GroupPage("e", groupIds, limit, uuidCursor);
        return Db.QueryAsync(
            null,
            $"SELECT {top} {SimpleEdgeColumns} FROM graphiti.{kind.Table} AS e WHERE {where} ORDER BY e.uuid DESC",
            parameters,
            cancellationToken);
    }

    // ------------------------------------------------------------------ edge deletes

    /// <summary>Deletes the edges with the given uuids from the given edge tables. With a group, only an edge of that group goes.</summary>
    internal Task DeleteEdgesByUuidsAsync(
        Transaction? tx, IReadOnlyList<string> tables, List<string> uuids, CancellationToken cancellationToken, string? groupId = null)
    {
        var parameters = new List<SqlParameter> { SqlServerDb.Json("uuids", uuids) };
        var group = string.Empty;
        if (groupId is not null)
        {
            group = " AND e.group_id = @group_id";
            parameters.Add(SqlServerDb.Text("group_id", groupId));
        }

        var body = string.Concat(tables.Select(table =>
            $"DELETE e FROM graphiti.{table} AS e WHERE e.uuid IN {Items("uuids")}{group};\n"));
        return Db.ExecuteAsync(tx, Atomic(tx, body), parameters, cancellationToken);
    }

    /// <summary>The tables of <c>MENTIONS|RELATES_TO|HAS_MEMBER</c>, which the delete of the edge base class names.</summary>
    internal static readonly string[] BaseEdgeTables = ["episodic_edge", "entity_edge", "community_edge"];
}

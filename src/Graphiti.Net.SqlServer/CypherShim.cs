namespace Graphiti.SqlServer;

using System.Text.RegularExpressions;
using Graphiti.Core.Driver;
using Graphiti.PyCompat;
using Dict = OrderedDictionary<string, object?>;

/// <summary>
/// The answers for the Cypher texts of the core that have no hook in the driver contract. The core has ten such
/// fixed texts on the paths that this driver supports. Each one is a fixed text, so the shim finds it by its start and
/// runs a SQL statement that returns records with the same keys. Each other text throws
/// <see cref="NotSupportedException"/>: this driver does not read Cypher.
/// </summary>
/// <remarks>
/// Three more texts hold the text of a search filter, so they are not fixed. The second part of this class
/// (<c>CypherShim.Relevant.cs</c>) answers them and reads the one form of that filter text.
/// </remarks>
internal static partial class CypherShim
{
    private const string C = SqlServerDb.Collation;

    private delegate Task<List<Dict>> Handler(SqlServerStore store, Transaction? tx, Dict parameters, CancellationToken cancellationToken);

    // The start of each known text, with each run of white space as one space.
    private static readonly (string Start, Handler Run)[] Known =
    [
        // utils/maintenance/community_operations.py, get_community_clusters
        ("MATCH (n:Entity) WHERE n.group_id IS NOT NULL RETURN collect(DISTINCT n.group_id) AS group_ids", EntityGroupIdsAsync),
        ("MATCH (n:Entity {group_id: $group_id, uuid: $uuid})-[e:RELATES_TO]-(m: Entity {group_id: $group_id}) WITH count(e) AS count, m.uuid AS uuid RETURN uuid, count", NeighborCountsAsync),

        // utils/maintenance/community_operations.py, determine_entity_community
        ("MATCH (c:Community)-[:HAS_MEMBER]->(n:Entity {uuid: $entity_uuid}) RETURN", CommunitiesOfEntityAsync),
        ("MATCH (c:Community)-[:HAS_MEMBER]->(m:Entity)-[:RELATES_TO]-(n:Entity {uuid: $entity_uuid}) RETURN", CommunitiesOfNeighborsAsync),

        // graphiti.py, _find_saga and remove_episode
        ("MATCH (s:Saga {name: $name, group_id: $group_id}) RETURN s.uuid AS uuid", FindSagaAsync),
        ("MATCH (e:Episodic {group_id: $group_id})-[:MENTIONS]->(n:Entity {uuid: $uuid, group_id: $group_id}) RETURN count(*) AS episode_count", EpisodeCountAsync),

        // utils/maintenance/edge_operations.py, the IS_DUPLICATE_OF edges that exist
        ("UNWIND $duplicate_node_uuids AS duplicate_tuple MATCH (n:Entity {uuid: duplicate_tuple[0]})-[r:RELATES_TO {name: 'IS_DUPLICATE_OF'}]->(m:Entity {uuid: duplicate_tuple[1]}) RETURN DISTINCT n.uuid AS source_uuid, m.uuid AS target_uuid", DuplicateEdgesAsync),

        // search/search_utils.py, node_distance_reranker and episode_mentions_reranker
        ("UNWIND $node_uuids AS node_uuid MATCH (center:Entity {uuid: $center_uuid})-[:RELATES_TO]-(n:Entity {uuid: node_uuid}) RETURN 1 AS score, node_uuid AS uuid", DistanceAsync),
        ("UNWIND $node_uuids AS node_uuid MATCH (episode:Episodic)-[r:MENTIONS]->(n:Entity {uuid: node_uuid}) RETURN count(*) AS score, n.uuid AS uuid", MentionCountsAsync),

        // graphiti.py, the episodes of a saga
        ("MATCH (s:Saga {uuid: $saga_uuid, group_id: $group_id}) -[:HAS_EPISODE]->(e:Episodic {group_id: $group_id}) WHERE e.uuid <> $current_episode_uuid RETURN e.uuid AS uuid ORDER BY e.valid_at DESC, e.created_at DESC LIMIT 1", PreviousEpisodeAsync),
    ];

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhiteSpace();

    internal static Task<List<Dict>> RunAsync(
        SqlServerStore store, Transaction? tx, string cypher, Dict parameters, CancellationToken cancellationToken)
    {
        var text = WhiteSpace().Replace(cypher, " ").Trim();
        foreach (var (start, run) in Known)
        {
            if (text.StartsWith(start, StringComparison.Ordinal))
            {
                return run(store, tx, parameters, cancellationToken);
            }
        }

        foreach (var (start, run) in KnownWithFilter)
        {
            if (text.StartsWith(start, StringComparison.Ordinal))
            {
                return run(store, tx, text, parameters, cancellationToken);
            }
        }

        throw new NotSupportedException(
            "The SQL Server driver does not run Cypher. The core sent a query that has no SQL form in this driver: "
            + (text.Length > 200 ? text[..200] + "..." : text));
    }

    private static string Text(Dict parameters, string name) => Py.AsString(parameters[name]);

    private static List<object?> List(Dict parameters, string name) => [.. Py.Iter(parameters[name])];

    private static async Task<List<Dict>> EntityGroupIdsAsync(SqlServerStore store, Transaction? tx, Dict parameters, CancellationToken cancellationToken)
    {
        var records = await store.Db.QueryAsync(tx, "SELECT DISTINCT n.group_id AS group_id FROM graphiti.entity_node AS n", [], cancellationToken);
        return [new Dict { ["group_ids"] = records.Select(record => record["group_id"]).ToList() }];
    }

    // The entity nodes of the group at the other end of each edge of a node, with the count of edges to each one.
    private static Task<List<Dict>> NeighborCountsAsync(SqlServerStore store, Transaction? tx, Dict parameters, CancellationToken cancellationToken) =>
        store.Db.QueryAsync(
            tx,
            """
            SELECT x.uuid AS uuid, COUNT_BIG(*) AS [count]
            FROM (
                SELECT e.target_node_uuid AS uuid FROM graphiti.entity_edge AS e WHERE e.source_node_uuid = @uuid
                UNION ALL
                SELECT e.source_node_uuid FROM graphiti.entity_edge AS e
                WHERE e.target_node_uuid = @uuid AND e.source_node_uuid <> @uuid
            ) AS x
            JOIN graphiti.entity_node AS m ON m.uuid = x.uuid AND m.group_id = @group_id
            WHERE EXISTS (SELECT 1 FROM graphiti.entity_node AS n WHERE n.uuid = @uuid AND n.group_id = @group_id)
            GROUP BY x.uuid
            """,
            [SqlServerDb.Text("uuid", Text(parameters, "uuid")), SqlServerDb.Text("group_id", Text(parameters, "group_id"))],
            cancellationToken);

    private const string CommunityColumns =
        "c.uuid AS uuid, c.name AS name, c.group_id AS group_id, c.created_at AS created_at, "
        + "CAST(c.name_embedding AS nvarchar(max)) AS [name_embedding$json], c.summary AS summary";

    private static Task<List<Dict>> CommunitiesOfEntityAsync(SqlServerStore store, Transaction? tx, Dict parameters, CancellationToken cancellationToken) =>
        store.Db.QueryAsync(
            tx,
            $"SELECT {CommunityColumns} FROM graphiti.community_edge AS h JOIN graphiti.community_node AS c ON c.uuid = h.source_node_uuid "
            + "JOIN graphiti.entity_node AS n ON n.uuid = h.target_node_uuid WHERE n.uuid = @entity_uuid",
            [SqlServerDb.Text("entity_uuid", Text(parameters, "entity_uuid"))],
            cancellationToken);

    // One row for each path: a community, a member of it, and one edge between the member and the entity.
    private static Task<List<Dict>> CommunitiesOfNeighborsAsync(SqlServerStore store, Transaction? tx, Dict parameters, CancellationToken cancellationToken) =>
        store.Db.QueryAsync(
            tx,
            $"SELECT {CommunityColumns} FROM graphiti.community_edge AS h JOIN graphiti.community_node AS c ON c.uuid = h.source_node_uuid "
            + "JOIN graphiti.entity_node AS m ON m.uuid = h.target_node_uuid "
            + "JOIN graphiti.entity_edge AS e ON (e.source_node_uuid = m.uuid AND e.target_node_uuid = @entity_uuid) "
            + "OR (e.target_node_uuid = m.uuid AND e.source_node_uuid = @entity_uuid AND e.source_node_uuid <> e.target_node_uuid)",
            [SqlServerDb.Text("entity_uuid", Text(parameters, "entity_uuid"))],
            cancellationToken);

    private static Task<List<Dict>> FindSagaAsync(SqlServerStore store, Transaction? tx, Dict parameters, CancellationToken cancellationToken) =>
        store.Db.QueryAsync(
            tx,
            "SELECT s.uuid AS uuid, s.name AS name, s.group_id AS group_id, s.created_at AS created_at, "
            + "s.first_episode_uuid AS first_episode_uuid, s.last_episode_uuid AS last_episode_uuid FROM graphiti.saga_node AS s "
            + "WHERE s.group_id = @group_id AND s.name_hash = HASHBYTES('SHA2_256', @name) AND s.name = @name",
            [SqlServerDb.Text("name", Text(parameters, "name")), SqlServerDb.Text("group_id", Text(parameters, "group_id"))],
            cancellationToken);

    private static Task<List<Dict>> EpisodeCountAsync(SqlServerStore store, Transaction? tx, Dict parameters, CancellationToken cancellationToken) =>
        store.Db.QueryAsync(
            tx,
            "SELECT COUNT_BIG(*) AS episode_count FROM graphiti.episodic_edge AS r "
            + "JOIN graphiti.episodic_node AS e ON e.uuid = r.source_node_uuid "
            + "JOIN graphiti.entity_node AS n ON n.uuid = r.target_node_uuid "
            + "WHERE n.uuid = @uuid AND n.group_id = @group_id AND e.group_id = @group_id",
            [SqlServerDb.Text("uuid", Text(parameters, "uuid")), SqlServerDb.Text("group_id", Text(parameters, "group_id"))],
            cancellationToken);

    private static Task<List<Dict>> DuplicateEdgesAsync(SqlServerStore store, Transaction? tx, Dict parameters, CancellationToken cancellationToken)
    {
        var pairs = List(parameters, "duplicate_node_uuids")
            .Select(pair => (object?)Py.Iter(pair).ToList())
            .ToList();
        return store.Db.QueryAsync(
            tx,
            "SELECT DISTINCT e.source_node_uuid AS source_uuid, e.target_node_uuid AS target_uuid FROM graphiti.entity_edge AS e "
            + "JOIN OPENJSON(@pairs) WITH (s nvarchar(255) '$[0]', t nvarchar(255) '$[1]') AS p "
            + $"ON e.source_node_uuid = p.s COLLATE {C} AND e.target_node_uuid = p.t COLLATE {C} "
            + "WHERE e.name = N'IS_DUPLICATE_OF'",
            [SqlServerDb.Json("pairs", pairs)],
            cancellationToken);
    }

    // One row for each edge between the center node and a node of the list, in one of the two directions.
    private static Task<List<Dict>> DistanceAsync(SqlServerStore store, Transaction? tx, Dict parameters, CancellationToken cancellationToken) =>
        store.Db.QueryAsync(
            tx,
            "SELECT CAST(1 AS bigint) AS score, u.v AS uuid "
            + $"FROM (SELECT [value] COLLATE {C} AS v FROM OPENJSON(@node_uuids)) AS u "
            + "JOIN graphiti.entity_edge AS e ON (e.source_node_uuid = @center_uuid AND e.target_node_uuid = u.v) "
            + "OR (e.target_node_uuid = @center_uuid AND e.source_node_uuid = u.v AND e.source_node_uuid <> e.target_node_uuid)",
            [SqlServerDb.Json("node_uuids", List(parameters, "node_uuids")), SqlServerDb.Text("center_uuid", Text(parameters, "center_uuid"))],
            cancellationToken);

    private static Task<List<Dict>> MentionCountsAsync(SqlServerStore store, Transaction? tx, Dict parameters, CancellationToken cancellationToken) =>
        store.Db.QueryAsync(
            tx,
            "SELECT COUNT_BIG(*) AS score, n.uuid AS uuid "
            + $"FROM (SELECT [value] COLLATE {C} AS v FROM OPENJSON(@node_uuids)) AS u "
            + "JOIN graphiti.entity_node AS n ON n.uuid = u.v "
            + "JOIN graphiti.episodic_edge AS r ON r.target_node_uuid = n.uuid GROUP BY n.uuid",
            [SqlServerDb.Json("node_uuids", List(parameters, "node_uuids"))],
            cancellationToken);

    private static Task<List<Dict>> PreviousEpisodeAsync(SqlServerStore store, Transaction? tx, Dict parameters, CancellationToken cancellationToken) =>
        store.Db.QueryAsync(
            tx,
            "SELECT TOP (1) e.uuid AS uuid FROM graphiti.saga_node AS s "
            + "JOIN graphiti.has_episode_edge AS h ON h.source_node_uuid = s.uuid "
            + "JOIN graphiti.episodic_node AS e ON e.uuid = h.target_node_uuid "
            + "WHERE s.uuid = @saga_uuid AND s.group_id = @group_id AND e.group_id = @group_id AND e.uuid <> @current_episode_uuid "
            + "ORDER BY e.valid_at DESC, e.created_at DESC",
            [
                SqlServerDb.Text("saga_uuid", Text(parameters, "saga_uuid")),
                SqlServerDb.Text("group_id", Text(parameters, "group_id")),
                SqlServerDb.Text("current_episode_uuid", Text(parameters, "current_episode_uuid")),
            ],
            cancellationToken);
}

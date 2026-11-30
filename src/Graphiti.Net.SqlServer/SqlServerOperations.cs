namespace Graphiti.SqlServer;

using Graphiti.Core;
using Graphiti.Core.Driver;
using Graphiti.Core.Driver.Operations;
using Graphiti.Core.Search;
using Graphiti.Core.Utils.Maintenance;
using Graphiti.PyCompat;

/// <summary>
/// The operations objects of the driver contract (<c>graphiti_core/driver/operations/</c>) on SQL Server. The
/// namespaces of Graphiti (<c>graphiti.nodes.entity.save</c> and the others) call them. Each method does the work of
/// the same method of the Neo4j driver, with the statements of <see cref="SqlServerStore"/>.
/// </summary>
internal sealed class SqlServerOperations(SqlServerStore store)
{
    private static readonly string[] BaseNodeTables = ["entity_node", "episodic_node", "community_node"];

    internal EntityNodeOperations EntityNodes { get; } = new EntityNodeOps(store);

    internal EpisodeNodeOperations EpisodeNodes { get; } = new EpisodeNodeOps(store);

    internal CommunityNodeOperations CommunityNodes { get; } = new CommunityNodeOps(store);

    internal SagaNodeOperations SagaNodes { get; } = new SagaNodeOps(store);

    internal EntityEdgeOperations EntityEdges { get; } = new EntityEdgeOps(store);

    internal EpisodicEdgeOperations EpisodicEdges { get; } = new EpisodicEdgeOps(store);

    internal CommunityEdgeOperations CommunityEdges { get; } = new CommunityEdgeOps(store);

    internal HasEpisodeEdgeOperations HasEpisodeEdges { get; } = new HasEpisodeEdgeOps(store);

    internal NextEpisodeEdgeOperations NextEpisodeEdges { get; } = new NextEpisodeEdgeOps(store);

    internal SearchOperations Search { get; } = new SearchOps(store);

    internal GraphMaintenanceOperations Graph { get; } = new GraphOps(store);

    private static T First<T>(List<T> items, Func<Exception> missing) => items.Count > 0 ? items[0] : throw missing();

    private sealed class EntityNodeOps(SqlServerStore store) : EntityNodeOperations
    {
        internal override Task SaveAsync(QueryExecutor executor, EntityNode node, Transaction? tx = null, CancellationToken cancellationToken = default) =>
            store.SaveEntityNodesAsync(tx, [SqlServerStore.EntityNodeData(node)], insert: true, cancellationToken);

        internal override Task SaveBulkAsync(QueryExecutor executor, List<EntityNode> nodes, Transaction? tx = null, long batchSize = 100, CancellationToken cancellationToken = default) =>
            store.SaveEntityNodesAsync(tx, nodes.Select(SqlServerStore.EntityNodeData), insert: true, cancellationToken);

        internal override Task DeleteAsync(QueryExecutor executor, EntityNode node, Transaction? tx = null, CancellationToken cancellationToken = default) =>
            store.DeleteNodesByUuidsAsync(tx, BaseNodeTables, [node.Uuid], cancellationToken);

        internal override Task DeleteByGroupIdAsync(QueryExecutor executor, string groupId, Transaction? tx = null, long batchSize = 100, CancellationToken cancellationToken = default) =>
            store.DeleteNodesByGroupIdsAsync(tx, ["entity_node"], [groupId], cancellationToken);

        internal override Task DeleteByUuidsAsync(QueryExecutor executor, List<string> uuids, Transaction? tx = null, long batchSize = 100, CancellationToken cancellationToken = default) =>
            store.DeleteNodesByUuidsAsync(tx, ["entity_node"], uuids, cancellationToken);

        internal override async Task<EntityNode> GetByUuidAsync(QueryExecutor executor, string uuid, CancellationToken cancellationToken = default) =>
            First(await store.EntityNodesByUuidsAsync([uuid], null, cancellationToken), () => new NodeNotFoundException(uuid));

        internal override Task<List<EntityNode>> GetByUuidsAsync(QueryExecutor executor, List<string> uuids, CancellationToken cancellationToken = default) =>
            store.EntityNodesByUuidsAsync(uuids, null, cancellationToken);

        internal override Task<List<EntityNode>> GetByGroupIdsAsync(QueryExecutor executor, List<string> groupIds, long? limit = null, string? uuidCursor = null, CancellationToken cancellationToken = default) =>
            store.EntityNodesByGroupIdsAsync(groupIds, limit, uuidCursor, withEmbedding: false, cancellationToken);

        internal override async Task LoadEmbeddingsAsync(QueryExecutor executor, EntityNode node, CancellationToken cancellationToken = default)
        {
            var embeddings = await store.EntityNodeEmbeddingsAsync([node.Uuid], cancellationToken);
            node.NameEmbedding = embeddings.TryGetValue(node.Uuid, out var embedding) ? embedding : throw new NodeNotFoundException(node.Uuid);
        }

        internal override async Task LoadEmbeddingsBulkAsync(QueryExecutor executor, List<EntityNode> nodes, long batchSize = 100, CancellationToken cancellationToken = default)
        {
            var embeddings = await store.EntityNodeEmbeddingsAsync(nodes.Select(node => node.Uuid).ToList(), cancellationToken);
            foreach (var node in nodes)
            {
                if (embeddings.TryGetValue(node.Uuid, out var embedding))
                {
                    node.NameEmbedding = embedding;
                }
            }
        }
    }

    private sealed class EpisodeNodeOps(SqlServerStore store) : EpisodeNodeOperations
    {
        internal override Task SaveAsync(QueryExecutor executor, EpisodicNode node, Transaction? tx = null, CancellationToken cancellationToken = default) =>
            store.SaveEpisodicNodesAsync(tx, [SqlServerStore.EpisodicNodeData(node)], cancellationToken);

        internal override Task SaveBulkAsync(QueryExecutor executor, List<EpisodicNode> nodes, Transaction? tx = null, long batchSize = 100, CancellationToken cancellationToken = default) =>
            store.SaveEpisodicNodesAsync(tx, nodes.Select(SqlServerStore.EpisodicNodeData), cancellationToken);

        internal override Task DeleteAsync(QueryExecutor executor, EpisodicNode node, Transaction? tx = null, CancellationToken cancellationToken = default) =>
            store.DeleteNodesByUuidsAsync(tx, BaseNodeTables, [node.Uuid], cancellationToken);

        internal override Task DeleteByGroupIdAsync(QueryExecutor executor, string groupId, Transaction? tx = null, long batchSize = 100, CancellationToken cancellationToken = default) =>
            store.DeleteNodesByGroupIdsAsync(tx, ["episodic_node"], [groupId], cancellationToken);

        internal override Task DeleteByUuidsAsync(QueryExecutor executor, List<string> uuids, Transaction? tx = null, long batchSize = 100, CancellationToken cancellationToken = default) =>
            store.DeleteNodesByUuidsAsync(tx, ["episodic_node"], uuids, cancellationToken);

        internal override async Task<EpisodicNode> GetByUuidAsync(QueryExecutor executor, string uuid, CancellationToken cancellationToken = default) =>
            First(await store.EpisodicNodesByUuidsAsync([uuid], cancellationToken), () => new NodeNotFoundException(uuid));

        internal override Task<List<EpisodicNode>> GetByUuidsAsync(QueryExecutor executor, List<string> uuids, CancellationToken cancellationToken = default) =>
            store.EpisodicNodesByUuidsAsync(uuids, cancellationToken);

        internal override Task<List<EpisodicNode>> GetByGroupIdsAsync(QueryExecutor executor, List<string> groupIds, long? limit = null, string? uuidCursor = null, CancellationToken cancellationToken = default) =>
            store.EpisodicNodesByGroupIdsAsync(groupIds, limit, uuidCursor, cancellationToken);

        internal override Task<List<EpisodicNode>> GetByEntityNodeUuidAsync(QueryExecutor executor, string entityNodeUuid, CancellationToken cancellationToken = default) =>
            store.EpisodicNodesByEntityNodeUuidAsync(entityNodeUuid, cancellationToken);

        internal override Task<List<EpisodicNode>> RetrieveEpisodesAsync(
            QueryExecutor executor,
            PyDateTime referenceTime,
            long lastN = 3,
            List<string>? groupIds = null,
            string? source = null,
            string? saga = null,
            CancellationToken cancellationToken = default) =>
            store.RetrieveEpisodesAsync(referenceTime, lastN, groupIds, source, saga, cancellationToken, operationsForm: true);
    }

    private sealed class CommunityNodeOps(SqlServerStore store) : CommunityNodeOperations
    {
        internal override Task SaveAsync(QueryExecutor executor, CommunityNode node, Transaction? tx = null, CancellationToken cancellationToken = default) =>
            store.SaveCommunityNodesAsync(tx, [SqlServerStore.CommunityNodeData(node)], cancellationToken);

        internal override Task SaveBulkAsync(QueryExecutor executor, List<CommunityNode> nodes, Transaction? tx = null, long batchSize = 100, CancellationToken cancellationToken = default) =>
            store.SaveCommunityNodesAsync(tx, nodes.Select(SqlServerStore.CommunityNodeData), cancellationToken);

        internal override Task DeleteAsync(QueryExecutor executor, CommunityNode node, Transaction? tx = null, CancellationToken cancellationToken = default) =>
            store.DeleteNodesByUuidsAsync(tx, BaseNodeTables, [node.Uuid], cancellationToken);

        internal override Task DeleteByGroupIdAsync(QueryExecutor executor, string groupId, Transaction? tx = null, long batchSize = 100, CancellationToken cancellationToken = default) =>
            store.DeleteNodesByGroupIdsAsync(tx, ["community_node"], [groupId], cancellationToken);

        internal override Task DeleteByUuidsAsync(QueryExecutor executor, List<string> uuids, Transaction? tx = null, long batchSize = 100, CancellationToken cancellationToken = default) =>
            store.DeleteNodesByUuidsAsync(tx, ["community_node"], uuids, cancellationToken);

        internal override async Task<CommunityNode> GetByUuidAsync(QueryExecutor executor, string uuid, CancellationToken cancellationToken = default) =>
            First(await store.CommunityNodesByUuidsAsync([uuid], cancellationToken), () => new NodeNotFoundException(uuid));

        internal override Task<List<CommunityNode>> GetByUuidsAsync(QueryExecutor executor, List<string> uuids, CancellationToken cancellationToken = default) =>
            store.CommunityNodesByUuidsAsync(uuids, cancellationToken);

        internal override Task<List<CommunityNode>> GetByGroupIdsAsync(QueryExecutor executor, List<string> groupIds, long? limit = null, string? uuidCursor = null, CancellationToken cancellationToken = default) =>
            store.CommunityNodesByGroupIdsAsync(groupIds, limit, uuidCursor, cancellationToken);

        internal override async Task LoadNameEmbeddingAsync(QueryExecutor executor, CommunityNode node, CancellationToken cancellationToken = default)
        {
            var embeddings = await store.CommunityNodeEmbeddingsAsync([node.Uuid], cancellationToken);
            node.NameEmbedding = embeddings.TryGetValue(node.Uuid, out var embedding) ? embedding : throw new NodeNotFoundException(node.Uuid);
        }
    }

    private sealed class SagaNodeOps(SqlServerStore store) : SagaNodeOperations
    {
        internal override Task SaveAsync(QueryExecutor executor, SagaNode node, Transaction? tx = null, CancellationToken cancellationToken = default) =>
            store.SaveSagaNodesAsync(tx, [SqlServerStore.SagaNodeData(node)], cancellationToken);

        internal override Task SaveBulkAsync(QueryExecutor executor, List<SagaNode> nodes, Transaction? tx = null, long batchSize = 100, CancellationToken cancellationToken = default) =>
            store.SaveSagaNodesAsync(tx, nodes.Select(SqlServerStore.SagaNodeData), cancellationToken);

        internal override Task DeleteAsync(QueryExecutor executor, SagaNode node, Transaction? tx = null, CancellationToken cancellationToken = default) =>
            store.DeleteNodesByUuidsAsync(tx, ["saga_node"], [node.Uuid], cancellationToken);

        internal override Task DeleteByGroupIdAsync(QueryExecutor executor, string groupId, Transaction? tx = null, long batchSize = 100, CancellationToken cancellationToken = default) =>
            store.DeleteNodesByGroupIdsAsync(tx, ["saga_node"], [groupId], cancellationToken);

        internal override Task DeleteByUuidsAsync(QueryExecutor executor, List<string> uuids, Transaction? tx = null, long batchSize = 100, CancellationToken cancellationToken = default) =>
            store.DeleteNodesByUuidsAsync(tx, ["saga_node"], uuids, cancellationToken);

        internal override async Task<SagaNode> GetByUuidAsync(QueryExecutor executor, string uuid, CancellationToken cancellationToken = default) =>
            First(await store.SagaNodesByUuidsAsync([uuid], cancellationToken), () => new NodeNotFoundException(uuid));

        internal override Task<List<SagaNode>> GetByUuidsAsync(QueryExecutor executor, List<string> uuids, CancellationToken cancellationToken = default) =>
            store.SagaNodesByUuidsAsync(uuids, cancellationToken);

        internal override Task<List<SagaNode>> GetByGroupIdsAsync(QueryExecutor executor, List<string> groupIds, long? limit = null, string? uuidCursor = null, CancellationToken cancellationToken = default) =>
            store.SagaNodesByGroupIdsAsync(groupIds, limit, uuidCursor, cancellationToken);
    }

    private sealed class EntityEdgeOps(SqlServerStore store) : EntityEdgeOperations
    {
        internal override Task SaveAsync(QueryExecutor executor, EntityEdge edge, Transaction? tx = null, CancellationToken cancellationToken = default) =>
            store.SaveEntityEdgesAsync(tx, [SqlServerStore.EntityEdgeData(edge)], insert: true, cancellationToken);

        internal override Task SaveBulkAsync(QueryExecutor executor, List<EntityEdge> edges, Transaction? tx = null, long batchSize = 100, CancellationToken cancellationToken = default) =>
            store.SaveEntityEdgesAsync(tx, edges.Select(SqlServerStore.EntityEdgeData), insert: true, cancellationToken);

        internal override Task DeleteAsync(QueryExecutor executor, EntityEdge edge, Transaction? tx = null, CancellationToken cancellationToken = default) =>
            store.DeleteEdgesByUuidsAsync(tx, SqlServerStore.BaseEdgeTables, [edge.Uuid], cancellationToken);

        internal override Task DeleteByUuidsAsync(QueryExecutor executor, List<string> uuids, Transaction? tx = null, CancellationToken cancellationToken = default) =>
            store.DeleteEdgesByUuidsAsync(tx, SqlServerStore.BaseEdgeTables, uuids, cancellationToken);

        internal override async Task<EntityEdge> GetByUuidAsync(QueryExecutor executor, string uuid, CancellationToken cancellationToken = default) =>
            First(await store.EntityEdgesByUuidsAsync([uuid], cancellationToken), () => new EdgeNotFoundException(uuid));

        internal override Task<List<EntityEdge>> GetByUuidsAsync(QueryExecutor executor, List<string> uuids, CancellationToken cancellationToken = default) =>
            store.EntityEdgesByUuidsAsync(uuids, cancellationToken);

        internal override Task<List<EntityEdge>> GetByGroupIdsAsync(QueryExecutor executor, List<string> groupIds, long? limit = null, string? uuidCursor = null, CancellationToken cancellationToken = default) =>
            store.EntityEdgesByGroupIdsAsync(groupIds, limit, uuidCursor, withEmbedding: false, cancellationToken);

        internal override Task<List<EntityEdge>> GetBetweenNodesAsync(QueryExecutor executor, string sourceNodeUuid, string targetNodeUuid, CancellationToken cancellationToken = default) =>
            store.EntityEdgesBetweenNodesAsync(sourceNodeUuid, targetNodeUuid, cancellationToken);

        internal override Task<List<EntityEdge>> GetByNodeUuidAsync(QueryExecutor executor, string nodeUuid, CancellationToken cancellationToken = default) =>
            store.EntityEdgesByNodeUuidAsync(nodeUuid, cancellationToken);

        internal override async Task LoadEmbeddingsAsync(QueryExecutor executor, EntityEdge edge, CancellationToken cancellationToken = default)
        {
            var embeddings = await store.EntityEdgeEmbeddingsAsync([edge.Uuid], cancellationToken);
            edge.FactEmbedding = embeddings.TryGetValue(edge.Uuid, out var embedding) ? embedding : throw new EdgeNotFoundException(edge.Uuid);
        }

        internal override async Task LoadEmbeddingsBulkAsync(QueryExecutor executor, List<EntityEdge> edges, long batchSize = 100, CancellationToken cancellationToken = default)
        {
            var embeddings = await store.EntityEdgeEmbeddingsAsync(edges.Select(edge => edge.Uuid).ToList(), cancellationToken);
            foreach (var edge in edges)
            {
                if (embeddings.TryGetValue(edge.Uuid, out var embedding))
                {
                    edge.FactEmbedding = embedding;
                }
            }
        }
    }

    // The four edge kinds with no text share their statements. Each class gives its table and its record parser.
    private static async Task<T> EdgeAsync<T>(
        SqlServerStore store, SqlServerStore.SimpleEdgeKind kind, string uuid, Func<OrderedDictionary<string, object?>, T> parse, CancellationToken cancellationToken) =>
        parse(First(await store.SimpleEdgesByUuidsAsync(kind, [uuid], cancellationToken), () => new EdgeNotFoundException(uuid)));

    private static async Task<List<T>> EdgesAsync<T>(
        SqlServerStore store, SqlServerStore.SimpleEdgeKind kind, List<string> uuids, Func<OrderedDictionary<string, object?>, T> parse, CancellationToken cancellationToken) =>
        (await store.SimpleEdgesByUuidsAsync(kind, uuids, cancellationToken)).Select(parse).ToList();

    private static async Task<List<T>> GroupEdgesAsync<T>(
        SqlServerStore store,
        SqlServerStore.SimpleEdgeKind kind,
        List<string> groupIds,
        long? limit,
        string? uuidCursor,
        Func<OrderedDictionary<string, object?>, T> parse,
        CancellationToken cancellationToken) =>
        (await store.SimpleEdgesByGroupIdsAsync(kind, groupIds, limit, uuidCursor, cancellationToken)).Select(parse).ToList();

    private sealed class EpisodicEdgeOps(SqlServerStore store) : EpisodicEdgeOperations
    {
        private static readonly SqlServerStore.SimpleEdgeKind Kind = SqlServerStore.EpisodicEdges;

        internal override Task SaveAsync(QueryExecutor executor, EpisodicEdge edge, Transaction? tx = null, CancellationToken cancellationToken = default) =>
            store.SaveSimpleEdgesAsync(tx, Kind, [SqlServerStore.SimpleEdgeData(edge)], cancellationToken);

        internal override Task SaveBulkAsync(QueryExecutor executor, List<EpisodicEdge> edges, Transaction? tx = null, long batchSize = 100, CancellationToken cancellationToken = default) =>
            store.SaveSimpleEdgesAsync(tx, Kind, edges.Select(SqlServerStore.SimpleEdgeData), cancellationToken);

        internal override Task DeleteAsync(QueryExecutor executor, EpisodicEdge edge, Transaction? tx = null, CancellationToken cancellationToken = default) =>
            store.DeleteEdgesByUuidsAsync(tx, SqlServerStore.BaseEdgeTables, [edge.Uuid], cancellationToken);

        internal override Task DeleteByUuidsAsync(QueryExecutor executor, List<string> uuids, Transaction? tx = null, CancellationToken cancellationToken = default) =>
            store.DeleteEdgesByUuidsAsync(tx, SqlServerStore.BaseEdgeTables, uuids, cancellationToken);

        internal override Task<EpisodicEdge> GetByUuidAsync(QueryExecutor executor, string uuid, CancellationToken cancellationToken = default) =>
            EdgeAsync(store, Kind, uuid, Edges.GetEpisodicEdgeFromRecord, cancellationToken);

        internal override Task<List<EpisodicEdge>> GetByUuidsAsync(QueryExecutor executor, List<string> uuids, CancellationToken cancellationToken = default) =>
            EdgesAsync(store, Kind, uuids, Edges.GetEpisodicEdgeFromRecord, cancellationToken);

        internal override Task<List<EpisodicEdge>> GetByGroupIdsAsync(QueryExecutor executor, List<string> groupIds, long? limit = null, string? uuidCursor = null, CancellationToken cancellationToken = default) =>
            GroupEdgesAsync(store, Kind, groupIds, limit, uuidCursor, Edges.GetEpisodicEdgeFromRecord, cancellationToken);
    }

    private sealed class CommunityEdgeOps(SqlServerStore store) : CommunityEdgeOperations
    {
        private static readonly SqlServerStore.SimpleEdgeKind Kind = SqlServerStore.CommunityEdges;

        internal override Task SaveAsync(QueryExecutor executor, CommunityEdge edge, Transaction? tx = null, CancellationToken cancellationToken = default) =>
            store.SaveSimpleEdgesAsync(tx, Kind, [SqlServerStore.SimpleEdgeData(edge)], cancellationToken);

        internal override Task DeleteAsync(QueryExecutor executor, CommunityEdge edge, Transaction? tx = null, CancellationToken cancellationToken = default) =>
            store.DeleteEdgesByUuidsAsync(tx, SqlServerStore.BaseEdgeTables, [edge.Uuid], cancellationToken);

        internal override Task DeleteByUuidsAsync(QueryExecutor executor, List<string> uuids, Transaction? tx = null, CancellationToken cancellationToken = default) =>
            store.DeleteEdgesByUuidsAsync(tx, SqlServerStore.BaseEdgeTables, uuids, cancellationToken);

        internal override Task<CommunityEdge> GetByUuidAsync(QueryExecutor executor, string uuid, CancellationToken cancellationToken = default) =>
            EdgeAsync(store, Kind, uuid, Edges.GetCommunityEdgeFromRecord, cancellationToken);

        internal override Task<List<CommunityEdge>> GetByUuidsAsync(QueryExecutor executor, List<string> uuids, CancellationToken cancellationToken = default) =>
            EdgesAsync(store, Kind, uuids, Edges.GetCommunityEdgeFromRecord, cancellationToken);

        internal override Task<List<CommunityEdge>> GetByGroupIdsAsync(QueryExecutor executor, List<string> groupIds, long? limit = null, string? uuidCursor = null, CancellationToken cancellationToken = default) =>
            GroupEdgesAsync(store, Kind, groupIds, limit, uuidCursor, Edges.GetCommunityEdgeFromRecord, cancellationToken);
    }

    private sealed class HasEpisodeEdgeOps(SqlServerStore store) : HasEpisodeEdgeOperations
    {
        private static readonly SqlServerStore.SimpleEdgeKind Kind = SqlServerStore.HasEpisodeEdges;

        internal override Task SaveAsync(QueryExecutor executor, HasEpisodeEdge edge, Transaction? tx = null, CancellationToken cancellationToken = default) =>
            store.SaveSimpleEdgesAsync(tx, Kind, [SqlServerStore.SimpleEdgeData(edge)], cancellationToken);

        internal override Task SaveBulkAsync(QueryExecutor executor, List<HasEpisodeEdge> edges, Transaction? tx = null, long batchSize = 100, CancellationToken cancellationToken = default) =>
            store.SaveSimpleEdgesAsync(tx, Kind, edges.Select(SqlServerStore.SimpleEdgeData), cancellationToken);

        internal override Task DeleteAsync(QueryExecutor executor, HasEpisodeEdge edge, Transaction? tx = null, CancellationToken cancellationToken = default) =>
            store.DeleteEdgesByUuidsAsync(tx, [Kind.Table], [edge.Uuid], cancellationToken);

        internal override Task DeleteByUuidsAsync(QueryExecutor executor, List<string> uuids, Transaction? tx = null, CancellationToken cancellationToken = default) =>
            store.DeleteEdgesByUuidsAsync(tx, [Kind.Table], uuids, cancellationToken);

        internal override Task<HasEpisodeEdge> GetByUuidAsync(QueryExecutor executor, string uuid, CancellationToken cancellationToken = default) =>
            EdgeAsync(store, Kind, uuid, Edges.GetHasEpisodeEdgeFromRecord, cancellationToken);

        internal override Task<List<HasEpisodeEdge>> GetByUuidsAsync(QueryExecutor executor, List<string> uuids, CancellationToken cancellationToken = default) =>
            EdgesAsync(store, Kind, uuids, Edges.GetHasEpisodeEdgeFromRecord, cancellationToken);

        internal override Task<List<HasEpisodeEdge>> GetByGroupIdsAsync(QueryExecutor executor, List<string> groupIds, long? limit = null, string? uuidCursor = null, CancellationToken cancellationToken = default) =>
            GroupEdgesAsync(store, Kind, groupIds, limit, uuidCursor, Edges.GetHasEpisodeEdgeFromRecord, cancellationToken);
    }

    private sealed class NextEpisodeEdgeOps(SqlServerStore store) : NextEpisodeEdgeOperations
    {
        private static readonly SqlServerStore.SimpleEdgeKind Kind = SqlServerStore.NextEpisodeEdges;

        internal override Task SaveAsync(QueryExecutor executor, NextEpisodeEdge edge, Transaction? tx = null, CancellationToken cancellationToken = default) =>
            store.SaveSimpleEdgesAsync(tx, Kind, [SqlServerStore.SimpleEdgeData(edge)], cancellationToken);

        internal override Task SaveBulkAsync(QueryExecutor executor, List<NextEpisodeEdge> edges, Transaction? tx = null, long batchSize = 100, CancellationToken cancellationToken = default) =>
            store.SaveSimpleEdgesAsync(tx, Kind, edges.Select(SqlServerStore.SimpleEdgeData), cancellationToken);

        internal override Task DeleteAsync(QueryExecutor executor, NextEpisodeEdge edge, Transaction? tx = null, CancellationToken cancellationToken = default) =>
            store.DeleteEdgesByUuidsAsync(tx, [Kind.Table], [edge.Uuid], cancellationToken);

        internal override Task DeleteByUuidsAsync(QueryExecutor executor, List<string> uuids, Transaction? tx = null, CancellationToken cancellationToken = default) =>
            store.DeleteEdgesByUuidsAsync(tx, [Kind.Table], uuids, cancellationToken);

        internal override Task<NextEpisodeEdge> GetByUuidAsync(QueryExecutor executor, string uuid, CancellationToken cancellationToken = default) =>
            EdgeAsync(store, Kind, uuid, Edges.GetNextEpisodeEdgeFromRecord, cancellationToken);

        internal override Task<List<NextEpisodeEdge>> GetByUuidsAsync(QueryExecutor executor, List<string> uuids, CancellationToken cancellationToken = default) =>
            EdgesAsync(store, Kind, uuids, Edges.GetNextEpisodeEdgeFromRecord, cancellationToken);

        internal override Task<List<NextEpisodeEdge>> GetByGroupIdsAsync(QueryExecutor executor, List<string> groupIds, long? limit = null, string? uuidCursor = null, CancellationToken cancellationToken = default) =>
            GroupEdgesAsync(store, Kind, groupIds, limit, uuidCursor, Edges.GetNextEpisodeEdgeFromRecord, cancellationToken);
    }

    private sealed class GraphOps(SqlServerStore store) : GraphMaintenanceOperations
    {
        private static GraphDriver Driver(QueryExecutor executor) =>
            executor as GraphDriver ?? throw new InvalidOperationException("The executor is not a graph driver.");

        internal override Task ClearDataAsync(QueryExecutor executor, List<string>? groupIds = null, CancellationToken cancellationToken = default) =>
            groupIds is null
                ? store.DeleteAllAsync(null, cancellationToken)
                : store.DeleteNodesByGroupIdsAsync(null, SqlServerStore.AllNodeTables, groupIds, cancellationToken);

        internal override Task BuildIndicesAndConstraintsAsync(QueryExecutor executor, bool deleteExisting = false, CancellationToken cancellationToken = default) =>
            Driver(executor).BuildIndicesAndConstraintsAsync(deleteExisting, cancellationToken);

        internal override Task DeleteAllIndexesAsync(QueryExecutor executor, CancellationToken cancellationToken = default) =>
            Driver(executor).DeleteAllIndexesAsync(cancellationToken);

        // The core function holds the steps. Its Cypher texts go to CypherShim.
        internal override Task<List<List<EntityNode>>> GetCommunityClustersAsync(QueryExecutor executor, List<string>? groupIds = null, CancellationToken cancellationToken = default) =>
            CommunityOperations.GetCommunityClustersAsync(Driver(executor), groupIds, cancellationToken: cancellationToken);

        internal override Task RemoveCommunitiesAsync(QueryExecutor executor, List<string>? groupIds = null, CancellationToken cancellationToken = default) =>
            groupIds is { Count: > 0 }
                ? store.DeleteNodesByGroupIdsAsync(null, ["community_node"], groupIds, cancellationToken)
                : store.DeleteNodesAsync(null, ["community_node"], "1 = 1", [], cancellationToken);

        internal override Task DetermineEntityCommunityAsync(QueryExecutor executor, EntityNode entity, CancellationToken cancellationToken = default) =>
            CommunityOperations.DetermineEntityCommunityAsync(Driver(executor), entity, cancellationToken);

        internal override Task<List<EntityNode>> GetMentionedNodesAsync(QueryExecutor executor, List<EpisodicNode> episodes, CancellationToken cancellationToken = default) =>
            store.MentionedNodesAsync(episodes.Select(episode => episode.Uuid).ToList(), cancellationToken);

        internal override Task<List<CommunityNode>> GetCommunitiesByNodesAsync(QueryExecutor executor, List<EntityNode> nodes, CancellationToken cancellationToken = default) =>
            store.CommunitiesByNodesAsync(nodes.Select(node => node.Uuid).ToList(), cancellationToken);
    }

    private sealed class SearchOps(SqlServerStore store) : SearchOperations
    {
        // The limit of the Neo4j operations class (MAX_QUERY_LENGTH of search_ops.py).
        private const long MaxQueryLength = 128;

        internal override Task<List<EntityNode>> NodeFulltextSearchAsync(QueryExecutor executor, string query, SearchFilters searchFilter, List<string>? groupIds = null, long limit = 10, CancellationToken cancellationToken = default) =>
            BuildFulltextQuery(query, groupIds, MaxQueryLength).Length == 0
                ? Task.FromResult<List<EntityNode>>([])
                : store.NodeFulltextSearchAsync(query, searchFilter, groupIds, limit, cancellationToken);

        internal override Task<List<EntityNode>> NodeSimilaritySearchAsync(QueryExecutor executor, List<double> searchVector, SearchFilters searchFilter, List<string>? groupIds = null, long limit = 10, double minScore = 0.6, CancellationToken cancellationToken = default) =>
            store.NodeSimilaritySearchAsync(searchVector, searchFilter, groupIds, limit, minScore, cancellationToken);

        internal override Task<List<EntityNode>> NodeBfsSearchAsync(QueryExecutor executor, List<string> originUuids, SearchFilters searchFilter, long maxDepth, List<string>? groupIds = null, long limit = 10, CancellationToken cancellationToken = default) =>
            store.NodeBfsSearchAsync(originUuids, searchFilter, maxDepth, groupIds, limit, cancellationToken);

        internal override Task<List<EntityEdge>> EdgeFulltextSearchAsync(QueryExecutor executor, string query, SearchFilters searchFilter, List<string>? groupIds = null, long limit = 10, CancellationToken cancellationToken = default) =>
            BuildFulltextQuery(query, groupIds, MaxQueryLength).Length == 0
                ? Task.FromResult<List<EntityEdge>>([])
                : store.EdgeFulltextSearchAsync(query, searchFilter, groupIds, limit, cancellationToken);

        internal override Task<List<EntityEdge>> EdgeSimilaritySearchAsync(QueryExecutor executor, List<double> searchVector, string? sourceNodeUuid, string? targetNodeUuid, SearchFilters searchFilter, List<string>? groupIds = null, long limit = 10, double minScore = 0.6, CancellationToken cancellationToken = default) =>
            store.EdgeSimilaritySearchAsync(searchVector, sourceNodeUuid, targetNodeUuid, searchFilter, groupIds, limit, minScore, cancellationToken);

        internal override Task<List<EntityEdge>> EdgeBfsSearchAsync(QueryExecutor executor, List<string> originUuids, long maxDepth, SearchFilters searchFilter, List<string>? groupIds = null, long limit = 10, CancellationToken cancellationToken = default) =>
            store.EdgeBfsSearchAsync(originUuids, maxDepth, searchFilter, groupIds, limit, cancellationToken);

        internal override Task<List<EpisodicNode>> EpisodeFulltextSearchAsync(QueryExecutor executor, string query, SearchFilters searchFilter, List<string>? groupIds = null, long limit = 10, CancellationToken cancellationToken = default) =>
            BuildFulltextQuery(query, groupIds, MaxQueryLength).Length == 0
                ? Task.FromResult<List<EpisodicNode>>([])
                : store.EpisodeFulltextSearchAsync(query, groupIds, limit, cancellationToken);

        internal override Task<List<CommunityNode>> CommunityFulltextSearchAsync(QueryExecutor executor, string query, List<string>? groupIds = null, long limit = 10, CancellationToken cancellationToken = default) =>
            BuildFulltextQuery(query, groupIds, MaxQueryLength).Length == 0
                ? Task.FromResult<List<CommunityNode>>([])
                : store.CommunityFulltextSearchAsync(query, groupIds, limit, cancellationToken);

        internal override Task<List<CommunityNode>> CommunitySimilaritySearchAsync(QueryExecutor executor, List<double> searchVector, List<string>? groupIds = null, long limit = 10, double minScore = 0.6, CancellationToken cancellationToken = default) =>
            store.CommunitySimilaritySearchAsync(searchVector, groupIds, limit, minScore, cancellationToken);

        // The two rerankers have the steps of the Neo4j operations class. Their two Cypher texts go to CypherShim.
        internal override async Task<List<EntityNode>> NodeDistanceRerankerAsync(QueryExecutor executor, List<string> nodeUuids, string centerNodeUuid, double minScore = 0, CancellationToken cancellationToken = default)
        {
            var filteredUuids = nodeUuids.Where(u => u != centerNodeUuid).ToList();
            var scores = new Dictionary<string, double>(StringComparer.Ordinal) { [centerNodeUuid] = 0.0 };
            var (results, _, _) = await executor.ExecuteQueryAsync(
                "UNWIND $node_uuids AS node_uuid MATCH (center:Entity {uuid: $center_uuid})-[:RELATES_TO]-(n:Entity {uuid: node_uuid}) RETURN 1 AS score, node_uuid AS uuid",
                new OrderedDictionary<string, object?> { ["node_uuids"] = filteredUuids, ["center_uuid"] = centerNodeUuid },
                cancellationToken);
            foreach (var result in results)
            {
                scores[Py.AsString(result["uuid"])] = Py.AsDouble(result["score"]);
            }

            foreach (var uuid in filteredUuids)
            {
                scores.TryAdd(uuid, double.PositiveInfinity);
            }

            Py.SortInPlace(filteredUuids, uuid => scores[uuid]);
            if (nodeUuids.Contains(centerNodeUuid, StringComparer.Ordinal))
            {
                scores[centerNodeUuid] = 0.1;
                filteredUuids = [centerNodeUuid, .. filteredUuids];
            }

            return await InOrderAsync(filteredUuids.Where(u => Py.TrueDiv(1.0, scores[u]) >= minScore).ToList(), cancellationToken);
        }

        internal override async Task<List<EntityNode>> EpisodeMentionsRerankerAsync(QueryExecutor executor, List<string> nodeUuids, double minScore = 0, CancellationToken cancellationToken = default)
        {
            if (nodeUuids.Count == 0)
            {
                return [];
            }

            var scores = new Dictionary<string, double>(StringComparer.Ordinal);
            var (results, _, _) = await executor.ExecuteQueryAsync(
                "UNWIND $node_uuids AS node_uuid MATCH (episode:Episodic)-[r:MENTIONS]->(n:Entity {uuid: node_uuid}) RETURN count(*) AS score, n.uuid AS uuid",
                new OrderedDictionary<string, object?> { ["node_uuids"] = nodeUuids },
                cancellationToken);
            foreach (var result in results)
            {
                scores[Py.AsString(result["uuid"])] = Py.AsDouble(result["score"]);
            }

            foreach (var uuid in nodeUuids)
            {
                scores.TryAdd(uuid, double.PositiveInfinity);
            }

            var sortedUuids = nodeUuids.ToList();
            Py.SortInPlace(sortedUuids, uuid => scores[uuid]);
            return await InOrderAsync(sortedUuids.Where(u => scores[u] >= minScore).ToList(), cancellationToken);
        }

        private async Task<List<EntityNode>> InOrderAsync(List<string> uuids, CancellationToken cancellationToken)
        {
            if (uuids.Count == 0)
            {
                return [];
            }

            var nodes = new Dictionary<string, EntityNode>(StringComparer.Ordinal);
            foreach (var node in await store.EntityNodesByUuidsAsync(uuids, null, cancellationToken))
            {
                nodes[node.Uuid] = node;
            }

            return uuids.Where(nodes.ContainsKey).Select(uuid => nodes[uuid]).ToList();
        }

        // A filter of this driver is SQL text with parameters, which the store builds for each search. The two
        // builders give the Cypher form of the contract, for a caller that reads it.
        internal override object? BuildNodeSearchFilters(SearchFilters searchFilters)
        {
            var (filterQueries, filterParams) = SearchFiltersModule.NodeSearchFilterQueryConstructor(searchFilters, GraphProvider.Neo4j);
            return new OrderedDictionary<string, object?> { ["filter_queries"] = filterQueries, ["filter_params"] = filterParams };
        }

        internal override object? BuildEdgeSearchFilters(SearchFilters searchFilters)
        {
            var (filterQueries, filterParams) = SearchFiltersModule.EdgeSearchFilterQueryConstructor(searchFilters, GraphProvider.Neo4j);
            return new OrderedDictionary<string, object?> { ["filter_queries"] = filterQueries, ["filter_params"] = filterParams };
        }

        /// <summary>
        /// The text that the full-text function of SQL Server gets. The rules of the Neo4j operations class hold:
        /// a group id with a character outside the allowed set throws, and a query with too many words gives no text.
        /// The group filter is a clause of the statement, so the text holds no group.
        /// </summary>
        internal override string BuildFulltextQuery(string query, List<string>? groupIds = null, long maxQueryLength = 8000)
        {
            Helpers.ValidateGroupIds(groupIds);
            var words = PyText.Split(Helpers.LuceneSanitize(query), " ").Count;
            if (words + (groupIds is { Count: > 0 } ? groupIds.Count : 0) >= maxQueryLength)
            {
                return string.Empty;
            }

            return SqlServerStore.FullTextQuery(query) ?? string.Empty;
        }
    }
}

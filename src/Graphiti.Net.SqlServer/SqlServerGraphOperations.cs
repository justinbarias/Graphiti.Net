namespace Graphiti.SqlServer;

using Graphiti.Core;
using Graphiti.Core.Driver;
using Graphiti.PyCompat;
using Dict = OrderedDictionary<string, object?>;

/// <summary>
/// The graph operations hook of the driver contract (<c>GraphOperationsInterface</c> of
/// <c>graphiti_core/driver/graph_operations/graph_operations.py</c>) on SQL Server. The core calls a method of this
/// class before it runs the Cypher query of the same work. A method that this class does not override throws
/// <see cref="NotImplementedException"/> in the base class, and the core then runs its own steps, whose Cypher texts
/// <see cref="CypherShim"/> answers.
/// </summary>
internal sealed record SqlServerGraphOperations : GraphOperationsInterface
{
    private readonly SqlServerStore store;

    internal SqlServerGraphOperations(SqlServerStore store) => this.store = store;

    private static readonly string[] BaseNodeTables = ["entity_node", "episodic_node", "community_node"];

    // ----------------------------------------------------------------- entity nodes

    internal override Task NodeSaveAsync(EntityNode node, GraphDriver driver, CancellationToken cancellationToken = default) =>
        store.SaveEntityNodesAsync(null, [SqlServerStore.EntityNodeData(node)], insert: true, cancellationToken);

    internal override Task NodeDeleteAsync(Node node, GraphDriver driver, CancellationToken cancellationToken = default) =>
        store.DeleteNodesByUuidsAsync(null, BaseNodeTables, [node.Uuid], cancellationToken);

    internal override Task NodeSaveBulkAsync(
        Type? cls, GraphDriver driver, Transaction transaction, List<Dict> nodes, long batchSize = 100, CancellationToken cancellationToken = default) =>
        store.SaveEntityNodesAsync(transaction, nodes, insert: true, cancellationToken);

    internal override Task NodeUpdateBulkAsync(
        Type? cls, GraphDriver driver, Transaction transaction, List<Dict> nodes, long batchSize = 100, CancellationToken cancellationToken = default) =>
        store.SaveEntityNodesAsync(transaction, nodes, insert: false, cancellationToken);

    internal override Task NodeDeleteByGroupIdAsync(
        Type? cls, GraphDriver driver, string groupId, long batchSize = 100, CancellationToken cancellationToken = default) =>
        store.DeleteNodesByGroupIdsAsync(null, BaseNodeTables, [groupId], cancellationToken);

    internal override Task NodeDeleteByUuidsAsync(
        Type? cls, GraphDriver driver, List<string> uuids, string? groupId = null, long batchSize = 100, CancellationToken cancellationToken = default) =>
        store.DeleteNodesByUuidsAsync(null, BaseNodeTables, uuids, cancellationToken, groupId);

    internal override async Task<EntityNode> NodeGetByUuidAsync(Type? cls, GraphDriver driver, string uuid, CancellationToken cancellationToken = default)
    {
        var nodes = await store.EntityNodesByUuidsAsync([uuid], null, cancellationToken);
        return nodes.Count > 0 ? nodes[0] : throw new NodeNotFoundException(uuid);
    }

    internal override Task<List<EntityNode>> NodeGetByUuidsAsync(
        Type? cls, GraphDriver driver, List<string> uuids, string? groupId = null, CancellationToken cancellationToken = default) =>
        store.EntityNodesByUuidsAsync(uuids, groupId, cancellationToken);

    internal override Task<List<EntityNode>> NodeGetByGroupIdsAsync(
        Type? cls, GraphDriver driver, List<string> groupIds, long? limit = null, string? uuidCursor = null, CancellationToken cancellationToken = default) =>
        store.EntityNodesByGroupIdsAsync(groupIds, limit, uuidCursor, withEmbedding: false, cancellationToken);

    internal override Task<List<EntityNode>> NodeGetByNamesAsync(
        Type? cls, GraphDriver driver, List<string> names, List<string> groupIds, CancellationToken cancellationToken = default) =>
        store.EntityNodesByNamesAsync(names, groupIds, cancellationToken);

    internal override Task<List<EntityNode>> NodeGetByAttributeValuesAsync(
        Type? cls,
        GraphDriver driver,
        string groupId,
        Dict attributes,
        List<string>? nodeLabels = null,
        long limit = 100,
        CancellationToken cancellationToken = default) =>
        store.EntityNodesByAttributeValuesAsync(groupId, attributes, nodeLabels, limit, cancellationToken);

    internal override async Task NodeLoadEmbeddingsAsync(EntityNode node, GraphDriver driver, CancellationToken cancellationToken = default)
    {
        var embeddings = await store.EntityNodeEmbeddingsAsync([node.Uuid], cancellationToken);
        if (!embeddings.TryGetValue(node.Uuid, out var embedding))
        {
            throw new NodeNotFoundException(node.Uuid);
        }

        node.NameEmbedding = embedding;
    }

    internal override async Task<OrderedDictionary<string, List<double>>> NodeLoadEmbeddingsBulkAsync(
        GraphDriver driver, List<EntityNode> nodes, long batchSize = 100, CancellationToken cancellationToken = default) =>
        Present(await store.EntityNodeEmbeddingsAsync(nodes.Select(node => node.Uuid).ToList(), cancellationToken));

    // ----------------------------------------------------------------- episodic nodes

    internal override Task EpisodicNodeSaveAsync(EpisodicNode node, GraphDriver driver, CancellationToken cancellationToken = default) =>
        store.SaveEpisodicNodesAsync(null, [SqlServerStore.EpisodicNodeData(node)], cancellationToken);

    internal override Task EpisodicNodeDeleteAsync(EpisodicNode node, GraphDriver driver, CancellationToken cancellationToken = default) =>
        store.DeleteNodesByUuidsAsync(null, ["episodic_node"], [node.Uuid], cancellationToken);

    internal override Task EpisodicNodeSaveBulkAsync(
        Type? cls, GraphDriver driver, Transaction transaction, List<Dict> nodes, long batchSize = 100, CancellationToken cancellationToken = default) =>
        store.SaveEpisodicNodesAsync(transaction, nodes, cancellationToken);

    internal override Task EpisodicEdgeSaveBulkAsync(
        Type? cls, GraphDriver driver, Transaction transaction, List<Dict> episodicEdges, long batchSize = 100, CancellationToken cancellationToken = default) =>
        store.SaveSimpleEdgesAsync(transaction, SqlServerStore.EpisodicEdges, episodicEdges, cancellationToken);

    internal override Task EpisodicNodeDeleteByGroupIdAsync(
        Type? cls, GraphDriver driver, string groupId, long batchSize = 100, CancellationToken cancellationToken = default) =>
        store.DeleteNodesByGroupIdsAsync(null, ["episodic_node"], [groupId], cancellationToken);

    internal override Task EpisodicNodeDeleteByUuidsAsync(
        Type? cls, GraphDriver driver, List<string> uuids, string? groupId = null, long batchSize = 100, CancellationToken cancellationToken = default) =>
        store.DeleteNodesByUuidsAsync(null, ["episodic_node"], uuids, cancellationToken, groupId);

    internal override async Task<EpisodicNode> EpisodicNodeGetByUuidAsync(Type? cls, GraphDriver driver, string uuid, CancellationToken cancellationToken = default)
    {
        var nodes = await store.EpisodicNodesByUuidsAsync([uuid], cancellationToken);
        return nodes.Count > 0 ? nodes[0] : throw new NodeNotFoundException(uuid);
    }

    internal override Task<List<EpisodicNode>> EpisodicNodeGetByUuidsAsync(
        Type? cls, GraphDriver driver, List<string> uuids, CancellationToken cancellationToken = default) =>
        store.EpisodicNodesByUuidsAsync(uuids, cancellationToken);

    internal override Task<List<EpisodicNode>> EpisodicNodeGetByGroupIdsAsync(
        Type? cls, GraphDriver driver, List<string> groupIds, long? limit = null, string? uuidCursor = null, CancellationToken cancellationToken = default) =>
        store.EpisodicNodesByGroupIdsAsync(groupIds, limit, uuidCursor, cancellationToken);

    internal override Task<List<EpisodicNode>> RetrieveEpisodesAsync(
        GraphDriver driver,
        PyDateTime referenceTime,
        long lastN = 3,
        List<string>? groupIds = null,
        EpisodeType? source = null,
        string? saga = null,
        CancellationToken cancellationToken = default) =>
        store.RetrieveEpisodesAsync(
            referenceTime, lastN, groupIds, source is { } value ? PyEnum.Name(value) : null, saga, cancellationToken);

    internal override Task<List<EpisodicNode>> EpisodicNodeGetByEntityNodeUuidAsync(
        Type? cls, GraphDriver driver, string entityNodeUuid, CancellationToken cancellationToken = default) =>
        store.EpisodicNodesByEntityNodeUuidAsync(entityNodeUuid, cancellationToken);

    // ----------------------------------------------------------------- community nodes

    internal override Task CommunityNodeSaveAsync(CommunityNode node, GraphDriver driver, CancellationToken cancellationToken = default) =>
        store.SaveCommunityNodesAsync(null, [SqlServerStore.CommunityNodeData(node)], cancellationToken);

    internal override Task CommunityNodeDeleteAsync(CommunityNode node, GraphDriver driver, CancellationToken cancellationToken = default) =>
        store.DeleteNodesByUuidsAsync(null, ["community_node"], [node.Uuid], cancellationToken);

    internal override Task CommunityNodeSaveBulkAsync(
        Type? cls, GraphDriver driver, Transaction transaction, List<Dict> nodes, long batchSize = 100, CancellationToken cancellationToken = default) =>
        store.SaveCommunityNodesAsync(transaction, nodes, cancellationToken);

    internal override Task CommunityNodeDeleteByGroupIdAsync(
        Type? cls, GraphDriver driver, string groupId, long batchSize = 100, CancellationToken cancellationToken = default) =>
        store.DeleteNodesByGroupIdsAsync(null, ["community_node"], [groupId], cancellationToken);

    internal override Task CommunityNodeDeleteByUuidsAsync(
        Type? cls, GraphDriver driver, List<string> uuids, string? groupId = null, long batchSize = 100, CancellationToken cancellationToken = default) =>
        store.DeleteNodesByUuidsAsync(null, ["community_node"], uuids, cancellationToken, groupId);

    internal override async Task<CommunityNode> CommunityNodeGetByUuidAsync(Type? cls, GraphDriver driver, string uuid, CancellationToken cancellationToken = default)
    {
        var nodes = await store.CommunityNodesByUuidsAsync([uuid], cancellationToken);
        return nodes.Count > 0 ? nodes[0] : throw new NodeNotFoundException(uuid);
    }

    internal override Task<List<CommunityNode>> CommunityNodeGetByUuidsAsync(
        Type? cls, GraphDriver driver, List<string> uuids, CancellationToken cancellationToken = default) =>
        store.CommunityNodesByUuidsAsync(uuids, cancellationToken);

    internal override Task<List<CommunityNode>> CommunityNodeGetByGroupIdsAsync(
        Type? cls, GraphDriver driver, List<string> groupIds, long? limit = null, string? uuidCursor = null, CancellationToken cancellationToken = default) =>
        store.CommunityNodesByGroupIdsAsync(groupIds, limit, uuidCursor, cancellationToken);

    internal override async Task CommunityNodeLoadNameEmbeddingAsync(CommunityNode node, GraphDriver driver, CancellationToken cancellationToken = default)
    {
        var embeddings = await store.CommunityNodeEmbeddingsAsync([node.Uuid], cancellationToken);
        if (!embeddings.TryGetValue(node.Uuid, out var embedding))
        {
            throw new NodeNotFoundException(node.Uuid);
        }

        node.NameEmbedding = embedding;
    }

    // ----------------------------------------------------------------- saga nodes

    internal override Task SagaNodeSaveAsync(SagaNode node, GraphDriver driver, CancellationToken cancellationToken = default) =>
        store.SaveSagaNodesAsync(null, [SqlServerStore.SagaNodeData(node)], cancellationToken);

    internal override Task SagaNodeDeleteAsync(SagaNode node, GraphDriver driver, CancellationToken cancellationToken = default) =>
        store.DeleteNodesByUuidsAsync(null, ["saga_node"], [node.Uuid], cancellationToken);

    internal override Task SagaNodeSaveBulkAsync(
        Type? cls, GraphDriver driver, Transaction transaction, List<Dict> nodes, long batchSize = 100, CancellationToken cancellationToken = default) =>
        store.SaveSagaNodesAsync(transaction, nodes, cancellationToken);

    internal override Task SagaNodeDeleteByGroupIdAsync(
        Type? cls, GraphDriver driver, string groupId, long batchSize = 100, CancellationToken cancellationToken = default) =>
        store.DeleteNodesByGroupIdsAsync(null, ["saga_node"], [groupId], cancellationToken);

    internal override Task SagaNodeDeleteByUuidsAsync(
        Type? cls, GraphDriver driver, List<string> uuids, string? groupId = null, long batchSize = 100, CancellationToken cancellationToken = default) =>
        store.DeleteNodesByUuidsAsync(null, ["saga_node"], uuids, cancellationToken, groupId);

    internal override async Task<SagaNode> SagaNodeGetByUuidAsync(Type? cls, GraphDriver driver, string uuid, CancellationToken cancellationToken = default)
    {
        var nodes = await store.SagaNodesByUuidsAsync([uuid], cancellationToken);
        return nodes.Count > 0 ? nodes[0] : throw new NodeNotFoundException(uuid);
    }

    internal override Task<List<SagaNode>> SagaNodeGetByUuidsAsync(
        Type? cls, GraphDriver driver, List<string> uuids, CancellationToken cancellationToken = default) =>
        store.SagaNodesByUuidsAsync(uuids, cancellationToken);

    internal override Task<List<SagaNode>> SagaNodeGetByGroupIdsAsync(
        Type? cls, GraphDriver driver, List<string> groupIds, long? limit = null, string? uuidCursor = null, CancellationToken cancellationToken = default) =>
        store.SagaNodesByGroupIdsAsync(groupIds, limit, uuidCursor, cancellationToken);

    internal override Task<string?> SagaGetPreviousEpisodeUuidAsync(
        GraphDriver driver, string sagaUuid, string currentEpisodeUuid, CancellationToken cancellationToken = default) =>
        store.SagaPreviousEpisodeUuidAsync(sagaUuid, currentEpisodeUuid, cancellationToken);

    internal override async Task<List<(string Content, PyDateTime? ValidAt, PyDateTime CreatedAt)>> SagaGetEpisodeContentsAsync(
        GraphDriver driver, string sagaUuid, PyDateTime? since = null, long limit = 200, CancellationToken cancellationToken = default)
    {
        var records = await store.SagaEpisodeContentsAsync(sagaUuid, since, limit, cancellationToken);
        return records
            .Select(record => (
                SqlServerDb.Required<string>(record, "content"),
                (PyDateTime?)record["valid_at"],
                SqlServerDb.Required<PyDateTime>(record, "created_at")))
            .ToList();
    }

    // ----------------------------------------------------------------- entity edges

    internal override Task EdgeSaveAsync(EntityEdge edge, GraphDriver driver, CancellationToken cancellationToken = default) =>
        store.SaveEntityEdgesAsync(null, [SqlServerStore.EntityEdgeData(edge)], insert: true, cancellationToken);

    internal override Task EdgeDeleteAsync(Edge edge, GraphDriver driver, CancellationToken cancellationToken = default) =>
        store.DeleteEdgesByUuidsAsync(null, SqlServerStore.BaseEdgeTables, [edge.Uuid], cancellationToken);

    internal override Task EdgeSaveBulkAsync(
        Type? cls, GraphDriver driver, Transaction transaction, List<Dict> edges, long batchSize = 100, CancellationToken cancellationToken = default) =>
        store.SaveEntityEdgesAsync(transaction, edges, insert: true, cancellationToken);

    internal override Task EdgeUpdateBulkAsync(
        Type? cls, GraphDriver driver, Transaction transaction, List<Dict> edges, long batchSize = 100, CancellationToken cancellationToken = default) =>
        store.SaveEntityEdgesAsync(transaction, edges, insert: false, cancellationToken);

    internal override Task EdgeDeleteByUuidsAsync(
        Type? cls, GraphDriver driver, List<string> uuids, string? groupId = null, CancellationToken cancellationToken = default) =>
        store.DeleteEdgesByUuidsAsync(null, SqlServerStore.BaseEdgeTables, uuids, cancellationToken, groupId);

    internal override async Task<EntityEdge> EdgeGetByUuidAsync(Type? cls, GraphDriver driver, string uuid, CancellationToken cancellationToken = default)
    {
        var edges = await store.EntityEdgesByUuidsAsync([uuid], cancellationToken);
        return edges.Count > 0 ? edges[0] : throw new EdgeNotFoundException(uuid);
    }

    internal override Task<List<EntityEdge>> EdgeGetByUuidsAsync(
        Type? cls, GraphDriver driver, List<string> uuids, CancellationToken cancellationToken = default) =>
        store.EntityEdgesByUuidsAsync(uuids, cancellationToken);

    internal override async Task<List<EntityEdge>> EdgeGetByGroupIdsAsync(
        Type? cls, GraphDriver driver, List<string> groupIds, long? limit = null, string? uuidCursor = null, CancellationToken cancellationToken = default)
    {
        var edges = await store.EntityEdgesByGroupIdsAsync(groupIds, limit, uuidCursor, withEmbedding: false, cancellationToken);
        return edges.Count > 0 ? edges : throw new GroupsEdgesNotFoundException(groupIds);
    }

    internal override async Task EdgeLoadEmbeddingsAsync(EntityEdge edge, GraphDriver driver, CancellationToken cancellationToken = default)
    {
        var embeddings = await store.EntityEdgeEmbeddingsAsync([edge.Uuid], cancellationToken);
        if (!embeddings.TryGetValue(edge.Uuid, out var embedding))
        {
            throw new EdgeNotFoundException(edge.Uuid);
        }

        edge.FactEmbedding = embedding;
    }

    internal override async Task<OrderedDictionary<string, List<double>>> EdgeLoadEmbeddingsBulkAsync(
        GraphDriver driver, List<EntityEdge> edges, long batchSize = 100, CancellationToken cancellationToken = default) =>
        Present(await store.EntityEdgeEmbeddingsAsync(edges.Select(edge => edge.Uuid).ToList(), cancellationToken));

    internal override Task<List<EntityEdge>> EdgeGetBetweenNodesAsync(
        Type? cls, GraphDriver driver, string sourceNodeUuid, string targetNodeUuid, CancellationToken cancellationToken = default) =>
        store.EntityEdgesBetweenNodesAsync(sourceNodeUuid, targetNodeUuid, cancellationToken);

    internal override Task<List<EntityEdge>> EdgeGetByNodeUuidAsync(
        Type? cls, GraphDriver driver, string nodeUuid, CancellationToken cancellationToken = default) =>
        store.EntityEdgesByNodeUuidAsync(nodeUuid, cancellationToken);

    // ----------------------------------------------------------------- episodic edges

    internal override Task EpisodicEdgeSaveAsync(EpisodicEdge edge, GraphDriver driver, CancellationToken cancellationToken = default) =>
        store.SaveSimpleEdgesAsync(null, SqlServerStore.EpisodicEdges, [SqlServerStore.SimpleEdgeData(edge)], cancellationToken);

    internal override Task EpisodicEdgeDeleteAsync(EpisodicEdge edge, GraphDriver driver, CancellationToken cancellationToken = default) =>
        store.DeleteEdgesByUuidsAsync(null, SqlServerStore.BaseEdgeTables, [edge.Uuid], cancellationToken);

    internal override Task EpisodicEdgeDeleteByUuidsAsync(
        Type? cls, GraphDriver driver, List<string> uuids, string? groupId = null, CancellationToken cancellationToken = default) =>
        store.DeleteEdgesByUuidsAsync(null, SqlServerStore.BaseEdgeTables, uuids, cancellationToken, groupId);

    internal override async Task<EpisodicEdge> EpisodicEdgeGetByUuidAsync(Type? cls, GraphDriver driver, string uuid, CancellationToken cancellationToken = default)
    {
        var records = await store.SimpleEdgesByUuidsAsync(SqlServerStore.EpisodicEdges, [uuid], cancellationToken);
        return records.Count > 0 ? Edges.GetEpisodicEdgeFromRecord(records[0]) : throw new EdgeNotFoundException(uuid);
    }

    internal override async Task<List<EpisodicEdge>> EpisodicEdgeGetByUuidsAsync(
        Type? cls, GraphDriver driver, List<string> uuids, CancellationToken cancellationToken = default)
    {
        var records = await store.SimpleEdgesByUuidsAsync(SqlServerStore.EpisodicEdges, uuids, cancellationToken);
        return records.Count > 0
            ? records.Select(Edges.GetEpisodicEdgeFromRecord).ToList()
            : throw new EdgeNotFoundException(uuids[0]);
    }

    internal override async Task<List<EpisodicEdge>> EpisodicEdgeGetByGroupIdsAsync(
        Type? cls, GraphDriver driver, List<string> groupIds, long? limit = null, string? uuidCursor = null, CancellationToken cancellationToken = default)
    {
        var records = await store.SimpleEdgesByGroupIdsAsync(SqlServerStore.EpisodicEdges, groupIds, limit, uuidCursor, cancellationToken);
        return records.Count > 0
            ? records.Select(Edges.GetEpisodicEdgeFromRecord).ToList()
            : throw new GroupsEdgesNotFoundException(groupIds);
    }

    // ----------------------------------------------------------------- community edges

    internal override Task CommunityEdgeSaveAsync(CommunityEdge edge, GraphDriver driver, CancellationToken cancellationToken = default) =>
        store.SaveSimpleEdgesAsync(null, SqlServerStore.CommunityEdges, [SqlServerStore.SimpleEdgeData(edge)], cancellationToken);

    internal override Task CommunityEdgeDeleteAsync(CommunityEdge edge, GraphDriver driver, CancellationToken cancellationToken = default) =>
        store.DeleteEdgesByUuidsAsync(null, SqlServerStore.BaseEdgeTables, [edge.Uuid], cancellationToken);

    internal override Task CommunityEdgeDeleteByUuidsAsync(
        Type? cls, GraphDriver driver, List<string> uuids, string? groupId = null, CancellationToken cancellationToken = default) =>
        store.DeleteEdgesByUuidsAsync(null, SqlServerStore.BaseEdgeTables, uuids, cancellationToken, groupId);

    // PORT: upstream reads `edges[0]` of an empty list here, which is an IndexError.
    internal override async Task<CommunityEdge> CommunityEdgeGetByUuidAsync(Type? cls, GraphDriver driver, string uuid, CancellationToken cancellationToken = default)
    {
        var records = await store.SimpleEdgesByUuidsAsync(SqlServerStore.CommunityEdges, [uuid], cancellationToken);
        return records.Count > 0
            ? Edges.GetCommunityEdgeFromRecord(records[0])
            : throw new ArgumentOutOfRangeException(nameof(uuid), "list index out of range");
    }

    internal override async Task<List<CommunityEdge>> CommunityEdgeGetByUuidsAsync(
        Type? cls, GraphDriver driver, List<string> uuids, CancellationToken cancellationToken = default) =>
        (await store.SimpleEdgesByUuidsAsync(SqlServerStore.CommunityEdges, uuids, cancellationToken))
            .Select(Edges.GetCommunityEdgeFromRecord).ToList();

    internal override async Task<List<CommunityEdge>> CommunityEdgeGetByGroupIdsAsync(
        Type? cls, GraphDriver driver, List<string> groupIds, long? limit = null, string? uuidCursor = null, CancellationToken cancellationToken = default) =>
        (await store.SimpleEdgesByGroupIdsAsync(SqlServerStore.CommunityEdges, groupIds, limit, uuidCursor, cancellationToken))
            .Select(Edges.GetCommunityEdgeFromRecord).ToList();

    // ----------------------------------------------------------------- has-episode edges

    internal override Task HasEpisodeEdgeSaveAsync(HasEpisodeEdge edge, GraphDriver driver, CancellationToken cancellationToken = default) =>
        store.SaveSimpleEdgesAsync(null, SqlServerStore.HasEpisodeEdges, [SqlServerStore.SimpleEdgeData(edge)], cancellationToken);

    internal override Task HasEpisodeEdgeDeleteAsync(HasEpisodeEdge edge, GraphDriver driver, CancellationToken cancellationToken = default) =>
        store.DeleteEdgesByUuidsAsync(null, ["has_episode_edge"], [edge.Uuid], cancellationToken);

    internal override Task HasEpisodeEdgeSaveBulkAsync(
        Type? cls, GraphDriver driver, Transaction transaction, List<Dict> edges, long batchSize = 100, CancellationToken cancellationToken = default) =>
        store.SaveSimpleEdgesAsync(transaction, SqlServerStore.HasEpisodeEdges, edges, cancellationToken);

    internal override Task HasEpisodeEdgeDeleteByUuidsAsync(
        Type? cls, GraphDriver driver, List<string> uuids, string? groupId = null, CancellationToken cancellationToken = default) =>
        store.DeleteEdgesByUuidsAsync(null, ["has_episode_edge"], uuids, cancellationToken, groupId);

    internal override async Task<HasEpisodeEdge> HasEpisodeEdgeGetByUuidAsync(Type? cls, GraphDriver driver, string uuid, CancellationToken cancellationToken = default)
    {
        var records = await store.SimpleEdgesByUuidsAsync(SqlServerStore.HasEpisodeEdges, [uuid], cancellationToken);
        return records.Count > 0 ? Edges.GetHasEpisodeEdgeFromRecord(records[0]) : throw new EdgeNotFoundException(uuid);
    }

    internal override async Task<List<HasEpisodeEdge>> HasEpisodeEdgeGetByUuidsAsync(
        Type? cls, GraphDriver driver, List<string> uuids, CancellationToken cancellationToken = default) =>
        (await store.SimpleEdgesByUuidsAsync(SqlServerStore.HasEpisodeEdges, uuids, cancellationToken))
            .Select(Edges.GetHasEpisodeEdgeFromRecord).ToList();

    internal override async Task<List<HasEpisodeEdge>> HasEpisodeEdgeGetByGroupIdsAsync(
        Type? cls, GraphDriver driver, List<string> groupIds, long? limit = null, string? uuidCursor = null, CancellationToken cancellationToken = default) =>
        (await store.SimpleEdgesByGroupIdsAsync(SqlServerStore.HasEpisodeEdges, groupIds, limit, uuidCursor, cancellationToken))
            .Select(Edges.GetHasEpisodeEdgeFromRecord).ToList();

    // ----------------------------------------------------------------- next-episode edges

    internal override Task NextEpisodeEdgeSaveAsync(NextEpisodeEdge edge, GraphDriver driver, CancellationToken cancellationToken = default) =>
        store.SaveSimpleEdgesAsync(null, SqlServerStore.NextEpisodeEdges, [SqlServerStore.SimpleEdgeData(edge)], cancellationToken);

    internal override Task NextEpisodeEdgeDeleteAsync(NextEpisodeEdge edge, GraphDriver driver, CancellationToken cancellationToken = default) =>
        store.DeleteEdgesByUuidsAsync(null, ["next_episode_edge"], [edge.Uuid], cancellationToken);

    internal override Task NextEpisodeEdgeSaveBulkAsync(
        Type? cls, GraphDriver driver, Transaction transaction, List<Dict> edges, long batchSize = 100, CancellationToken cancellationToken = default) =>
        store.SaveSimpleEdgesAsync(transaction, SqlServerStore.NextEpisodeEdges, edges, cancellationToken);

    internal override Task NextEpisodeEdgeDeleteByUuidsAsync(
        Type? cls, GraphDriver driver, List<string> uuids, string? groupId = null, CancellationToken cancellationToken = default) =>
        store.DeleteEdgesByUuidsAsync(null, ["next_episode_edge"], uuids, cancellationToken, groupId);

    internal override async Task<NextEpisodeEdge> NextEpisodeEdgeGetByUuidAsync(Type? cls, GraphDriver driver, string uuid, CancellationToken cancellationToken = default)
    {
        var records = await store.SimpleEdgesByUuidsAsync(SqlServerStore.NextEpisodeEdges, [uuid], cancellationToken);
        return records.Count > 0 ? Edges.GetNextEpisodeEdgeFromRecord(records[0]) : throw new EdgeNotFoundException(uuid);
    }

    internal override async Task<List<NextEpisodeEdge>> NextEpisodeEdgeGetByUuidsAsync(
        Type? cls, GraphDriver driver, List<string> uuids, CancellationToken cancellationToken = default) =>
        (await store.SimpleEdgesByUuidsAsync(SqlServerStore.NextEpisodeEdges, uuids, cancellationToken))
            .Select(Edges.GetNextEpisodeEdgeFromRecord).ToList();

    internal override async Task<List<NextEpisodeEdge>> NextEpisodeEdgeGetByGroupIdsAsync(
        Type? cls, GraphDriver driver, List<string> groupIds, long? limit = null, string? uuidCursor = null, CancellationToken cancellationToken = default) =>
        (await store.SimpleEdgesByGroupIdsAsync(SqlServerStore.NextEpisodeEdges, groupIds, limit, uuidCursor, cancellationToken))
            .Select(Edges.GetNextEpisodeEdgeFromRecord).ToList();

    // ----------------------------------------------------------------- graph

    internal override Task<List<EntityNode>> GetMentionedNodesAsync(GraphDriver driver, List<EpisodicNode> episodes, CancellationToken cancellationToken = default) =>
        store.MentionedNodesAsync(episodes.Select(episode => episode.Uuid).ToList(), cancellationToken);

    internal override Task<List<CommunityNode>> GetCommunitiesByNodesAsync(GraphDriver driver, List<EntityNode> nodes, CancellationToken cancellationToken = default) =>
        store.CommunitiesByNodesAsync(nodes.Select(node => node.Uuid).ToList(), cancellationToken);

    internal override Task ClearDataAsync(GraphDriver driver, List<string>? groupIds = null, CancellationToken cancellationToken = default) =>
        groupIds is null
            ? store.DeleteAllAsync(null, cancellationToken)
            : store.DeleteNodesByGroupIdsAsync(null, SqlServerStore.AllNodeTables, groupIds, cancellationToken);

    internal override Task RemoveCommunitiesAsync(GraphDriver driver, List<string>? groupIds = null, CancellationToken cancellationToken = default) =>
        groupIds is { Count: > 0 }
            ? store.DeleteNodesByGroupIdsAsync(null, ["community_node"], groupIds, cancellationToken)
            : store.DeleteNodesAsync(null, ["community_node"], "1 = 1", [], cancellationToken);

    // A stored embedding only: the Cypher path leaves a node with no embedding out of the dictionary.
    private static OrderedDictionary<string, List<double>> Present(OrderedDictionary<string, List<double>?> embeddings)
    {
        var result = new OrderedDictionary<string, List<double>>(StringComparer.Ordinal);
        foreach (var (uuid, embedding) in embeddings)
        {
            if (embedding is not null)
            {
                result[uuid] = embedding;
            }
        }

        return result;
    }
}

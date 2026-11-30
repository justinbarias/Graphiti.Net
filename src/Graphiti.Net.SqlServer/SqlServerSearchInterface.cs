namespace Graphiti.SqlServer;

using Graphiti.Core;
using Graphiti.Core.Driver;
using Graphiti.Core.Search;

/// <summary>
/// The search hook of the driver contract (<c>SearchInterface</c> of
/// <c>graphiti_core/driver/search_interface/search_interface.py</c>) on SQL Server. The two rerankers are not
/// overridden: the core runs its own steps for them, and <see cref="CypherShim"/> answers their two Cypher texts.
/// </summary>
internal sealed record SqlServerSearchInterface : SearchInterface
{
    private readonly SqlServerStore store;

    internal SqlServerSearchInterface(SqlServerStore store) => this.store = store;

    // The core gives up on a query with 128 words or more, and on a group id with a wrong character.
    private static bool NoQuery(GraphDriver driver, string query, List<string>? groupIds) =>
        SearchUtils.FulltextQuery(query, groupIds, driver).Length == 0;

    internal override Task<List<EntityEdge>> EdgeFulltextSearchAsync(
        GraphDriver driver, string query, SearchFilters searchFilter, List<string>? groupIds = null, long limit = 100, CancellationToken cancellationToken = default) =>
        NoQuery(driver, query, groupIds)
            ? Task.FromResult<List<EntityEdge>>([])
            : store.EdgeFulltextSearchAsync(query, searchFilter, groupIds, limit, cancellationToken);

    internal override Task<List<EntityEdge>> EdgeSimilaritySearchAsync(
        GraphDriver driver,
        List<double> searchVector,
        string? sourceNodeUuid,
        string? targetNodeUuid,
        SearchFilters searchFilter,
        List<string>? groupIds = null,
        long limit = 100,
        double minScore = 0.7,
        CancellationToken cancellationToken = default) =>
        store.EdgeSimilaritySearchAsync(searchVector, sourceNodeUuid, targetNodeUuid, searchFilter, groupIds, limit, minScore, cancellationToken);

    internal override Task<List<EntityNode>> NodeFulltextSearchAsync(
        GraphDriver driver, string query, SearchFilters searchFilter, List<string>? groupIds = null, long limit = 100, CancellationToken cancellationToken = default) =>
        NoQuery(driver, query, groupIds)
            ? Task.FromResult<List<EntityNode>>([])
            : store.NodeFulltextSearchAsync(query, searchFilter, groupIds, limit, cancellationToken);

    internal override Task<List<EntityNode>> NodeSimilaritySearchAsync(
        GraphDriver driver, List<double> searchVector, SearchFilters searchFilter, List<string>? groupIds = null, long limit = 100, double minScore = 0.7, CancellationToken cancellationToken = default) =>
        store.NodeSimilaritySearchAsync(searchVector, searchFilter, groupIds, limit, minScore, cancellationToken);

    internal override Task<List<EpisodicNode>> EpisodeFulltextSearchAsync(
        GraphDriver driver, string query, SearchFilters searchFilter, List<string>? groupIds = null, long limit = 100, CancellationToken cancellationToken = default) =>
        NoQuery(driver, query, groupIds)
            ? Task.FromResult<List<EpisodicNode>>([])
            : store.EpisodeFulltextSearchAsync(query, groupIds, limit, cancellationToken);

    internal override Task<List<EntityEdge>> EdgeBfsSearchAsync(
        GraphDriver driver, List<string>? bfsOriginNodeUuids, long bfsMaxDepth, SearchFilters searchFilter, List<string>? groupIds = null, long limit = 100, CancellationToken cancellationToken = default) =>
        store.EdgeBfsSearchAsync(bfsOriginNodeUuids, bfsMaxDepth, searchFilter, groupIds, limit, cancellationToken);

    internal override Task<List<EntityNode>> NodeBfsSearchAsync(
        GraphDriver driver, List<string>? bfsOriginNodeUuids, SearchFilters searchFilter, long bfsMaxDepth, List<string>? groupIds = null, long limit = 100, CancellationToken cancellationToken = default) =>
        store.NodeBfsSearchAsync(bfsOriginNodeUuids, searchFilter, bfsMaxDepth, groupIds, limit, cancellationToken);

    internal override Task<List<CommunityNode>> CommunityFulltextSearchAsync(
        GraphDriver driver, string query, List<string>? groupIds = null, long limit = 100, CancellationToken cancellationToken = default) =>
        NoQuery(driver, query, groupIds)
            ? Task.FromResult<List<CommunityNode>>([])
            : store.CommunityFulltextSearchAsync(query, groupIds, limit, cancellationToken);

    internal override Task<List<CommunityNode>> CommunitySimilaritySearchAsync(
        GraphDriver driver, List<double> searchVector, List<string>? groupIds = null, long limit = 100, double minScore = 0.6, CancellationToken cancellationToken = default) =>
        store.CommunitySimilaritySearchAsync(searchVector, groupIds, limit, minScore, cancellationToken);

    internal override async Task<OrderedDictionary<string, List<double>>> GetEmbeddingsForCommunitiesAsync(
        GraphDriver driver, List<CommunityNode> communities, CancellationToken cancellationToken = default)
    {
        var embeddings = await store.CommunityNodeEmbeddingsAsync(communities.Select(community => community.Uuid).ToList(), cancellationToken);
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

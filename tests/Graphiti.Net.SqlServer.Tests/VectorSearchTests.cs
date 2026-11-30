namespace Graphiti.SqlServer.Tests;

using System.Globalization;
using Graphiti.Core.Search;
using global::Neo4j.Driver;

/// <summary>
/// The score of a similarity search is the score of Neo4j: <c>(1 + cos) / 2</c>. A search returns no score, so a test
/// finds the score between two limits: the row is in the result for a limit below the score, and it is not in the
/// result for a limit above it. The comparison with the limit is strict, as <c>score &gt; $min_score</c> in the Cypher.
/// </summary>
[Collection(SqlServerFixtureGroup.Name)]
public sealed class VectorSearchTests(SqlServerFixture fixture) : SqlServerTest(fixture)
{
    private const double Step = 1e-6;

    // The shared Neo4j of the repository. The test reads one function result from it and stores nothing.
    private const string Neo4jUri = "bolt://localhost:7687";

    private static readonly SearchFilters NoFilter = new();

    // The cosine with Query is exact in 32-bit numbers: 1 / (1 * 2) = 0.5, 1, and -1.
    private static readonly List<double> Query = Vector(1);
    private static readonly List<double> Half = Vector(1, 1, 1, 1);
    private static readonly List<double> Same = Vector(1);
    private static readonly List<double> Opposite = Vector(-1);

    [Fact]
    public async Task The_score_of_a_node_search_is_one_plus_cosine_over_two_and_the_limit_is_strict()
    {
        var group = NewGroup();
        var (half, same, opposite) = ($"{group}-half", $"{group}-same", $"{group}-opposite");
        await Graph.NodeSaveAsync(Entity(half, group, embedding: Half), Driver, Ct);
        await Graph.NodeSaveAsync(Entity(same, group, embedding: Same), Driver, Ct);
        await Graph.NodeSaveAsync(Entity(opposite, group, embedding: Opposite), Driver, Ct);
        await Graph.NodeSaveAsync(Entity($"{group}-no-vector", group), Driver, Ct);

        // Cosine 0.5 gives the score 0.75.
        Assert.Equal([same, half], await Nodes(group, 0.75 - Step));
        Assert.Equal([same], await Nodes(group, 0.75));
        Assert.Equal([same], await Nodes(group, 0.75 + Step));

        // Equal vectors give the score 1.
        Assert.Equal([same], await Nodes(group, 1 - Step));
        Assert.Empty(await Nodes(group, 1));

        // Opposite vectors give the score 0. A node with no vector has no score and is in no result.
        Assert.Equal([same, half], await Nodes(group, 0));
        Assert.Equal([same, half, opposite], await Nodes(group, -Step));

        // The limit keeps the rows with the best scores.
        Assert.Equal([same], (await Search.NodeSimilaritySearchAsync(Driver, Query, NoFilter, [group], 1, -Step, Ct)).Select(n => n.Uuid));
    }

    [Fact]
    public async Task The_score_of_an_edge_search_and_of_a_community_search_is_the_same_formula()
    {
        var group = NewGroup();
        var (a, b) = ($"{group}-a", $"{group}-b");
        await Graph.NodeSaveAsync(Entity(a, group), Driver, Ct);
        await Graph.NodeSaveAsync(Entity(b, group), Driver, Ct);
        var (half, same, opposite) = ($"{group}-half", $"{group}-same", $"{group}-opposite");
        await Graph.EdgeSaveAsync(Relation(half, group, a, b, embedding: Half), Driver, Ct);
        await Graph.EdgeSaveAsync(Relation(same, group, a, b, embedding: Same), Driver, Ct);
        await Graph.EdgeSaveAsync(Relation(opposite, group, b, a, embedding: Opposite), Driver, Ct);

        Assert.Equal([same, half], await Edges(group, 0.75 - Step));
        Assert.Equal([same], await Edges(group, 0.75));
        Assert.Equal([same], await Edges(group, 1 - Step));
        Assert.Empty(await Edges(group, 1));
        Assert.Equal([same, half], await Edges(group, 0));
        Assert.Equal([same, half, opposite], await Edges(group, -Step));

        // The two end nodes of the search select the edges between them, in that direction.
        Assert.Equal(
            [opposite],
            (await Search.EdgeSimilaritySearchAsync(Driver, Query, b, a, NoFilter, [group], 10, -Step, Ct)).Select(e => e.Uuid));

        await Graph.CommunityNodeSaveAsync(Community(half, group, embedding: Half), Driver, Ct);
        await Graph.CommunityNodeSaveAsync(Community(same, group, embedding: Same), Driver, Ct);
        await Graph.CommunityNodeSaveAsync(Community(opposite, group, embedding: Opposite), Driver, Ct);
        Assert.Equal([same, half], await Communities(group, 0.75 - Step));
        Assert.Equal([same], await Communities(group, 0.75));
        Assert.Empty(await Communities(group, 1));
        Assert.Equal([same, half, opposite], await Communities(group, -Step));
    }

    [Fact]
    public async Task The_score_is_the_score_of_Neo4j_to_six_decimal_places()
    {
        // Three pairs of vectors with no special direction. The numbers come from a fixed seed.
        var random = new Random(20261130);
        var pairs = Enumerable.Range(0, 3)
            .Select(_ => (Stored: RandomVector(random), Query: RandomVector(random)))
            .ToList();

        var scores = new List<double>();
        try
        {
            var user = Environment.GetEnvironmentVariable("NEO4J_USER") ?? "neo4j";
            var password = Environment.GetEnvironmentVariable("NEO4J_PASSWORD") ?? "password";
            await using var neo4j = GraphDatabase.Driver(
                Neo4jUri, AuthTokens.Basic(user, password), options => options.WithConnectionTimeout(TimeSpan.FromSeconds(5)));
            foreach (var (stored, query) in pairs)
            {
                var result = await neo4j
                    .ExecutableQuery("RETURN vector.similarity.cosine($a, $b) AS score")
                    .WithParameters(new Dictionary<string, object?> { ["a"] = stored, ["b"] = query })
                    .WithConfig(new QueryConfig(routing: RoutingControl.Readers))
                    .ExecuteAsync(Ct);
                scores.Add(result.Result[0]["score"].As<double>());
            }
        }
        catch (ServiceUnavailableException)
        {
            Report($"vector score comparison with Neo4j: did not run, because Neo4j does not answer at {Neo4jUri}");
            Assert.Skip($"Neo4j does not answer at {Neo4jUri}, so the comparison of the score with Neo4j did not run.");
        }

        var group = NewGroup();
        foreach (var (i, (stored, query)) in pairs.Index())
        {
            var uuid = $"{group}-{i}";
            await Graph.NodeSaveAsync(Entity(uuid, group, embedding: stored), Driver, Ct);
            var below = await Search.NodeSimilaritySearchAsync(Driver, query, NoFilter, [group], 10, scores[i] - Step, Ct);
            var above = await Search.NodeSimilaritySearchAsync(Driver, query, NoFilter, [group], 10, scores[i] + Step, Ct);
            Report(string.Create(
                CultureInfo.InvariantCulture,
                $"vector score comparison with Neo4j, pair {i}: Neo4j score {scores[i]:F9}, row found below the score: {below.Any(n => n.Uuid == uuid)}, row found above the score: {above.Any(n => n.Uuid == uuid)}"));
            Assert.Contains(below, n => n.Uuid == uuid);
            Assert.DoesNotContain(above, n => n.Uuid == uuid);
            await Graph.NodeDeleteAsync(below.Single(n => n.Uuid == uuid), Driver, Ct);
        }
    }

    private static List<double> RandomVector(Random random) =>
        Enumerable.Range(0, SqlServerFixture.Dimensions).Select(_ => (random.NextDouble() * 2) - 1).ToList();

    private async Task<List<string>> Nodes(string group, double minScore) =>
        (await Search.NodeSimilaritySearchAsync(Driver, Query, NoFilter, [group], 10, minScore, Ct)).Select(n => n.Uuid).ToList();

    private async Task<List<string>> Edges(string group, double minScore) =>
        (await Search.EdgeSimilaritySearchAsync(Driver, Query, null, null, NoFilter, [group], 10, minScore, Ct)).Select(e => e.Uuid).ToList();

    private async Task<List<string>> Communities(string group, double minScore) =>
        (await Search.CommunitySimilaritySearchAsync(Driver, Query, [group], 10, minScore, Ct)).Select(c => c.Uuid).ToList();
}

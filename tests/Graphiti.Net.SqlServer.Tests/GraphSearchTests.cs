namespace Graphiti.SqlServer.Tests;

using Graphiti.Core;
using Graphiti.Core.Search;

[Collection(SqlServerFixtureGroup.Name)]
public sealed class GraphSearchTests(SqlServerFixture fixture) : SqlServerTest(fixture)
{
    private static readonly SearchFilters NoFilter = new();

    /// <summary>
    /// The graph of the test, in the group <c>g</c> if no other group is named:
    /// <code>
    /// P (episode) -MENTIONS-> A -ab-> B -bc-> C -cd-> D
    ///                         ^               |
    ///                         +------ca-------+
    ///                                         C -co-> O   (O and the edge co are in the group h)
    /// </code>
    /// The chain is A, B, C, D. The cycle is A, B, C, A.
    /// </summary>
    [Fact]
    public async Task A_breadth_first_search_returns_the_exact_nodes_and_edges_of_each_depth()
    {
        var (g, h) = (NewGroup(), NewGroup());
        string N(string name) => $"{g}-{name}";
        foreach (var name in new[] { "A", "B", "C", "D" })
        {
            await Graph.NodeSaveAsync(Entity(N(name), g), Driver, Ct);
        }

        await Graph.NodeSaveAsync(Entity(N("O"), h), Driver, Ct);
        await Graph.EpisodicNodeSaveAsync(Episode(N("P"), g), Driver, Ct);
        await Graph.EpisodicEdgeSaveAsync(
            new EpisodicEdge { Uuid = N("pa"), GroupId = g, SourceNodeUuid = N("P"), TargetNodeUuid = N("A"), CreatedAt = Created }, Driver, Ct);
        await Graph.EdgeSaveAsync(Relation(N("ab"), g, N("A"), N("B")), Driver, Ct);
        await Graph.EdgeSaveAsync(Relation(N("bc"), g, N("B"), N("C")), Driver, Ct);
        await Graph.EdgeSaveAsync(Relation(N("cd"), g, N("C"), N("D")), Driver, Ct);
        await Graph.EdgeSaveAsync(Relation(N("ca"), g, N("C"), N("A")), Driver, Ct);
        await Graph.EdgeSaveAsync(Relation(N("co"), h, N("C"), N("O")), Driver, Ct);

        async Task<List<string>> Nodes(string origin, long depth, List<string>? groups) =>
            (await Search.NodeBfsSearchAsync(Driver, [N(origin)], NoFilter, depth, groups, 100, Ct))
            .Select(n => n.Uuid[(g.Length + 1)..]).Order(StringComparer.Ordinal).ToList();
        async Task<List<string>> Edges(string origin, long depth, List<string>? groups) =>
            (await Search.EdgeBfsSearchAsync(Driver, [N(origin)], depth, NoFilter, groups, 100, Ct))
            .Select(e => e.Uuid[(g.Length + 1)..]).Order(StringComparer.Ordinal).ToList();

        // Nodes from the entity A. Depth 3 closes the cycle, so A is a result of its own search.
        // O is 3 edges from A, but it is in another group than the origin, so it is in no result.
        Assert.Equal(["B"], await Nodes("A", 1, [g]));
        Assert.Equal(["B", "C"], await Nodes("A", 2, [g]));
        Assert.Equal(["A", "B", "C", "D"], await Nodes("A", 3, [g]));
        Assert.Equal(["A", "B", "C", "D"], await Nodes("A", 3, null));
        Assert.Equal(["A", "B", "C", "D"], await Nodes("A", 9, null));

        // Nodes from the episode P, over its MENTIONS edge.
        Assert.Equal(["A"], await Nodes("P", 1, [g]));
        Assert.Equal(["A", "B"], await Nodes("P", 2, [g]));
        Assert.Equal(["A", "B", "C"], await Nodes("P", 3, [g]));

        // A path follows an edge in its direction only: D has no edge that leaves it.
        Assert.Empty(await Nodes("D", 3, [g]));
        Assert.Empty(await Nodes("O", 3, null));

        // Edges from the entity A.
        Assert.Equal(["ab"], await Edges("A", 1, [g]));
        Assert.Equal(["ab", "bc"], await Edges("A", 2, [g]));
        Assert.Equal(["ab", "bc", "ca", "cd"], await Edges("A", 3, [g]));

        // Edges from the episode P. The MENTIONS edge is on the path, but the result has RELATES_TO edges only.
        Assert.Empty(await Edges("P", 1, [g]));
        Assert.Equal(["ab"], await Edges("P", 2, [g]));
        Assert.Equal(["ab", "bc"], await Edges("P", 3, [g]));

        // The group filter of the edge search reads the group of the edge.
        Assert.Equal(["ab", "bc", "ca", "cd", "co"], await Edges("A", 3, null));
        Assert.Equal(["co"], await Edges("A", 3, [h]));
        Assert.Empty(await Nodes("A", 3, [h]));

        // Two origins, a limit, and the calls that upstream answers with an empty list.
        var both = await Search.NodeBfsSearchAsync(Driver, [N("A"), N("P")], NoFilter, 1, [g], 100, Ct);
        Assert.Equal([N("A"), N("B")], both.Select(n => n.Uuid).Order(StringComparer.Ordinal));
        Assert.Equal(2, (await Search.NodeBfsSearchAsync(Driver, [N("A")], NoFilter, 3, [g], 2, Ct)).Count);
        Assert.Equal(2, (await Search.EdgeBfsSearchAsync(Driver, [N("A")], 3, NoFilter, [g], 2, Ct)).Count);
        Assert.Empty(await Search.NodeBfsSearchAsync(Driver, null, NoFilter, 3, [g], 100, Ct));
        Assert.Empty(await Search.EdgeBfsSearchAsync(Driver, [], 3, NoFilter, [g], 100, Ct));
        Assert.Empty(await Nodes("missing", 3, [g]));
    }

    [Fact]
    public async Task The_group_filter_of_each_search_returns_no_row_of_another_group()
    {
        var (g, h) = (NewGroup(), NewGroup());
        var word = NewWord();
        foreach (var group in new[] { g, h })
        {
            await Graph.NodeSaveAsync(Entity($"{group}-a", group, name: $"node {word}", embedding: Vector(1)), Driver, Ct);
            await Graph.NodeSaveAsync(Entity($"{group}-b", group, name: "other", embedding: Vector(0, 1)), Driver, Ct);
            await Graph.EdgeSaveAsync(Relation($"{group}-ab", group, $"{group}-a", $"{group}-b", fact: $"fact {word}", embedding: Vector(1)), Driver, Ct);
            await Graph.EpisodicNodeSaveAsync(Episode($"{group}-episode", group, $"content {word}"), Driver, Ct);
            await Graph.CommunityNodeSaveAsync(Community($"{group}-community", group, name: $"community {word}", embedding: Vector(1)), Driver, Ct);
        }

        // An edge of the group g from a node of g to a node of h.
        await Graph.EdgeSaveAsync(Relation($"{g}-cross", g, $"{g}-a", $"{h}-a", fact: "cross", embedding: Vector(0, 0, 1)), Driver, Ct);

        // Full-text search.
        Assert.Equal([$"{g}-a"], (await Search.NodeFulltextSearchAsync(Driver, word, NoFilter, [g], 10, Ct)).Select(n => n.Uuid));
        Assert.Equal([$"{h}-a"], (await Search.NodeFulltextSearchAsync(Driver, word, NoFilter, [h], 10, Ct)).Select(n => n.Uuid));
        Assert.Equal(
            new[] { $"{g}-a", $"{h}-a" }.Order(StringComparer.Ordinal),
            (await Search.NodeFulltextSearchAsync(Driver, word, NoFilter, [g, h], 10, Ct)).Select(n => n.Uuid).Order(StringComparer.Ordinal));
        Assert.Equal([$"{g}-ab"], (await Search.EdgeFulltextSearchAsync(Driver, word, NoFilter, [g], 10, Ct)).Select(e => e.Uuid));
        Assert.Equal([$"{g}-episode"], (await Search.EpisodeFulltextSearchAsync(Driver, word, NoFilter, [g], 10, Ct)).Select(e => e.Uuid));
        Assert.Equal([$"{g}-community"], (await Search.CommunityFulltextSearchAsync(Driver, word, [g], 10, Ct)).Select(c => c.Uuid));

        // Similarity search.
        Assert.Equal([$"{g}-a"], (await Search.NodeSimilaritySearchAsync(Driver, Vector(1), NoFilter, [g], 10, 0.9, Ct)).Select(n => n.Uuid));
        Assert.Equal([$"{g}-ab"], (await Search.EdgeSimilaritySearchAsync(Driver, Vector(1), null, null, NoFilter, [g], 10, 0.9, Ct)).Select(e => e.Uuid));
        Assert.Equal([$"{g}-community"], (await Search.CommunitySimilaritySearchAsync(Driver, Vector(1), [g], 10, 0.9, Ct)).Select(c => c.Uuid));

        // Breadth-first search. The node a of h is one edge from the node a of g.
        Assert.Equal([$"{g}-b"], (await Search.NodeBfsSearchAsync(Driver, [$"{g}-a"], NoFilter, 3, [g], 100, Ct)).Select(n => n.Uuid));
        Assert.Equal(
            [$"{g}-ab", $"{g}-cross"],
            (await Search.EdgeBfsSearchAsync(Driver, [$"{g}-a"], 3, NoFilter, [g], 100, Ct)).Select(e => e.Uuid).Order(StringComparer.Ordinal));
        Assert.Empty(await Search.EdgeBfsSearchAsync(Driver, [$"{g}-a"], 1, NoFilter, [h], 100, Ct));
    }

    [Fact]
    public async Task The_filters_select_by_node_label_edge_type_edge_uuid_end_node_and_date()
    {
        var g = NewGroup();
        string N(string name) => $"{g}-{name}";
        var vector = Vector(1);
        await Graph.NodeSaveAsync(Entity(N("p1"), g, embedding: vector, labels: ["Person"]), Driver, Ct);
        await Graph.NodeSaveAsync(Entity(N("p2"), g, embedding: vector, labels: ["Person", "Employee"]), Driver, Ct);
        await Graph.NodeSaveAsync(Entity(N("c1"), g, embedding: vector, labels: ["Company"]), Driver, Ct);

        async Task SaveEdge(string name, string source, string target, string type, string? validAt, string? invalidAt)
        {
            var edge = Relation(N(name), g, N(source), N(target), type, embedding: vector);
            edge.ValidAt = validAt is null ? null : At(validAt);
            edge.InvalidAt = invalidAt is null ? null : At(invalidAt);
            await Graph.EdgeSaveAsync(edge, Driver, Ct);
        }

        await SaveEdge("e1", "p1", "c1", "WORKS_AT", "2024-01-01T00:00:00+00:00", null);
        await SaveEdge("e2", "p1", "p2", "KNOWS", "2023-12-31T23:59:59.999999+00:00", "2024-06-01T00:00:00+00:00");
        await SaveEdge("e3", "p2", "c1", "WORKS_AT", null, null);
        await SaveEdge("e4", "p2", "p1", "KNOWS", "2025-02-02T00:00:00+05:00", "2025-03-03T00:00:00+00:00");

        async Task<List<string>> Edges(SearchFilters filter) =>
            (await Search.EdgeSimilaritySearchAsync(Driver, vector, null, null, filter, [g], 100, 0.5, Ct))
            .Select(e => e.Uuid[(g.Length + 1)..]).ToList();
        async Task<List<string>> Nodes(SearchFilters filter) =>
            (await Search.NodeSimilaritySearchAsync(Driver, vector, filter, [g], 100, 0.5, Ct))
            .Select(n => n.Uuid[(g.Length + 1)..]).ToList();
        static List<List<DateFilter>> One(ComparisonOperator op, string? date = null) =>
            [[new DateFilter { Date = date is null ? null : At(date), ComparisonOperator = op }]];

        Assert.Equal(["e1", "e2", "e3", "e4"], await Edges(NoFilter));
        Assert.Equal(["c1", "p1", "p2"], await Nodes(NoFilter));

        // Node labels: a node needs one of the labels, and an edge needs it at each end.
        Assert.Equal(["p1", "p2"], await Nodes(new SearchFilters { NodeLabels = ["Person"] }));
        Assert.Equal(["c1"], await Nodes(new SearchFilters { NodeLabels = ["Company"] }));
        Assert.Equal(["c1", "p2"], await Nodes(new SearchFilters { NodeLabels = ["Company", "Employee"] }));
        Assert.Empty(await Nodes(new SearchFilters { NodeLabels = ["Place"] }));
        Assert.Equal(["e2", "e4"], await Edges(new SearchFilters { NodeLabels = ["Person"] }));

        // Edge types, edge uuids, and the uuids of the end nodes.
        Assert.Equal(["e1", "e3"], await Edges(new SearchFilters { EdgeTypes = ["WORKS_AT"] }));
        Assert.Equal(["e1", "e2", "e3", "e4"], await Edges(new SearchFilters { EdgeTypes = ["WORKS_AT", "KNOWS"] }));
        Assert.Equal(["e2", "e3"], await Edges(new SearchFilters { EdgeUuids = [N("e3"), N("e2"), N("missing")] }));
        Assert.Equal(["e1", "e2"], await Edges(new SearchFilters { EdgeSourceNodeUuids = [N("p1")] }));
        Assert.Equal(["e1", "e3"], await Edges(new SearchFilters { EdgeTargetNodeUuids = [N("c1")] }));

        // A date filter with IS NULL, and one with >=. The limit date is equal to the date of e1.
        Assert.Equal(["e1", "e3"], await Edges(new SearchFilters { InvalidAt = One(ComparisonOperator.IsNull) }));
        Assert.Equal(["e2", "e4"], await Edges(new SearchFilters { InvalidAt = One(ComparisonOperator.IsNotNull) }));
        Assert.Equal(["e1", "e4"], await Edges(new SearchFilters { ValidAt = One(ComparisonOperator.GreaterThanEqual, "2024-01-01T00:00:00+00:00") }));
        Assert.Equal(["e1", "e4"], await Edges(new SearchFilters { ValidAt = One(ComparisonOperator.GreaterThanEqual, "2024-01-01T05:30:00+05:30") }));
        Assert.Equal(["e4"], await Edges(new SearchFilters { ValidAt = One(ComparisonOperator.GreaterThan, "2024-01-01T00:00:00+00:00") }));
        Assert.Equal(["e2"], await Edges(new SearchFilters { ValidAt = One(ComparisonOperator.LessThan, "2024-01-01T00:00:00+00:00") }));

        // Two filters together, and two alternatives of one date filter.
        Assert.Equal(
            ["e4"],
            await Edges(new SearchFilters { EdgeTypes = ["KNOWS"], ValidAt = One(ComparisonOperator.GreaterThanEqual, "2024-01-01T00:00:00+00:00") }));
        Assert.Equal(
            ["e1", "e3", "e4"],
            await Edges(new SearchFilters
            {
                ValidAt =
                [
                    [new DateFilter { ComparisonOperator = ComparisonOperator.IsNull }],
                    [new DateFilter { Date = At("2024-01-01T00:00:00+00:00"), ComparisonOperator = ComparisonOperator.GreaterThanEqual }],
                ],
            }));
    }
}

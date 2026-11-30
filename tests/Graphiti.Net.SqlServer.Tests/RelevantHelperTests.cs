namespace Graphiti.SqlServer.Tests;

using Graphiti.Core;
using Graphiti.Core.Search;

/// <summary>
/// The three functions of <c>search_utils.py</c> that put a filter text into their Cypher. No function of the core
/// calls them at the pinned version, so these tests call them directly.
/// </summary>
[Collection(SqlServerFixtureGroup.Name)]
public sealed class RelevantHelperTests(SqlServerFixture fixture) : SqlServerTest(fixture)
{
    [Fact]
    public async Task Relevant_nodes_are_the_near_vectors_first_and_then_the_full_text_matches()
    {
        var group = NewGroup();
        var (nearWord, textWord) = (NewWord(), NewWord());
        var (a, b, c, t) = ($"{group}-a", $"{group}-b", $"{group}-c", $"{group}-t");
        await Driver.EntityNodeOps.SaveBulkAsync(
            Driver,
            [
                Entity(a, group, name: nearWord, embedding: Vector(1, 0), labels: ["Person"]),
                Entity(b, group, name: "other", embedding: Vector(1, 0.1)),
                Entity(c, group, name: "far", embedding: Vector(0, 1), labels: ["Person"]),

                // No near vector, and its name holds the two words of the second query.
                Entity(t, group, name: $"{textWord} {nearWord}", embedding: Vector(0, 0, 1), labels: ["Person"]),
            ],
            null,
            cancellationToken: Ct);

        var query = Entity($"{group}-q", group, name: $"{nearWord} {textWord}", embedding: Vector(1, 0));
        var nothing = Entity($"{group}-n", group, name: NewWord(), embedding: Vector(1, 0));

        var found = await SearchUtils.GetRelevantNodesAsync(Driver, [query, nothing], new SearchFilters(), cancellationToken: Ct);

        // The vector matches a and b come first, best first. The full-text search then adds t.
        Assert.Equal([a, b, t], found[0].Select(n => n.Uuid));
        Assert.Equal(nearWord, found[0][0].Name);
        Assert.NotNull(found[0][0].NameEmbedding);

        // No stored name holds the word of the second node. The Cypher text gives no row then, and so does the driver.
        Assert.Empty(found[1]);

        // The label filter holds for the vector matches only, as in the Cypher text.
        var people = await SearchUtils.GetRelevantNodesAsync(
            Driver, [query], new SearchFilters { NodeLabels = ["Person"] }, cancellationToken: Ct);
        Assert.Equal([a, t], people[0].Select(n => n.Uuid));

        Assert.Empty(await SearchUtils.GetRelevantNodesAsync(Driver, [], new SearchFilters(), cancellationToken: Ct));
    }

    [Fact]
    public async Task Relevant_edges_and_invalidation_candidates_follow_the_end_nodes_the_vector_and_the_filter()
    {
        var group = NewGroup();
        var (a, b, c) = ($"{group}-a", $"{group}-b", $"{group}-c");
        var (forward, backward, far, aside, into) = ($"{group}-1", $"{group}-2", $"{group}-3", $"{group}-4", $"{group}-5");
        await Driver.EntityNodeOps.SaveBulkAsync(Driver, [Entity(a, group), Entity(b, group), Entity(c, group)], null, cancellationToken: Ct);

        var early = Relation(forward, group, a, b, "KNOWS", embedding: Vector(1, 0));
        early.ValidAt = At("2024-01-01T00:00:00+00:00");
        var late = Relation(backward, group, b, a, "KNOWS", embedding: Vector(1, 0.1));
        late.ValidAt = At("2024-06-01T00:00:00+00:00");
        await Driver.EntityEdgeOps.SaveBulkAsync(
            Driver,
            [
                early,
                late,
                Relation(far, group, a, b, "KNOWS", embedding: Vector(0, 1)),
                Relation(aside, group, a, c, "OTHER", embedding: Vector(1, 0)),
                Relation(into, group, c, b, "OTHER", embedding: Vector(1, 0)),
            ],
            null,
            cancellationToken: Ct);

        var query = Relation($"{group}-q", group, a, b, "KNOWS", embedding: Vector(1, 0));

        // The edges between a and b in one of the two directions, with a near vector, best first.
        var relevant = await SearchUtils.GetRelevantEdgesAsync(Driver, [query], new SearchFilters(), cancellationToken: Ct);
        Assert.Equal([forward, backward], relevant[0].Select(e => e.Uuid));
        Assert.NotNull(relevant[0][0].FactEmbedding);

        var since = new SearchFilters
        {
            ValidAt = [[new DateFilter { Date = At("2024-03-01T00:00:00+00:00"), ComparisonOperator = ComparisonOperator.GreaterThanEqual }]],
        };
        Assert.Equal([backward], (await SearchUtils.GetRelevantEdgesAsync(Driver, [query], since, cancellationToken: Ct))[0].Select(e => e.Uuid));
        Assert.Equal(
            [forward],
            (await SearchUtils.GetRelevantEdgesAsync(Driver, [query], new SearchFilters { EdgeUuids = [forward, far] }, cancellationToken: Ct))[0]
                .Select(e => e.Uuid));

        // Each edge of the group at a or b with a near vector. The vectors of four edges are equal or near.
        var candidates = await SearchUtils.GetEdgeInvalidationCandidatesAsync(Driver, [query], new SearchFilters(), cancellationToken: Ct);
        Assert.Equal(new[] { forward, backward, aside, into }.Order(), candidates[0].Select(e => e.Uuid).Order());
        Assert.Equal(backward, candidates[0][^1].Uuid);

        // The Cypher text is `source test OR target test AND filter`. The filter thus holds only for the target
        // test: the edge from a to c stays, because its source is a, and the edge from c to b goes.
        var known = await SearchUtils.GetEdgeInvalidationCandidatesAsync(
            Driver, [query], new SearchFilters { EdgeTypes = ["KNOWS"] }, cancellationToken: Ct);
        Assert.Equal(new[] { forward, backward, aside }.Order(), known[0].Select(e => e.Uuid).Order());

        var one = await SearchUtils.GetEdgeInvalidationCandidatesAsync(Driver, [query], new SearchFilters(), limit: 1, cancellationToken: Ct);
        Assert.Single(one[0]);
    }
}

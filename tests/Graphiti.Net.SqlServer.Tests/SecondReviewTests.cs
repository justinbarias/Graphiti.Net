namespace Graphiti.SqlServer.Tests;

using System.Diagnostics;
using Graphiti.Core;
using Graphiti.Core.Search;
using Graphiti.PyCompat;

/// <summary>
/// One test for each defect that the second adversarial review of 2026-11-30 found and that has a fix (plan 0008).
/// </summary>
[Collection(SqlServerFixtureGroup.Name)]
public sealed class SecondReviewTests(SqlServerFixture fixture) : SqlServerTest(fixture)
{
    private static readonly SearchFilters NoFilter = new();

    [Fact]
    public async Task A_clear_of_one_group_keeps_a_community_membership_whose_target_has_the_uuid_of_a_cleared_entity()
    {
        var (groupA, groupB) = (NewGroup(), NewGroup());
        var (parent, shared, membership) = ($"{groupB}-parent", $"{groupB}-shared", $"{groupB}-membership");
        await Graph.CommunityNodeSaveAsync(Community(parent, groupB), Driver, Ct);
        await Graph.CommunityNodeSaveAsync(Community(shared, groupB), Driver, Ct);
        await Graph.CommunityEdgeSaveAsync(
            new CommunityEdge { Uuid = membership, GroupId = groupB, SourceNodeUuid = parent, TargetNodeUuid = shared, CreatedAt = Created }, Driver, Ct);

        // An entity of another group with the uuid of the community that is the target of the membership.
        await Driver.EntityNodeOps.SaveAsync(Driver, Entity(shared, groupA), null, Ct);
        await Graph.ClearDataAsync(Driver, [groupA], Ct);

        Assert.Empty(await Graph.NodeGetByGroupIdsAsync(null, Driver, [groupA], cancellationToken: Ct));
        Assert.Equal([membership], (await Graph.CommunityEdgeGetByUuidsAsync(null, Driver, [membership], Ct)).Select(e => e.Uuid));

        // The delete of the community itself removes the membership.
        await Graph.ClearDataAsync(Driver, [groupB], Ct);
        Assert.Empty(await Graph.CommunityEdgeGetByUuidsAsync(null, Driver, [membership], Ct));
    }

    [Fact]
    public async Task A_save_refuses_a_uuid_or_a_group_that_ends_with_a_space()
    {
        var group = NewGroup();

        // SQL Server compares 'tenant ' and 'tenant' as equal, so the driver stores no key with a space at its end.
        var spacedGroup = await Assert.ThrowsAsync<ArgumentException>(
            () => Driver.EntityNodeOps.SaveAsync(Driver, Entity($"{group}-a", group + " "), null, Ct));
        Assert.Contains("ends with a space", spacedGroup.Message, StringComparison.Ordinal);
        await Assert.ThrowsAsync<ArgumentException>(() => Driver.EntityNodeOps.SaveAsync(Driver, Entity($"{group}-a ", group), null, Ct));
        await Assert.ThrowsAsync<ArgumentException>(
            () => Driver.EntityNodeOps.SaveBulkAsync(Driver, [Entity($"{group}-b ", group)], null, cancellationToken: Ct));
        Assert.Empty(await Graph.NodeGetByGroupIdsAsync(null, Driver, [group], cancellationToken: Ct));
    }

    [Fact]
    public async Task The_exact_term_form_takes_a_star_as_no_part_of_a_word_and_leaves_out_a_word_that_is_too_long()
    {
        Assert.Equal("\"shoe\"", SqlServerStore.ExactTermsQuery("shoe*"));
        Assert.Equal("\"shoe\"", SqlServerStore.ExactTermsQuery(new string('a', 3999) + " shoe"));
        Assert.Equal("\"red\" OR \"shoe\"", SqlServerStore.ExactTermsQuery("red* \"shoe\" *"));

        var group = NewGroup();
        var (shoe, maker) = ($"{group}-shoe", $"{group}-maker");
        await Driver.EntityNodeOps.SaveBulkAsync(
            Driver, [Entity(shoe, group, name: "a red shoe"), Entity(maker, group, name: "the old shoemaker")], null, cancellationToken: Ct);

        var exact = new SqlServerDriver(Fixture.ConnectionString, SqlServerFixture.Dimensions);
        exact.Store.FullTextExactTerms = true;
        var search = exact.SearchInterface!;

        // "shoe*" in quotation marks is the search for each word that starts with "shoe". The star is thus removed.
        Assert.Equal([shoe], (await search.NodeFulltextSearchAsync(exact, "shoe*", NoFilter, [group], 10, Ct)).Select(n => n.Uuid));
        Assert.Equal(
            [shoe],
            (await search.NodeFulltextSearchAsync(exact, new string('a', 3999) + " shoe", NoFilter, [group], 10, Ct)).Select(n => n.Uuid));
    }

    [Fact]
    public async Task A_search_waits_for_the_index_past_the_time_limit_of_a_command()
    {
        var group = NewGroup();

        // A driver of its own with a command time limit of 1 second. The index needs more than that after a write.
        var slow = new SqlServerDriver(Fixture.ConnectionString, SqlServerFixture.Dimensions);
        slow.Store.Db.CommandTimeoutSeconds = 1;
        slow.Store.FullTextWaitMilliseconds = 20_000;

        var longest = 0L;
        for (var i = 0; i < 3; i++)
        {
            var word = NewWord();
            await Driver.EntityNodeOps.SaveAsync(Driver, Entity($"{group}-{i}", group, name: word), null, Ct);
            var watch = Stopwatch.StartNew();
            var found = await slow.SearchInterface!.NodeFulltextSearchAsync(slow, word, NoFilter, [group], 10, Ct);
            longest = Math.Max(longest, watch.ElapsedMilliseconds);
            Assert.Equal([$"{group}-{i}"], found.Select(n => n.Uuid));
        }

        Report($"full-text search with a command time limit of 1 second directly after a save: 3 of 3 found the row, longest search {longest} ms");
        Assert.True(longest > 1000, "One of the searches must wait for the index for more than the command time limit of 1 second.");
    }

    [Fact]
    public async Task An_attribute_lookup_compares_the_items_of_a_list_by_value()
    {
        var group = NewGroup();
        var uuid = $"{group}-node";
        var node = Entity(uuid, group);
        node.Attributes = new OrderedDictionary<string, object?>
        {
            ["numbers"] = new List<object?> { 1L, 2.5, -0.0 },
            ["mixed"] = new List<object?> { "a", true, 3L },
            ["holes"] = new List<object?> { "a", null },
        };
        await Driver.EntityNodeOps.SaveAsync(Driver, node, null, Ct);

        Task<List<EntityNode>> Lookup(string key, params object?[] items) =>
            Graph.NodeGetByAttributeValuesAsync(
                null, Driver, group, new OrderedDictionary<string, object?> { [key] = items.ToList() }, cancellationToken: Ct);

        // In Cypher 1 = 1.0 and 0.0 = -0.0, so the lists are equal.
        Assert.Single(await Lookup("numbers", 1L, 2.5, -0.0));
        Assert.Single(await Lookup("numbers", 1.0, 2.5, 0.0));
        Assert.Empty(await Lookup("numbers", 1L, 2.5));
        Assert.Empty(await Lookup("numbers", 1L, 2.5, 0.0, 4L));
        Assert.Empty(await Lookup("numbers", 2.5, 1L, 0.0));
        Assert.Empty(await Lookup("numbers", 1L, 2.6, 0.0));

        Assert.Single(await Lookup("mixed", "a", true, 3.0));
        Assert.Empty(await Lookup("mixed", "a", false, 3L));
        Assert.Empty(await Lookup("mixed", "A", true, 3L));
        Assert.Empty(await Lookup("mixed", "a", "true", 3L));

        // A comparison with null is not true in Cypher, so a list with a null item is equal to no list.
        Assert.Empty(await Lookup("holes", "a", null));
    }

    [Fact]
    public async Task The_relevant_helpers_follow_the_group_of_each_node_the_fields_of_the_Cypher_text_and_a_limit_below_zero()
    {
        var (groupA, groupB) = (NewGroup(), NewGroup());
        var word = NewWord();
        var (a, b) = ($"{groupA}-a", $"{groupA}-b");
        await Driver.EntityNodeOps.SaveBulkAsync(
            Driver, [Entity(a, groupA, name: word, embedding: Vector(1, 0)), Entity(b, groupA, name: "other", embedding: Vector(1, 0.1))], null, cancellationToken: Ct);

        // The Cypher text searches the full-text index for the group of each node and keeps only the matches of the
        // group of the first node. The second node is in another group, so it has no match.
        var first = Entity($"{groupA}-q", groupA, name: word, embedding: Vector(1, 0));
        var second = Entity($"{groupB}-q", groupB, name: word, embedding: Vector(1, 0));
        var found = await SearchUtils.GetRelevantNodesAsync(Driver, [first, second], new SearchFilters(), cancellationToken: Ct);
        Assert.Equal([a, b], found[0].Select(n => n.Uuid));
        Assert.Empty(found[1]);

        var (forward, backward) = ($"{groupA}-1", $"{groupA}-2");
        var near = Relation(forward, groupA, a, b, "KNOWS", embedding: Vector(1, 0));
        near.ReferenceTime = At("2019-01-01T00:00:00+00:00");
        await Driver.EntityEdgeOps.SaveBulkAsync(
            Driver, [near, Relation(backward, groupA, b, a, "KNOWS", embedding: Vector(1, 0.1))], null, cancellationToken: Ct);
        Assert.NotNull(Assert.Single(await Graph.EdgeGetByUuidsAsync(null, Driver, [forward], Ct)).ReferenceTime);

        // The two Cypher texts return no reference_time.
        var query = Relation($"{groupA}-q", groupA, a, b, "KNOWS", embedding: Vector(1, 0));
        var relevant = await SearchUtils.GetRelevantEdgesAsync(Driver, [query], new SearchFilters(), cancellationToken: Ct);
        Assert.Equal([forward, backward], relevant[0].Select(e => e.Uuid));
        Assert.Null(relevant[0][0].ReferenceTime);
        var candidates = await SearchUtils.GetEdgeInvalidationCandidatesAsync(Driver, [query], new SearchFilters(), cancellationToken: Ct);
        Assert.Null(candidates[0].Single(e => e.Uuid == forward).ReferenceTime);

        // `collect(...)[..$limit]` with -1 is the list without its last item.
        Assert.Equal([forward], (await SearchUtils.GetRelevantEdgesAsync(Driver, [query], new SearchFilters(), limit: -1, cancellationToken: Ct))[0].Select(e => e.Uuid));
        Assert.Equal(
            [forward],
            (await SearchUtils.GetEdgeInvalidationCandidatesAsync(Driver, [query], new SearchFilters(), limit: -1, cancellationToken: Ct))[0].Select(e => e.Uuid));
        Assert.Empty((await SearchUtils.GetRelevantEdgesAsync(Driver, [query], new SearchFilters(), limit: -2, cancellationToken: Ct))[0]);
    }

    [Fact]
    public async Task A_search_of_one_group_ends_while_another_group_writes_with_no_pause()
    {
        const int Searches = 12;
        var (writerGroup, readerGroup) = (NewGroup(), NewGroup());

        // The index is never quiet while the other group writes. The wait then ends after a full crawl of the index.
        // A driver of its own with a wait limit of 20 seconds, so that a search that waits for a quiet index fails
        // inside the time of the test.
        var reader = new SqlServerDriver(Fixture.ConnectionString, SqlServerFixture.Dimensions);
        reader.Store.FullTextWaitMilliseconds = 20_000;

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var written = 0;
        var writer = Task.Run(
            async () =>
            {
                while (!stop.IsCancellationRequested)
                {
                    await Driver.EntityNodeOps.SaveAsync(Driver, Entity($"{writerGroup}-{written}", writerGroup, name: NewWord()), null, CancellationToken.None);
                    written++;
                }
            },
            CancellationToken.None);

        var times = new List<long>();
        var failed = 0;
        try
        {
            for (var i = 0; i < Searches; i++)
            {
                var word = NewWord();
                await Driver.EntityNodeOps.SaveAsync(Driver, Entity($"{readerGroup}-{i}", readerGroup, name: word), null, Ct);
                var watch = Stopwatch.StartNew();
                try
                {
                    var found = await reader.SearchInterface!.NodeFulltextSearchAsync(reader, word, NoFilter, [readerGroup], 10, Ct);

                    // A search that ends must hold the row: the wait never gives a result that lacks a committed row.
                    Assert.Equal([$"{readerGroup}-{i}"], found.Select(n => n.Uuid));
                }
                catch (TimeoutException)
                {
                    failed++;
                }

                times.Add(watch.ElapsedMilliseconds);
            }
        }
        finally
        {
            await stop.CancelAsync();
            await writer;
        }

        Report(
            $"full-text search of one group while another group saved {written} nodes with no pause: {Searches - failed} of {Searches} searches found the row, "
            + $"{failed} ended with TimeoutException at the limit of 20 seconds, search times in ms {string.Join(", ", times)}");
        Assert.Equal(0, failed);
    }
}

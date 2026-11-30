namespace Graphiti.SqlServer.Tests;

using System.Diagnostics;
using Graphiti.Core;
using Graphiti.Core.Search;
using Graphiti.PyCompat;
using Microsoft.Data.SqlClient;

/// <summary>
/// One test for each defect that the second and the third adversarial review of 2026-11-30 found and that has a fix
/// (plan 0008).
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

        // The same with the time limit in the connection string, which is the public way to set it.
        var fromString = new SqlServerDriver(Fixture.ConnectionString + ";Command Timeout=1", SqlServerFixture.Dimensions);
        fromString.Store.FullTextWaitMilliseconds = 20_000;
        var last = NewWord();
        await Driver.EntityNodeOps.SaveAsync(Driver, Entity($"{group}-last", group, name: last), null, Ct);
        Assert.Equal(
            [$"{group}-last"],
            (await fromString.SearchInterface!.NodeFulltextSearchAsync(fromString, last, NoFilter, [group], 10, Ct)).Select(n => n.Uuid));
    }

    [Theory]
    [InlineData(";Command Timeout=120", 30_000, 150)]
    [InlineData(";Command Timeout=1", 20_000, 21)]
    [InlineData(";Command Timeout=1", 1, 2)]
    [InlineData(";Command Timeout=0", 30_000, 0)]
    [InlineData(";Command Timeout=2147483647", 30_000, int.MaxValue)]
    [InlineData("", 30_000, 60)]
    public void A_statement_with_the_wait_adds_the_wait_limit_to_the_command_time_limit_of_the_connection_string(
        string setting, int waitMilliseconds, int expectedSeconds)
    {
        var driver = new SqlServerDriver(Fixture.ConnectionString + setting, SqlServerFixture.Dimensions);
        driver.Store.FullTextWaitMilliseconds = waitMilliseconds;
        using var connection = new SqlConnection(Fixture.ConnectionString + setting);

        using var waits = driver.Store.Db.Command(connection, null, driver.Store.WaitForIndex("entity_node") + "SELECT 1;", []);
        Assert.Equal(expectedSeconds, waits.CommandTimeout);

        // A statement with no wait keeps the time limit of the connection string.
        using var plain = driver.Store.Db.Command(connection, null, "SELECT 1;", []);
        Assert.Equal(connection.CommandTimeout, plain.CommandTimeout);
    }

    [Fact]
    public async Task The_wait_limit_is_a_time_also_when_one_round_of_the_wait_takes_longer()
    {
        const int Limit = 600;
        var group = NewGroup();
        var impatient = new SqlServerDriver(Fixture.ConnectionString, SqlServerFixture.Dimensions);
        impatient.Store.FullTextWaitMilliseconds = Limit;

        // The wait statement of the driver, with a delay of 200 ms and not 20 ms in each round. This is a busy server,
        // where a delay takes longer than its time. A limit that counts rounds of 20 ms (30 rounds here) then ends
        // after 6 seconds. The index is quiet before that, so such a statement ends with no error.
        var statement = impatient.Store.WaitForIndex("entity_node");
        var slow = statement.Replace("WAITFOR DELAY '00:00:00.020'", "WAITFOR DELAY '00:00:00.200'", StringComparison.Ordinal);
        Assert.NotEqual(statement, slow);

        var failures = new List<long>();
        for (var i = 0; i < 5 && failures.Count == 0; i++)
        {
            var word = NewWord();
            await Driver.EntityNodeOps.SaveAsync(Driver, Entity($"{group}-{i}", group, name: word), null, Ct);
            var watch = Stopwatch.StartNew();
            try
            {
                await impatient.Store.Db.QueryAsync(null, slow + "SELECT CAST(@ft_done AS int) AS reason;", [], Ct);
            }
            catch (TimeoutException)
            {
                failures.Add(watch.ElapsedMilliseconds);
            }

            // The search with the normal wait finds the row, so the next run starts with a full index.
            Assert.Single(await Search.NodeFulltextSearchAsync(Driver, word, NoFilter, [group], 10, Ct));
        }

        // The index needs more than a second for a write, so the wait ends with the error at its limit.
        var elapsed = Assert.Single(failures);
        Report($"wait statement with a limit of {Limit} ms and rounds of 200 ms directly after a save: TimeoutException after {elapsed} ms");
        Assert.InRange(elapsed, Limit - 50, Limit + 900);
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
    public async Task An_attribute_lookup_tells_two_numbers_above_two_to_the_power_53_apart_also_when_one_has_a_fraction_part()
    {
        var group = NewGroup();
        var node = Entity($"{group}-node", group);
        node.Attributes = new OrderedDictionary<string, object?>
        {
            ["big"] = 9007199254740993L,
            ["bigs"] = new List<object?> { 9007199254740993L },
            ["half"] = 2.5,
            ["whole"] = 3.0,
            ["small"] = 0.001,
            ["smalls"] = new List<object?> { 0.001 },
            ["odd"] = 10000000000000001L,
            ["wide"] = 1.0000000000000002e17,
            ["zero"] = 0.0,
            ["none"] = 0L,
        };
        await Driver.EntityNodeOps.SaveAsync(Driver, node, null, Ct);

        Task<List<EntityNode>> Lookup(string key, object? value) =>
            Graph.NodeGetByAttributeValuesAsync(null, Driver, group, new OrderedDictionary<string, object?> { [key] = value }, cancellationToken: Ct);

        // 9007199254740993 and 9007199254740992.0 are the same 64-bit float and not the same number.
        Assert.Single(await Lookup("big", 9007199254740993L));
        Assert.Empty(await Lookup("big", 9007199254740992L));
        Assert.Empty(await Lookup("big", 9007199254740992.0));
        Assert.Single(await Lookup("bigs", new List<object?> { 9007199254740993L }));
        Assert.Empty(await Lookup("bigs", new List<object?> { 9007199254740992.0 }));

        // A whole number is equal to the same number with a fraction part of zero.
        Assert.Single(await Lookup("whole", 3L));
        Assert.Single(await Lookup("whole", 3.0));
        Assert.Single(await Lookup("half", 2.5));
        Assert.Empty(await Lookup("half", 2L));
        Assert.Empty(await Lookup("half", 2.5000001));

        // The next float after 0.001. A decimal number with 18 places takes the two for one number.
        Assert.Single(await Lookup("small", 0.001));
        Assert.Empty(await Lookup("small", 0.0010000000000000002));
        Assert.Empty(await Lookup("smalls", new List<object?> { 0.0010000000000000002 }));

        // A float with an exponent in its JSON text. 1e16 is the float of 10000000000000001 and not that number.
        Assert.Single(await Lookup("odd", 10000000000000001L));
        Assert.Empty(await Lookup("odd", 1e16));
        Assert.Empty(await Lookup("odd", 10000000000000000L));

        // A float above 2^53 is a whole number. It is equal to that number only, and its JSON text has other digits.
        Assert.Equal(100000000000000016L, (long)1.0000000000000002e17);
        Assert.Single(await Lookup("wide", 1.0000000000000002e17));
        Assert.Single(await Lookup("wide", 100000000000000016L));
        Assert.Empty(await Lookup("wide", 100000000000000020L));
        Assert.Empty(await Lookup("wide", 100000000000000000L));

        // Zero. SQL Server reads a float below the smallest normal float as zero, and it is not zero.
        Assert.Single(await Lookup("zero", -0.0));
        Assert.Single(await Lookup("zero", 0L));
        Assert.Empty(await Lookup("zero", 1e-310));
        Assert.Single(await Lookup("none", 0.0));
        Assert.Empty(await Lookup("none", 1e-310));
        Assert.Empty(await Lookup("none", 5e-324));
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
                    Interlocked.Increment(ref written);
                }
            },
            CancellationToken.None);

        // A driver with no wait. A search with it directly after the wait statement shows what the index holds then.
        var direct = new SqlServerDriver(Fixture.ConnectionString, SqlServerFixture.Dimensions);
        direct.Store.FullTextWaitMilliseconds = 0;

        var times = new List<long>();
        var failed = 0;
        var afterCrawls = 0;
        try
        {
            // The waits start only when the writer runs.
            var ready = Stopwatch.StartNew();
            while (Volatile.Read(ref written) < 500 && ready.ElapsedMilliseconds < 30_000)
            {
                await Task.Delay(50, Ct);
            }

            Assert.True(Volatile.Read(ref written) >= 500, "The writer must run before the first search.");

            for (var i = 0; i < Searches; i++)
            {
                var word = NewWord();
                await Driver.EntityNodeOps.SaveAsync(Driver, Entity($"{readerGroup}-{i}", readerGroup, name: word), null, Ct);
                var watch = Stopwatch.StartNew();
                try
                {
                    // The wait statement of the driver, and one row that says how it ended: 1 at a quiet index, and
                    // 2 after the crawls. The statement itself says it, so no second read of the index state is needed.
                    var rows = await reader.Store.Db.QueryAsync(
                        null, reader.Store.WaitForIndex("entity_node") + "SELECT CAST(@ft_done AS int) AS reason;", [], Ct);
                    afterCrawls += Py.AsLong(rows[0]["reason"]) == 2 ? 1 : 0;

                    // After the wait, the index must hold the row: a search with no wait finds it.
                    var found = await direct.SearchInterface!.NodeFulltextSearchAsync(direct, word, NoFilter, [readerGroup], 10, Ct);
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
            $"full-text wait of one group while another group saved {written} nodes with no pause: {Searches - failed} of {Searches} waits ended and the index held the row, "
            + $"{failed} ended with TimeoutException at the limit of 20 seconds, {afterCrawls} ended after the crawls and not at a quiet index, "
            + $"times in ms {string.Join(", ", times)}");
        Assert.Equal(0, failed);

        // With the first wait rule (a quiet index only), no wait ends after the crawls. If this count is 0, the writer
        // did not keep the index busy, and the test did not reach the rule.
        Assert.True(afterCrawls > 0, "No wait ended after the crawls, so the test did not reach the second wait rule.");
    }
}

namespace Graphiti.SqlServer.Tests;

using System.Diagnostics;
using Graphiti.Core;
using Graphiti.Core.Search;
using Graphiti.PyCompat;
using Microsoft.Data.SqlClient;

/// <summary>
/// One test for each defect that the adversarial review of 2026-11-30 found in the driver (plan 0008).
/// </summary>
[Collection(SqlServerFixtureGroup.Name)]
public sealed class ReviewFindingTests(SqlServerFixture fixture) : SqlServerTest(fixture)
{
    private static readonly SearchFilters NoFilter = new();

    [Fact]
    public async Task A_clear_of_one_group_keeps_a_node_of_another_kind_and_group_with_the_same_uuid()
    {
        var (groupA, groupB) = (NewGroup(), NewGroup());
        var shared = $"{groupA}-shared";
        var (other, mention) = ($"{groupB}-other", $"{groupB}-mention");

        // The entity table and the episode table each have their own key, so one uuid can be in both.
        await Driver.EntityNodeOps.SaveAsync(Driver, Entity(shared, groupA), null, Ct);
        await Driver.EpisodeNodeOps.SaveAsync(Driver, Episode(shared, groupB), null, Ct);
        await Driver.EntityNodeOps.SaveAsync(Driver, Entity(other, groupB), null, Ct);
        await Driver.Store.SaveSimpleEdgesAsync(
            null,
            SqlServerStore.EpisodicEdges,
            [
                new OrderedDictionary<string, object?>
                {
                    ["uuid"] = mention, ["group_id"] = groupB, ["source_node_uuid"] = shared, ["target_node_uuid"] = other, ["created_at"] = Created,
                },
            ],
            Ct);

        await Graph.ClearDataAsync(Driver, [groupA], Ct);

        Assert.Empty(await Graph.NodeGetByGroupIdsAsync(null, Driver, [groupA], cancellationToken: Ct));
        Assert.Equal([shared], (await Graph.EpisodicNodeGetByUuidsAsync(null, Driver, [shared], Ct)).Select(e => e.Uuid));
        Assert.Equal(
            [mention],
            (await Driver.Store.SimpleEdgesByUuidsAsync(SqlServerStore.EpisodicEdges, [mention], Ct)).Select(e => (string?)e["uuid"]));
    }

    [Fact]
    public async Task A_delete_by_uuid_with_a_group_removes_only_a_row_of_that_group()
    {
        var (groupA, groupB) = (NewGroup(), NewGroup());
        var (a, b, edge) = ($"{groupB}-a", $"{groupB}-b", $"{groupB}-edge");
        await Driver.EntityNodeOps.SaveBulkAsync(Driver, [Entity(a, groupB), Entity(b, groupB)], null, cancellationToken: Ct);
        await Driver.EntityEdgeOps.SaveAsync(Driver, Relation(edge, groupB, a, b), null, Ct);

        // The caller names group A, and the rows are in group B.
        await Graph.EdgeDeleteByUuidsAsync(null, Driver, [edge], groupId: groupA, cancellationToken: Ct);
        await Graph.NodeDeleteByUuidsAsync(null, Driver, [a], groupId: groupA, cancellationToken: Ct);
        Assert.Equal([edge], (await Graph.EdgeGetByUuidsAsync(null, Driver, [edge], Ct)).Select(e => e.Uuid));
        Assert.Equal(2, (await Graph.NodeGetByUuidsAsync(null, Driver, [a, b], cancellationToken: Ct)).Count);

        await Graph.EdgeDeleteByUuidsAsync(null, Driver, [edge], groupId: groupB, cancellationToken: Ct);
        await Graph.NodeDeleteByUuidsAsync(null, Driver, [a], groupId: groupB, cancellationToken: Ct);
        Assert.Empty(await Graph.EdgeGetByUuidsAsync(null, Driver, [edge], Ct));
        Assert.Equal([b], (await Graph.NodeGetByUuidsAsync(null, Driver, [a, b], cancellationToken: Ct)).Select(n => n.Uuid));
    }

    [Fact]
    public async Task A_bulk_save_with_one_uuid_two_times_adds_the_labels_and_keeps_the_last_edge_with_both_end_nodes()
    {
        var group = NewGroup();
        var (node, target, edge) = ($"{group}-node", $"{group}-target", $"{group}-edge");

        // Neo4j runs the rows one after the other: the second row replaces the values, and SET n:Label adds its label.
        await Driver.EntityNodeOps.SaveBulkAsync(
            Driver,
            [Entity(node, group, name: "first", labels: ["Person"]), Entity(node, group, name: "second", labels: ["Company"]), Entity(target, group)],
            null,
            cancellationToken: Ct);
        var stored = Assert.Single(await Graph.NodeGetByUuidsAsync(null, Driver, [node], cancellationToken: Ct));
        Assert.Equal("second", stored.Name);
        Assert.Equal(["Company", "Entity", "Person"], stored.Labels.Order(StringComparer.Ordinal));

        // The second row of the edge has no stored target node. Neo4j matches no node for it and keeps the first row.
        await Driver.EntityEdgeOps.SaveBulkAsync(
            Driver,
            [Relation(edge, group, node, target, fact: "kept"), Relation(edge, group, node, $"{group}-missing", fact: "left out")],
            null,
            cancellationToken: Ct);
        var storedEdge = Assert.Single(await Graph.EdgeGetByUuidsAsync(null, Driver, [edge], Ct));
        Assert.Equal("kept", storedEdge.Fact);
        Assert.Equal(target, storedEdge.TargetNodeUuid);
    }

    [Fact]
    public async Task An_attribute_with_no_value_is_not_stored_and_a_lookup_compares_whole_numbers_and_lists_exactly()
    {
        var group = NewGroup();
        var uuid = $"{group}-node";
        var node = Entity(uuid, group);
        node.Attributes = new OrderedDictionary<string, object?>
        {
            ["external_id"] = 9007199254740993L,
            ["ratio"] = 2.5,
            ["tags"] = new List<object?> { "a", "b" },
            ["optional"] = null,
        };
        await Driver.EntityNodeOps.SaveAsync(Driver, node, null, Ct);

        var stored = Assert.Single(await Graph.NodeGetByUuidsAsync(null, Driver, [uuid], cancellationToken: Ct));
        Assert.Equal(["external_id", "ratio", "tags"], stored.Attributes.Keys);
        Assert.Equal(9007199254740993L, stored.Attributes["external_id"]);

        Task<List<EntityNode>> Lookup(string key, object? value) =>
            Graph.NodeGetByAttributeValuesAsync(null, Driver, group, new OrderedDictionary<string, object?> { [key] = value }, cancellationToken: Ct);

        // The two numbers are equal as 64-bit floats and differ as whole numbers.
        Assert.Empty(await Lookup("external_id", 9007199254740992L));
        Assert.Single(await Lookup("external_id", 9007199254740993L));
        Assert.Single(await Lookup("ratio", 2.5));
        Assert.Single(await Lookup("tags", new List<object?> { "a", "b" }));
        Assert.Empty(await Lookup("tags", new List<object?> { "b", "a" }));
        Assert.Empty(await Lookup("optional", null));
    }

    [Fact]
    public async Task A_write_with_a_time_limit_ends_a_statement_that_waits_for_a_lock()
    {
        var group = NewGroup();
        var uuid = $"{group}-locked";
        await Driver.EntityNodeOps.SaveAsync(Driver, Entity(uuid, group), null, Ct);

        // Another connection changes the row and does not commit, so it holds the lock of the row.
        await using var holder = new SqlConnection(Fixture.ConnectionString);
        await holder.OpenAsync(Ct);
        await using var hold = (SqlTransaction)await holder.BeginTransactionAsync(Ct);
        await using (var command = holder.CreateCommand())
        {
            command.Transaction = hold;
            command.CommandText = "UPDATE graphiti.entity_node SET summary = N'held' WHERE uuid = @uuid";
            command.Parameters.Add(new SqlParameter("@uuid", System.Data.SqlDbType.NVarChar, 255) { Value = uuid });
            Assert.Equal(1, await command.ExecuteNonQueryAsync(Ct));
        }

        await using var session = Driver.Session();
        var watch = Stopwatch.StartNew();
        await Assert.ThrowsAsync<TimeoutException>(() => session.ExecuteWriteAsync(
            tx => Driver.EntityNodeOps.SaveAsync(Driver, Entity(uuid, group, name: "late"), tx, Ct), 1.0, Ct));
        watch.Stop();
        Report($"write with a limit of 1 second on a locked row: TimeoutException after {watch.ElapsedMilliseconds} ms");

        // The default time limit of a command is 30 seconds. The limit of the write function ended the statement.
        Assert.InRange(watch.ElapsedMilliseconds, 900, 10_000);

        await hold.RollbackAsync(Ct);
        var stored = Assert.Single(await Graph.NodeGetByUuidsAsync(null, Driver, [uuid], cancellationToken: Ct));
        Assert.Equal(uuid, stored.Name);

        await Assert.ThrowsAsync<ArgumentException>(() => session.ExecuteWriteAsync(_ => Task.CompletedTask, -1.0, Ct));
        await Assert.ThrowsAsync<ArgumentException>(() => session.ExecuteWriteAsync(_ => Task.CompletedTask, double.NaN, Ct));
    }

    [Fact]
    public async Task A_search_fails_when_the_wait_ends_before_the_index_holds_the_write()
    {
        const int Runs = 10;
        var group = NewGroup();

        // A driver of its own, so that the short wait holds for this test only.
        var impatient = new SqlServerDriver(Fixture.ConnectionString, SqlServerFixture.Dimensions);
        impatient.Store.FullTextWaitMilliseconds = 40;
        var noWait = new SqlServerDriver(Fixture.ConnectionString, SqlServerFixture.Dimensions);
        noWait.Store.FullTextWaitMilliseconds = 0;

        var failed = 0;
        for (var i = 0; i < Runs; i++)
        {
            var word = NewWord();
            await Driver.EntityNodeOps.SaveAsync(Driver, Entity($"{group}-{i}", group, name: word), null, Ct);

            // With no wait, the search reads the index as it is, and it does not fail.
            await noWait.SearchInterface!.NodeFulltextSearchAsync(noWait, word, NoFilter, [group], 10, Ct);

            try
            {
                var found = await impatient.SearchInterface!.NodeFulltextSearchAsync(impatient, word, NoFilter, [group], 10, Ct);

                // The index held the write in time. Then the result must have the row.
                Assert.Equal([$"{group}-{i}"], found.Select(n => n.Uuid));
            }
            catch (TimeoutException)
            {
                failed++;
            }

            // The search with the normal wait finds the row, so the next run starts with a full index.
            Assert.Single(await Search.NodeFulltextSearchAsync(Driver, word, NoFilter, [group], 10, Ct));
        }

        Report($"full-text search with a wait limit of 40 ms directly after a save: TimeoutException in {failed} of {Runs} runs, the row in each other run");
        Assert.True(failed > 0, "The index needs about 3 seconds for a write, so a wait of 40 ms must end with an error in some runs.");
    }
}

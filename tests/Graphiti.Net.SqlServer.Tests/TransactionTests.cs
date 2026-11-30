namespace Graphiti.SqlServer.Tests;

using System.Diagnostics;
using System.Globalization;
using Graphiti.Core;
using Microsoft.Data.SqlClient;

[Collection(SqlServerFixtureGroup.Name)]
public sealed class TransactionTests(SqlServerFixture fixture) : SqlServerTest(fixture)
{
    [Fact]
    public async Task A_failed_statement_in_a_transaction_leaves_no_row_of_that_transaction()
    {
        var group = NewGroup();
        var (kept, lost, lostEpisode, bad) = ($"{group}-kept", $"{group}-lost", $"{group}-lost-episode", $"{group}-bad");

        // A transaction that ends with no error stores its rows.
        await Driver.TransactionAsync(tx => Driver.EntityNodeOps.SaveAsync(Driver, Entity(kept, group), tx, Ct), Ct);
        Assert.Equal(kept, (await Graph.NodeGetByUuidAsync(null, Driver, kept, Ct)).Uuid);

        // The third statement fails in the server: a vector of 3 numbers does not fit the column.
        await Assert.ThrowsAsync<SqlException>(() => Driver.TransactionAsync(
            async tx =>
            {
                await Driver.EntityNodeOps.SaveAsync(Driver, Entity(lost, group), tx, Ct);
                await Driver.EpisodeNodeOps.SaveAsync(Driver, Episode(lostEpisode, group), tx, Ct);
                await Driver.EntityNodeOps.SaveAsync(Driver, Entity(bad, group, embedding: [1, 2, 3]), tx, Ct);
            },
            Ct));

        Assert.Equal([kept], (await Graph.NodeGetByGroupIdsAsync(null, Driver, [group], cancellationToken: Ct)).Select(n => n.Uuid));
        Assert.Empty(await Graph.EpisodicNodeGetByGroupIdsAsync(null, Driver, [group], cancellationToken: Ct));

        // The same rule for the write function of a session, and for an error of the caller.
        await using var session = Driver.Session();
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.ExecuteWriteAsync(
            async tx =>
            {
                await Driver.EntityNodeOps.SaveAsync(Driver, Entity(lost, group), tx, Ct);
                throw new InvalidOperationException("the caller stops the transaction");
            },
            Ct));
        Assert.Equal([kept], (await Graph.NodeGetByGroupIdsAsync(null, Driver, [group], cancellationToken: Ct)).Select(n => n.Uuid));
    }

    [Fact]
    public async Task A_bulk_save_of_1000_entity_nodes_and_1000_entity_edges_in_one_transaction_stores_each_row()
    {
        const int Count = 1000;
        var group = NewGroup();
        var nodes = Enumerable.Range(0, Count)
            .Select(i => Entity(Id(group, "n", i), group, name: "node " + i, embedding: Embedding(i), labels: ["Person"]))
            .ToList();
        var edges = Enumerable.Range(0, Count)
            .Select(i => Relation(Id(group, "e", i), group, Id(group, "n", i), Id(group, "n", (i + 1) % Count), "NEXT", "fact " + i, Embedding(i)))
            .ToList();

        var watch = Stopwatch.StartNew();
        await Driver.TransactionAsync(
            async tx =>
            {
                await Driver.EntityNodeOps.SaveBulkAsync(Driver, nodes, tx, cancellationToken: Ct);
                await Driver.EntityEdgeOps.SaveBulkAsync(Driver, edges, tx, cancellationToken: Ct);
            },
            Ct);
        Report($"bulk save: {Count} entity nodes and {Count} entity edges with vectors of {SqlServerFixture.Dimensions} numbers in one transaction took {watch.ElapsedMilliseconds} ms");

        var readNodes = await Graph.NodeGetByGroupIdsAsync(null, Driver, [group], cancellationToken: Ct);
        var readEdges = await Graph.EdgeGetByGroupIdsAsync(null, Driver, [group], cancellationToken: Ct);
        Assert.Equal(Count, readNodes.Count);
        Assert.Equal(Count, readEdges.Count);
        Assert.Equal(nodes.Select(n => n.Uuid).Order(StringComparer.Ordinal), readNodes.Select(n => n.Uuid).Order(StringComparer.Ordinal));
        Assert.Equal(edges.Select(e => e.Uuid).Order(StringComparer.Ordinal), readEdges.Select(e => e.Uuid).Order(StringComparer.Ordinal));

        var last = await Graph.EdgeGetByUuidAsync(null, Driver, Id(group, "e", Count - 1), Ct);
        Assert.Equal((Id(group, "n", Count - 1), Id(group, "n", 0), "fact 999"), (last.SourceNodeUuid, last.TargetNodeUuid, last.Fact));
        await Graph.EdgeLoadEmbeddingsAsync(last, Driver, Ct);
        Assert.All(last.FactEmbedding!.Zip(Embedding(Count - 1)), pair => Assert.Equal(pair.Second, pair.First, 1e-6));
        var embeddings = await Graph.NodeLoadEmbeddingsBulkAsync(Driver, readNodes, cancellationToken: Ct);
        Assert.Equal(Count, embeddings.Count);
    }

    private static string Id(string group, string kind, int i) => $"{group}-{kind}-{i.ToString("D4", CultureInfo.InvariantCulture)}";

    private static List<double> Embedding(int seed) =>
        Enumerable.Range(0, SqlServerFixture.Dimensions).Select(i => Math.Cos((seed * 31) + i) * 0.5).ToList();
}

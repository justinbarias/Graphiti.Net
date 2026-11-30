namespace Graphiti.SqlServer.Tests;

using Graphiti.Core;
using Graphiti.PyCompat;

[Collection(SqlServerFixtureGroup.Name)]
public sealed class RoundTripTests(SqlServerFixture fixture) : SqlServerTest(fixture)
{
    private const string Text = "Zoë Müller 北京 مرحبا 🚀👩‍🚀";

    [Fact]
    public async Task A_round_trip_keeps_dates_attributes_text_labels_and_an_embedding()
    {
        var group = NewGroup();

        // A clock value with 7 decimal places and an offset. The date type of the port holds microseconds, so the
        // model keeps 6 decimal places: the last digit (7 ticks of 100 ns) is cut before the driver sees the value.
        var clock = new DateTimeOffset(2024, 2, 29, 23, 59, 58, TimeSpan.FromMinutes(330)).AddTicks(1234567);
        var createdAt = PyDateTime.FromDateTimeOffset(clock);
        Assert.Equal("2024-02-29T23:59:58.123456+05:30", createdAt.IsoFormat());

        var embedding = Enumerable.Range(0, SqlServerFixture.Dimensions).Select(i => Math.Sin(i + 1) * 0.9).ToList();
        var node = new EntityNode
        {
            Uuid = $"{group}-node",
            Name = Text,
            GroupId = group,
            CreatedAt = createdAt,
            Labels = ["Person", "Employee"],
            Summary = "summary " + Text,
            NameEmbedding = embedding,
            Attributes = new OrderedDictionary<string, object?>
            {
                ["text"] = Text,
                ["count"] = 42L,
                ["height"] = 30.0,
                ["ratio"] = 0.1,
                ["active"] = true,
                ["nested"] = new List<object?> { 1L, "two", new List<object?> { 3.5, false, Text } },
            },
        };
        await Graph.NodeSaveAsync(node, Driver, Ct);

        var read = await Graph.NodeGetByUuidAsync(null, Driver, node.Uuid, Ct);
        Assert.Equal("2024-02-29T23:59:58.123456+05:30", read.CreatedAt.IsoFormat());
        Assert.Equal(clock.AddTicks(-7), read.CreatedAt.ToDateTimeOffset());
        Assert.Equal(TimeSpan.FromMinutes(330), read.CreatedAt.ToDateTimeOffset().Offset);
        Assert.Equal((Text, "summary " + Text), (read.Name, read.Summary));
        Assert.Equal(["Employee", "Entity", "Person"], read.Labels.Order(StringComparer.Ordinal));

        Assert.Equal(["active", "count", "height", "nested", "ratio", "text"], read.Attributes.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(Text, Assert.IsType<string>(read.Attributes["text"]));
        Assert.Equal(42L, Assert.IsType<long>(read.Attributes["count"]));
        Assert.Equal(30.0, Assert.IsType<double>(read.Attributes["height"]));
        Assert.Equal(0.1, Assert.IsType<double>(read.Attributes["ratio"]));
        Assert.True(Assert.IsType<bool>(read.Attributes["active"]));
        var nested = Assert.IsType<List<object?>>(read.Attributes["nested"]);
        Assert.Equal(1L, Assert.IsType<long>(nested[0]));
        Assert.Equal("two", nested[1]);
        var inner = Assert.IsType<List<object?>>(nested[2]);
        Assert.Equal(3.5, Assert.IsType<double>(inner[0]));
        Assert.False(Assert.IsType<bool>(inner[1]));
        Assert.Equal(Text, inner[2]);

        // A read by uuid has no embedding. The load call reads it.
        Assert.Null(read.NameEmbedding);
        await Graph.NodeLoadEmbeddingsAsync(read, Driver, Ct);
        Assert.Equal(SqlServerFixture.Dimensions, read.NameEmbedding!.Count);
        Assert.All(read.NameEmbedding.Zip(embedding), pair => Assert.Equal(pair.Second, pair.First, 1e-6));

        // The same text and the same kind of date in the content of an episode.
        var episode = Episode($"{group}-episode", group, "content " + Text);
        episode.Name = Text;
        episode.SourceDescription = "source " + Text;
        episode.ValidAt = At("2023-12-31T16:00:00.000001-08:00");
        episode.EntityEdges = [$"{group}-edge"];
        await Graph.EpisodicNodeSaveAsync(episode, Driver, Ct);
        var readEpisode = await Graph.EpisodicNodeGetByUuidAsync(null, Driver, episode.Uuid, Ct);
        Assert.Equal((Text, "content " + Text, "source " + Text), (readEpisode.Name, readEpisode.Content, readEpisode.SourceDescription));
        Assert.Equal("2023-12-31T16:00:00.000001-08:00", readEpisode.ValidAt.IsoFormat());
        Assert.Equal([$"{group}-edge"], readEpisode.EntityEdges);

        // The attributes, the dates, and the embedding of an entity edge.
        await Graph.NodeSaveAsync(Entity($"{group}-other", group), Driver, Ct);
        var edge = Relation($"{group}-edge", group, node.Uuid, $"{group}-other", "KNOWS", "fact " + Text, embedding);
        edge.CreatedAt = createdAt;
        edge.ValidAt = At("2020-01-01T00:00:00+00:00");
        edge.InvalidAt = At("2021-06-15T12:30:00.500000-03:00");
        edge.ExpiredAt = At("2022-01-01T00:00:00+09:00");
        edge.ReferenceTime = At("2019-01-01T00:00:00+00:00");
        edge.Attributes = new OrderedDictionary<string, object?> { ["since"] = 2020L, ["weight"] = 30.0, ["note"] = Text };
        await Graph.EdgeSaveAsync(edge, Driver, Ct);
        var readEdge = await Graph.EdgeGetByUuidAsync(null, Driver, edge.Uuid, Ct);
        Assert.Equal(("KNOWS", "fact " + Text), (readEdge.Name, readEdge.Fact));
        Assert.Equal("2024-02-29T23:59:58.123456+05:30", readEdge.CreatedAt.IsoFormat());
        Assert.Equal("2020-01-01T00:00:00+00:00", readEdge.ValidAt?.IsoFormat());
        Assert.Equal("2021-06-15T12:30:00.500000-03:00", readEdge.InvalidAt?.IsoFormat());
        Assert.Equal("2022-01-01T00:00:00+09:00", readEdge.ExpiredAt?.IsoFormat());
        Assert.Equal("2019-01-01T00:00:00+00:00", readEdge.ReferenceTime?.IsoFormat());
        Assert.Equal(2020L, Assert.IsType<long>(readEdge.Attributes["since"]));
        Assert.Equal(30.0, Assert.IsType<double>(readEdge.Attributes["weight"]));
        Assert.Equal(Text, readEdge.Attributes["note"]);
        await Graph.EdgeLoadEmbeddingsAsync(readEdge, Driver, Ct);
        Assert.All(readEdge.FactEmbedding!.Zip(embedding), pair => Assert.Equal(pair.Second, pair.First, 1e-6));
    }

    [Fact]
    public async Task A_second_save_of_an_entity_node_keeps_the_old_labels_and_adds_the_new_ones()
    {
        var group = NewGroup();
        var uuid = $"{group}-node";
        await Graph.NodeSaveAsync(Entity(uuid, group, name: "first", labels: ["Person"]), Driver, Ct);
        await Graph.NodeSaveAsync(Entity(uuid, group, name: "second", labels: ["Company", "Person"]), Driver, Ct);

        var read = await Graph.NodeGetByUuidAsync(null, Driver, uuid, Ct);
        Assert.Equal("second", read.Name);
        Assert.Equal(["Company", "Entity", "Person"], read.Labels.Order(StringComparer.Ordinal));

        await Graph.NodeSaveAsync(Entity(uuid, group, name: "third"), Driver, Ct);
        read = await Graph.NodeGetByUuidAsync(null, Driver, uuid, Ct);
        Assert.Equal(["Company", "Entity", "Person"], read.Labels.Order(StringComparer.Ordinal));
        Assert.Single(await Graph.NodeGetByGroupIdsAsync(null, Driver, [group], cancellationToken: Ct));
    }

    [Fact]
    public async Task An_edge_with_a_missing_end_node_is_not_stored_and_a_node_delete_removes_its_edges()
    {
        var group = NewGroup();
        var (a, b, episode) = ($"{group}-a", $"{group}-b", $"{group}-episode");
        await Graph.NodeSaveAsync(Entity(a, group), Driver, Ct);
        await Graph.NodeSaveAsync(Entity(b, group), Driver, Ct);
        await Graph.EpisodicNodeSaveAsync(Episode(episode, group), Driver, Ct);

        // An end node that is not stored: no error, and no edge.
        await Graph.EdgeSaveAsync(Relation($"{group}-no-target", group, a, $"{group}-missing"), Driver, Ct);
        await Graph.EdgeSaveAsync(Relation($"{group}-no-source", group, $"{group}-missing", b), Driver, Ct);
        await Graph.EpisodicEdgeSaveAsync(
            new EpisodicEdge { Uuid = $"{group}-no-entity", GroupId = group, SourceNodeUuid = episode, TargetNodeUuid = $"{group}-missing", CreatedAt = Created },
            Driver,
            Ct);
        await Assert.ThrowsAsync<EdgeNotFoundException>(() => Graph.EdgeGetByUuidAsync(null, Driver, $"{group}-no-target", Ct));
        await Assert.ThrowsAsync<EdgeNotFoundException>(() => Graph.EdgeGetByUuidAsync(null, Driver, $"{group}-no-source", Ct));
        await Assert.ThrowsAsync<EdgeNotFoundException>(() => Graph.EpisodicEdgeGetByUuidAsync(null, Driver, $"{group}-no-entity", Ct));

        // Edges at the node a, in each direction and of two kinds.
        await Graph.EdgeSaveAsync(Relation($"{group}-ab", group, a, b), Driver, Ct);
        await Graph.EdgeSaveAsync(Relation($"{group}-ba", group, b, a), Driver, Ct);
        await Graph.EdgeSaveAsync(Relation($"{group}-bb", group, b, b), Driver, Ct);
        await Graph.EpisodicEdgeSaveAsync(
            new EpisodicEdge { Uuid = $"{group}-mentions-a", GroupId = group, SourceNodeUuid = episode, TargetNodeUuid = a, CreatedAt = Created },
            Driver,
            Ct);
        await Graph.EpisodicEdgeSaveAsync(
            new EpisodicEdge { Uuid = $"{group}-mentions-b", GroupId = group, SourceNodeUuid = episode, TargetNodeUuid = b, CreatedAt = Created },
            Driver,
            Ct);
        Assert.Equal(3, (await Graph.EdgeGetByGroupIdsAsync(null, Driver, [group], cancellationToken: Ct)).Count);

        await Graph.NodeDeleteAsync(await Graph.NodeGetByUuidAsync(null, Driver, a, Ct), Driver, Ct);

        Assert.Equal([$"{group}-bb"], (await Graph.EdgeGetByGroupIdsAsync(null, Driver, [group], cancellationToken: Ct)).Select(e => e.Uuid));
        Assert.Equal(
            [$"{group}-mentions-b"],
            (await Graph.EpisodicEdgeGetByGroupIdsAsync(null, Driver, [group], cancellationToken: Ct)).Select(e => e.Uuid));
        Assert.Equal([b], (await Graph.NodeGetByGroupIdsAsync(null, Driver, [group], cancellationToken: Ct)).Select(n => n.Uuid));
        Assert.Equal(episode, (await Graph.EpisodicNodeGetByUuidAsync(null, Driver, episode, Ct)).Uuid);
    }
}

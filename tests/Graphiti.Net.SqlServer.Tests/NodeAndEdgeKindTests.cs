namespace Graphiti.SqlServer.Tests;

using Graphiti.Core;

/// <summary>
/// For each of the nine kinds of node and edge: save, read by uuid, read by uuids, read by group ids with a limit and
/// a cursor (the order is uuid descending), delete, and the error of a read with a uuid that is not stored.
/// </summary>
[Collection(SqlServerFixtureGroup.Name)]
public sealed class NodeAndEdgeKindTests(SqlServerFixture fixture) : SqlServerTest(fixture)
{
    [Fact]
    public async Task Entity_nodes_save_read_page_and_delete()
    {
        var group = NewGroup();
        var uuids = Uuids(group);
        foreach (var uuid in uuids)
        {
            await Graph.NodeSaveAsync(Entity(uuid, group, name: "name of " + uuid), Driver, Ct);
        }

        var one = await Graph.NodeGetByUuidAsync(null, Driver, uuids[0], Ct);
        Assert.Equal((uuids[0], "name of " + uuids[0], group), (one.Uuid, one.Name, one.GroupId));

        var some = await Graph.NodeGetByUuidsAsync(null, Driver, [uuids[0], uuids[2], group + "-missing"], cancellationToken: Ct);
        Assert.Equal([uuids[0], uuids[2]], some.Select(n => n.Uuid).Order(StringComparer.Ordinal));
        Assert.Empty(await Graph.NodeGetByUuidsAsync(null, Driver, uuids, "t_another_group", Ct));

        var first = await Graph.NodeGetByGroupIdsAsync(null, Driver, [group], 2, null, Ct);
        Assert.Equal([uuids[2], uuids[1]], first.Select(n => n.Uuid));
        var second = await Graph.NodeGetByGroupIdsAsync(null, Driver, [group], 2, uuids[1], Ct);
        Assert.Equal([uuids[0]], second.Select(n => n.Uuid));

        await Graph.NodeDeleteAsync(one, Driver, Ct);
        var missing = await Assert.ThrowsAsync<NodeNotFoundException>(() => Graph.NodeGetByUuidAsync(null, Driver, uuids[0], Ct));
        Assert.Contains(uuids[0], missing.Message, StringComparison.Ordinal);
        Assert.Equal([uuids[2], uuids[1]], (await Graph.NodeGetByGroupIdsAsync(null, Driver, [group], cancellationToken: Ct)).Select(n => n.Uuid));
    }

    [Fact]
    public async Task Episodic_nodes_save_read_page_and_delete()
    {
        var group = NewGroup();
        var uuids = Uuids(group);
        foreach (var uuid in uuids)
        {
            await Graph.EpisodicNodeSaveAsync(Episode(uuid, group, "content of " + uuid), Driver, Ct);
        }

        var one = await Graph.EpisodicNodeGetByUuidAsync(null, Driver, uuids[0], Ct);
        Assert.Equal((uuids[0], "content of " + uuids[0], group), (one.Uuid, one.Content, one.GroupId));
        Assert.Equal((EpisodeType.Message, "chat"), (one.Source, one.SourceDescription));

        var some = await Graph.EpisodicNodeGetByUuidsAsync(null, Driver, [uuids[0], uuids[2], group + "-missing"], Ct);
        Assert.Equal([uuids[0], uuids[2]], some.Select(n => n.Uuid).Order(StringComparer.Ordinal));

        var first = await Graph.EpisodicNodeGetByGroupIdsAsync(null, Driver, [group], 2, null, Ct);
        Assert.Equal([uuids[2], uuids[1]], first.Select(n => n.Uuid));
        var second = await Graph.EpisodicNodeGetByGroupIdsAsync(null, Driver, [group], 2, uuids[1], Ct);
        Assert.Equal([uuids[0]], second.Select(n => n.Uuid));

        await Graph.EpisodicNodeDeleteAsync(one, Driver, Ct);
        await Assert.ThrowsAsync<NodeNotFoundException>(() => Graph.EpisodicNodeGetByUuidAsync(null, Driver, uuids[0], Ct));
        Assert.Equal(2, (await Graph.EpisodicNodeGetByGroupIdsAsync(null, Driver, [group], cancellationToken: Ct)).Count);
    }

    [Fact]
    public async Task Community_nodes_save_read_page_and_delete()
    {
        var group = NewGroup();
        var uuids = Uuids(group);
        foreach (var uuid in uuids)
        {
            var community = Community(uuid, group, name: "name of " + uuid);
            community.Summary = "summary of " + uuid;
            await Graph.CommunityNodeSaveAsync(community, Driver, Ct);
        }

        var one = await Graph.CommunityNodeGetByUuidAsync(null, Driver, uuids[0], Ct);
        Assert.Equal((uuids[0], "name of " + uuids[0], "summary of " + uuids[0], group), (one.Uuid, one.Name, one.Summary, one.GroupId));

        var some = await Graph.CommunityNodeGetByUuidsAsync(null, Driver, [uuids[0], uuids[2], group + "-missing"], Ct);
        Assert.Equal([uuids[0], uuids[2]], some.Select(n => n.Uuid).Order(StringComparer.Ordinal));

        var first = await Graph.CommunityNodeGetByGroupIdsAsync(null, Driver, [group], 2, null, Ct);
        Assert.Equal([uuids[2], uuids[1]], first.Select(n => n.Uuid));
        var second = await Graph.CommunityNodeGetByGroupIdsAsync(null, Driver, [group], 2, uuids[1], Ct);
        Assert.Equal([uuids[0]], second.Select(n => n.Uuid));

        await Graph.CommunityNodeDeleteAsync(one, Driver, Ct);
        await Assert.ThrowsAsync<NodeNotFoundException>(() => Graph.CommunityNodeGetByUuidAsync(null, Driver, uuids[0], Ct));
        Assert.Equal(2, (await Graph.CommunityNodeGetByGroupIdsAsync(null, Driver, [group], cancellationToken: Ct)).Count);
    }

    [Fact]
    public async Task Saga_nodes_save_read_page_and_delete()
    {
        var group = NewGroup();
        var uuids = Uuids(group);
        foreach (var uuid in uuids)
        {
            var saga = Saga(uuid, group);
            saga.Summary = "summary of " + uuid;
            saga.FirstEpisodeUuid = uuid + "-first";
            saga.LastEpisodeUuid = uuid + "-last";
            saga.LastSummarizedAt = At("2024-04-05T06:07:08.000009+02:00");
            await Graph.SagaNodeSaveAsync(saga, Driver, Ct);
        }

        var one = await Graph.SagaNodeGetByUuidAsync(null, Driver, uuids[0], Ct);
        Assert.Equal((uuids[0], uuids[0], "summary of " + uuids[0], group), (one.Uuid, one.Name, one.Summary, one.GroupId));
        Assert.Equal((uuids[0] + "-first", uuids[0] + "-last"), (one.FirstEpisodeUuid, one.LastEpisodeUuid));
        Assert.Equal("2024-04-05T06:07:08.000009+02:00", one.LastSummarizedAt?.IsoFormat());

        var some = await Graph.SagaNodeGetByUuidsAsync(null, Driver, [uuids[0], uuids[2], group + "-missing"], Ct);
        Assert.Equal([uuids[0], uuids[2]], some.Select(n => n.Uuid).Order(StringComparer.Ordinal));

        var first = await Graph.SagaNodeGetByGroupIdsAsync(null, Driver, [group], 2, null, Ct);
        Assert.Equal([uuids[2], uuids[1]], first.Select(n => n.Uuid));
        var second = await Graph.SagaNodeGetByGroupIdsAsync(null, Driver, [group], 2, uuids[1], Ct);
        Assert.Equal([uuids[0]], second.Select(n => n.Uuid));

        await Graph.SagaNodeDeleteAsync(one, Driver, Ct);
        await Assert.ThrowsAsync<NodeNotFoundException>(() => Graph.SagaNodeGetByUuidAsync(null, Driver, uuids[0], Ct));
        Assert.Equal(2, (await Graph.SagaNodeGetByGroupIdsAsync(null, Driver, [group], cancellationToken: Ct)).Count);
    }

    [Fact]
    public async Task Entity_edges_save_read_page_and_delete()
    {
        var group = NewGroup();
        var (source, target) = ($"{group}-source", $"{group}-target");
        await Graph.NodeSaveAsync(Entity(source, group), Driver, Ct);
        await Graph.NodeSaveAsync(Entity(target, group), Driver, Ct);
        var uuids = Uuids(group);
        foreach (var uuid in uuids)
        {
            var edge = Relation(uuid, group, source, target, "WORKS_AT", "fact of " + uuid);
            edge.Episodes = [uuid + "-episode"];
            edge.ValidAt = At("2024-01-02T03:04:05+00:00");
            await Graph.EdgeSaveAsync(edge, Driver, Ct);
        }

        var one = await Graph.EdgeGetByUuidAsync(null, Driver, uuids[0], Ct);
        Assert.Equal((uuids[0], group, source, target), (one.Uuid, one.GroupId, one.SourceNodeUuid, one.TargetNodeUuid));
        Assert.Equal(("WORKS_AT", "fact of " + uuids[0]), (one.Name, one.Fact));
        Assert.Equal([uuids[0] + "-episode"], one.Episodes);
        Assert.Equal("2024-01-02T03:04:05+00:00", one.ValidAt?.IsoFormat());
        Assert.Null(one.InvalidAt);

        var some = await Graph.EdgeGetByUuidsAsync(null, Driver, [uuids[0], uuids[2], group + "-missing"], Ct);
        Assert.Equal([uuids[0], uuids[2]], some.Select(e => e.Uuid).Order(StringComparer.Ordinal));

        var first = await Graph.EdgeGetByGroupIdsAsync(null, Driver, [group], 2, null, Ct);
        Assert.Equal([uuids[2], uuids[1]], first.Select(e => e.Uuid));
        var second = await Graph.EdgeGetByGroupIdsAsync(null, Driver, [group], 2, uuids[1], Ct);
        Assert.Equal([uuids[0]], second.Select(e => e.Uuid));

        await Graph.EdgeDeleteAsync(one, Driver, Ct);
        var missing = await Assert.ThrowsAsync<EdgeNotFoundException>(() => Graph.EdgeGetByUuidAsync(null, Driver, uuids[0], Ct));
        Assert.Contains(uuids[0], missing.Message, StringComparison.Ordinal);
        Assert.Equal(2, (await Graph.EdgeGetByGroupIdsAsync(null, Driver, [group], cancellationToken: Ct)).Count);

        // A group with no edge is an error of its own, as upstream has it.
        await Assert.ThrowsAsync<GroupsEdgesNotFoundException>(() => Graph.EdgeGetByGroupIdsAsync(null, Driver, [NewGroup()], cancellationToken: Ct));
    }

    [Fact]
    public async Task Episodic_edges_save_read_page_and_delete()
    {
        var group = NewGroup();
        var (source, target) = ($"{group}-episode", $"{group}-entity");
        await Graph.EpisodicNodeSaveAsync(Episode(source, group), Driver, Ct);
        await Graph.NodeSaveAsync(Entity(target, group), Driver, Ct);
        var uuids = Uuids(group);
        foreach (var uuid in uuids)
        {
            await Graph.EpisodicEdgeSaveAsync(new EpisodicEdge { Uuid = uuid, GroupId = group, SourceNodeUuid = source, TargetNodeUuid = target, CreatedAt = EdgeCreated }, Driver, Ct);
        }

        var one = await Graph.EpisodicEdgeGetByUuidAsync(null, Driver, uuids[0], Ct);
        AssertEdge(one, uuids[0], group, source, target);

        var some = await Graph.EpisodicEdgeGetByUuidsAsync(null, Driver, [uuids[0], uuids[2], group + "-missing"], Ct);
        Assert.Equal([uuids[0], uuids[2]], some.Select(e => e.Uuid).Order(StringComparer.Ordinal));

        var first = await Graph.EpisodicEdgeGetByGroupIdsAsync(null, Driver, [group], 2, null, Ct);
        Assert.Equal([uuids[2], uuids[1]], first.Select(e => e.Uuid));
        var second = await Graph.EpisodicEdgeGetByGroupIdsAsync(null, Driver, [group], 2, uuids[1], Ct);
        Assert.Equal([uuids[0]], second.Select(e => e.Uuid));

        await Graph.EpisodicEdgeDeleteAsync(one, Driver, Ct);
        await Assert.ThrowsAsync<EdgeNotFoundException>(() => Graph.EpisodicEdgeGetByUuidAsync(null, Driver, uuids[0], Ct));
        await Assert.ThrowsAsync<EdgeNotFoundException>(() => Graph.EpisodicEdgeGetByUuidsAsync(null, Driver, [uuids[0]], Ct));
        Assert.Equal(2, (await Graph.EpisodicEdgeGetByGroupIdsAsync(null, Driver, [group], cancellationToken: Ct)).Count);
    }

    [Fact]
    public async Task Community_edges_save_read_page_and_delete()
    {
        var group = NewGroup();
        var (source, target) = ($"{group}-community", $"{group}-entity");
        await Graph.CommunityNodeSaveAsync(Community(source, group), Driver, Ct);
        await Graph.NodeSaveAsync(Entity(target, group), Driver, Ct);
        var uuids = Uuids(group);
        foreach (var uuid in uuids)
        {
            await Graph.CommunityEdgeSaveAsync(new CommunityEdge { Uuid = uuid, GroupId = group, SourceNodeUuid = source, TargetNodeUuid = target, CreatedAt = EdgeCreated }, Driver, Ct);
        }

        var one = await Graph.CommunityEdgeGetByUuidAsync(null, Driver, uuids[0], Ct);
        AssertEdge(one, uuids[0], group, source, target);

        var some = await Graph.CommunityEdgeGetByUuidsAsync(null, Driver, [uuids[0], uuids[2], group + "-missing"], Ct);
        Assert.Equal([uuids[0], uuids[2]], some.Select(e => e.Uuid).Order(StringComparer.Ordinal));

        var first = await Graph.CommunityEdgeGetByGroupIdsAsync(null, Driver, [group], 2, null, Ct);
        Assert.Equal([uuids[2], uuids[1]], first.Select(e => e.Uuid));
        var second = await Graph.CommunityEdgeGetByGroupIdsAsync(null, Driver, [group], 2, uuids[1], Ct);
        Assert.Equal([uuids[0]], second.Select(e => e.Uuid));

        await Graph.CommunityEdgeDeleteAsync(one, Driver, Ct);

        // The hook keeps the upstream defect here: upstream reads the first item of an empty list (IndexError).
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => Graph.CommunityEdgeGetByUuidAsync(null, Driver, uuids[0], Ct));
        Assert.Equal(2, (await Graph.CommunityEdgeGetByGroupIdsAsync(null, Driver, [group], cancellationToken: Ct)).Count);
    }

    [Fact]
    public async Task Has_episode_edges_save_read_page_and_delete()
    {
        var group = NewGroup();
        var (source, target) = ($"{group}-saga", $"{group}-episode");
        await Graph.SagaNodeSaveAsync(Saga(source, group), Driver, Ct);
        await Graph.EpisodicNodeSaveAsync(Episode(target, group), Driver, Ct);
        var uuids = Uuids(group);
        foreach (var uuid in uuids)
        {
            await Graph.HasEpisodeEdgeSaveAsync(new HasEpisodeEdge { Uuid = uuid, GroupId = group, SourceNodeUuid = source, TargetNodeUuid = target, CreatedAt = EdgeCreated }, Driver, Ct);
        }

        var one = await Graph.HasEpisodeEdgeGetByUuidAsync(null, Driver, uuids[0], Ct);
        AssertEdge(one, uuids[0], group, source, target);

        var some = await Graph.HasEpisodeEdgeGetByUuidsAsync(null, Driver, [uuids[0], uuids[2], group + "-missing"], Ct);
        Assert.Equal([uuids[0], uuids[2]], some.Select(e => e.Uuid).Order(StringComparer.Ordinal));

        var first = await Graph.HasEpisodeEdgeGetByGroupIdsAsync(null, Driver, [group], 2, null, Ct);
        Assert.Equal([uuids[2], uuids[1]], first.Select(e => e.Uuid));
        var second = await Graph.HasEpisodeEdgeGetByGroupIdsAsync(null, Driver, [group], 2, uuids[1], Ct);
        Assert.Equal([uuids[0]], second.Select(e => e.Uuid));

        await Graph.HasEpisodeEdgeDeleteAsync(one, Driver, Ct);
        await Assert.ThrowsAsync<EdgeNotFoundException>(() => Graph.HasEpisodeEdgeGetByUuidAsync(null, Driver, uuids[0], Ct));
        Assert.Equal(2, (await Graph.HasEpisodeEdgeGetByGroupIdsAsync(null, Driver, [group], cancellationToken: Ct)).Count);
    }

    [Fact]
    public async Task Next_episode_edges_save_read_page_and_delete()
    {
        var group = NewGroup();
        var (source, target) = ($"{group}-before", $"{group}-after");
        await Graph.EpisodicNodeSaveAsync(Episode(source, group), Driver, Ct);
        await Graph.EpisodicNodeSaveAsync(Episode(target, group), Driver, Ct);
        var uuids = Uuids(group);
        foreach (var uuid in uuids)
        {
            await Graph.NextEpisodeEdgeSaveAsync(new NextEpisodeEdge { Uuid = uuid, GroupId = group, SourceNodeUuid = source, TargetNodeUuid = target, CreatedAt = EdgeCreated }, Driver, Ct);
        }

        var one = await Graph.NextEpisodeEdgeGetByUuidAsync(null, Driver, uuids[0], Ct);
        AssertEdge(one, uuids[0], group, source, target);

        var some = await Graph.NextEpisodeEdgeGetByUuidsAsync(null, Driver, [uuids[0], uuids[2], group + "-missing"], Ct);
        Assert.Equal([uuids[0], uuids[2]], some.Select(e => e.Uuid).Order(StringComparer.Ordinal));

        var first = await Graph.NextEpisodeEdgeGetByGroupIdsAsync(null, Driver, [group], 2, null, Ct);
        Assert.Equal([uuids[2], uuids[1]], first.Select(e => e.Uuid));
        var second = await Graph.NextEpisodeEdgeGetByGroupIdsAsync(null, Driver, [group], 2, uuids[1], Ct);
        Assert.Equal([uuids[0]], second.Select(e => e.Uuid));

        await Graph.NextEpisodeEdgeDeleteAsync(one, Driver, Ct);
        await Assert.ThrowsAsync<EdgeNotFoundException>(() => Graph.NextEpisodeEdgeGetByUuidAsync(null, Driver, uuids[0], Ct));
        Assert.Equal(2, (await Graph.NextEpisodeEdgeGetByGroupIdsAsync(null, Driver, [group], cancellationToken: Ct)).Count);
    }

    // Three uuids in ascending order, so the page order (uuid descending) is known.
    private static List<string> Uuids(string group) => [$"{group}-1", $"{group}-2", $"{group}-3"];

    private static readonly Graphiti.PyCompat.PyDateTime EdgeCreated = At("2024-06-07T08:09:10.111213+00:00");

    private static void AssertEdge(Edge edge, string uuid, string group, string source, string target)
    {
        Assert.Equal((uuid, group, source, target), (edge.Uuid, edge.GroupId, edge.SourceNodeUuid, edge.TargetNodeUuid));
        Assert.Equal("2024-06-07T08:09:10.111213+00:00", edge.CreatedAt.IsoFormat());
    }
}

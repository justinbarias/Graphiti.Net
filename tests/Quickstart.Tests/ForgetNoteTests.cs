// The tool forget_note on the graph, called directly: what the removal deletes, what it keeps, the match of the ref, and the
// write lock.
namespace Quickstart.Tests;

using System.Text.Json.Nodes;
using Graphiti;
using Graphiti.E2E.Tests;
using Microsoft.Extensions.Logging.Abstractions;

[Collection(Neo4jFixtureGroup.Name)]
public sealed class ForgetNoteTests
{
    private const string First = "Acme Pty Ltd runs a social media service.";
    private const string Second = "Justin got a removal notice.";

    [Fact]
    public async Task A_removal_deletes_the_note_and_the_facts_that_only_it_stated_and_keeps_the_other_note()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var notes = new GraphitiScope(NotesScript.Reply);
        var tool = Tool(notes);
        var first = JsonNode.Parse(await tool.RememberAsync(NotesTool.TextForm, First, ct))!;
        var second = JsonNode.Parse(await tool.RememberAsync(NotesTool.TextForm, Second, ct))!;
        var firstFact = (string)first["facts"]![0]!["uuid"]!;
        var secondFact = (string)second["facts"]![0]!["uuid"]!;
        Assert.Single(first["facts"]!.AsArray());
        Assert.Single(second["facts"]!.AsArray());

        var result = JsonNode.Parse(await tool.ForgetNoteAsync((string)first["ref"]!, ct))!;

        Assert.Equal((string)first["ref"]!, (string)result["ref"]!);
        Assert.Equal("text", (string)result["form"]!);
        Assert.Equal("2026-12-02", (string)result["date"]!);
        Assert.Equal(First, (string)result["text"]!);
        Assert.Equal(1, (int)result["facts_removed"]!);
        var episodes = await notes.Graphiti.Nodes.Episode.GetByGroupIdsAsync([notes.Group], cancellationToken: ct);
        var left = Assert.Single(episodes);
        Assert.Equal((string)second["ref"]!, GraphText.Ref(left.Uuid));
        var edges = await notes.Graphiti.Edges.Entity.GetByUuidsAsync([firstFact, secondFact], ct);
        var edge = Assert.Single(edges);
        Assert.Equal(secondFact, edge.Uuid);
        Assert.Equal([left.Uuid], edge.Episodes);
    }

    [Fact]
    public async Task A_fact_that_two_notes_state_stays_after_the_removal_of_one_of_them_and_is_not_counted()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var notes = new GraphitiScope(NotesScript.Reply);
        var tool = Tool(notes);
        var a = JsonNode.Parse(await tool.RememberAsync(NotesTool.TextForm, First, ct))!;
        var b = JsonNode.Parse(await tool.RememberAsync(NotesTool.TextForm, "Acme Pty Ltd runs a social media service and received a removal notice.", ct))!;
        // The second note states the same fact as the first and one more.
        var shared = (string)a["facts"]![0]!["uuid"]!;
        var all = await notes.Graphiti.Edges.Entity.GetByUuidsAsync(
            [.. a["facts"]!.AsArray().Concat(b["facts"]!.AsArray()).Select(f => (string)f!["uuid"]!).Distinct()], ct);
        Assert.Equal(2, all.Count);
        Assert.Equal(2, all.Single(e => e.Uuid == shared).Episodes.Count);

        var result = JsonNode.Parse(await tool.ForgetNoteAsync((string)a["ref"]!, ct))!;

        Assert.Equal(0, (int)result["facts_removed"]!);
        var after = await notes.Graphiti.Edges.Entity.GetByUuidsAsync([.. all.Select(e => e.Uuid)], ct);
        Assert.Equal(2, after.Count);
        var kept = after.Single(e => e.Uuid == shared);
        Assert.Equal([(string)b["ref"]!], kept.Episodes.Select(GraphText.Ref));
        Assert.Equal(1, await EpisodeCountAsync(notes));
    }

    [Fact]
    public async Task A_fact_that_is_gone_before_the_removal_is_not_counted()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var notes = new GraphitiScope(NotesScript.Reply);
        var tool = Tool(notes);
        var written = JsonNode.Parse(await tool.RememberAsync(NotesTool.TextForm, First, ct))!;
        Assert.Single(written["facts"]!.AsArray());
        // The fact list of an episode also names each fact that the note ended. An earlier removal can have deleted such
        // a fact. The state here: the list of the note names its own fact and one fact that is not in the graph.
        var episode = Assert.Single(await notes.Graphiti.Nodes.Episode.GetByGroupIdsAsync([notes.Group], cancellationToken: ct));
        await notes.Graphiti.Nodes.Episode.SaveAsync(
            episode with { EntityEdges = [.. episode.EntityEdges, "0f0f0f0f-0000-4000-8000-000000000001"] }, ct);
        var saved = Assert.Single(await notes.Graphiti.Nodes.Episode.GetByGroupIdsAsync([notes.Group], cancellationToken: ct));
        Assert.Equal(2, saved.EntityEdges.Count);

        var result = JsonNode.Parse(await tool.ForgetNoteAsync((string)written["ref"]!, ct))!;

        Assert.Equal(1, (int)result["facts_removed"]!);
        Assert.Equal(0, await EpisodeCountAsync(notes));
    }

    [Fact]
    public async Task A_ref_of_an_episode_of_a_second_group_matches_nothing_and_leaves_that_group_equal()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var notes = new GraphitiScope(NotesScript.Reply);
        await using var law = new GraphitiScope(NotesScript.Reply);
        await notes.Graphiti.BuildIndicesAndConstraintsAsync(cancellationToken: ct);
        var added = await law.Graphiti.AddEpisodeAsync(
            ResetNotesTests.Episode("Acme Pty Ltd provides a social media service."), new AddEpisodeOptions { GroupId = law.Group }, ct);
        var before = await ResetNotesTests.CountsAsync(law);
        Assert.True(before.Episodes == 1 && before.Edges > 0);
        var tool = new NotesTool(notes.Graphiti, NotesServer.TestSettings(law.Group, notes.Group), new FixedClock(NotesServer.Now), NullLogger<NotesTool>.Instance);
        await tool.RememberAsync(NotesTool.TextForm, First, ct);
        var lawRef = GraphText.Ref(added.Episode.Uuid);

        var result = await tool.ForgetNoteAsync(lawRef, ct);

        Assert.Equal(NotesTool.NoNoteText(lawRef), result);
        Assert.Equal(before, await ResetNotesTests.CountsAsync(law));
        Assert.Equal(1, await EpisodeCountAsync(notes));
    }

    [Fact]
    public async Task An_unknown_ref_removes_nothing()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var notes = new GraphitiScope(NotesScript.Reply);
        var tool = Tool(notes);
        var written = JsonNode.Parse(await tool.RememberAsync(NotesTool.TextForm, First, ct))!;
        Assert.NotEqual("00000000", (string)written["ref"]!);
        var before = await notes.CountAsync("MATCH (n) WHERE n.group_id = $g RETURN count(n) AS c");

        var result = await tool.ForgetNoteAsync("00000000", ct);

        Assert.Equal("No note has the ref 00000000. Nothing was removed.", result);
        Assert.Equal(before, await notes.CountAsync("MATCH (n) WHERE n.group_id = $g RETURN count(n) AS c"));
    }

    [Fact]
    public async Task Two_notes_with_the_same_ref_are_not_removed()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var notes = new GraphitiScope(NotesScript.Reply);
        await notes.Graphiti.BuildIndicesAndConstraintsAsync(cancellationToken: ct);
        foreach (var uuid in new[] { "1a2b3c4d-0000-4000-8000-000000000001", "1a2b3c4d-0000-4000-8000-000000000002" })
        {
            await notes.Graphiti.Nodes.Episode.SaveAsync(
                new EpisodicNode
                {
                    Uuid = uuid,
                    Name = "note-" + uuid[^1],
                    GroupId = notes.Group,
                    Source = EpisodeType.Text,
                    SourceDescription = NotesTool.TextDescription,
                    Content = "Note " + uuid[^1],
                    ValidAt = NotesServer.Now,
                },
                ct);
        }

        var result = await Tool(notes).ForgetNoteAsync("1a2b3c4d", ct);

        Assert.Equal("Two notes have the ref 1a2b3c4d. Nothing was removed.", result);
        Assert.Equal(2, await EpisodeCountAsync(notes));
    }

    [Theory]
    [InlineData("")]
    [InlineData("1a2b3c4")]
    [InlineData("1a2b3c4d5")]
    [InlineData("1a2b3c4g")]
    [InlineData("1a2b\n3c4")]
    public async Task A_ref_that_is_not_8_hexadecimal_digits_removes_nothing(string reference)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var notes = new GraphitiScope(NotesScript.Reply);
        var tool = Tool(notes);
        await tool.RememberAsync(NotesTool.TextForm, First, ct);

        var result = await tool.ForgetNoteAsync(reference, ct);

        Assert.Equal("The ref of a note has 8 hexadecimal digits. Nothing was removed.", result);
        Assert.Equal(1, await EpisodeCountAsync(notes));
    }

    [Fact]
    public async Task An_upper_case_ref_of_a_real_note_removes_the_note()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var notes = new GraphitiScope(NotesScript.Reply);
        var tool = Tool(notes);
        var written = JsonNode.Parse(await tool.RememberAsync(NotesTool.TextForm, First, ct))!;
        var reference = (string)written["ref"]!;

        var result = JsonNode.Parse(await tool.ForgetNoteAsync(" " + reference.ToUpperInvariant() + " ", ct))!;

        Assert.Equal(reference, (string)result["ref"]!);
        Assert.Equal(0, await EpisodeCountAsync(notes));
    }

    [Fact]
    public async Task A_removal_waits_for_a_write_that_holds_the_lock()
    {
        var ct = TestContext.Current.CancellationToken;
        // The write of the second note stops at a gate in its first model call, and it holds the lock there.
        using var writeAtModel = new ManualResetEventSlim();
        using var gate = new ManualResetEventSlim();
        await using var notes = new GraphitiScope((prompt, user) =>
        {
            if (Current(user).Contains("Justin", StringComparison.Ordinal) && !writeAtModel.IsSet)
            {
                writeAtModel.Set();
                gate.Wait(ct);
            }

            return NotesScript.Reply(prompt, user);
        });
        var tool = Tool(notes);
        var written = JsonNode.Parse(await tool.RememberAsync(NotesTool.TextForm, First, ct))!;
        var reference = (string)written["ref"]!;

        var write = Task.Run(() => tool.RememberAsync(NotesTool.TextForm, Second, ct), ct);
        Assert.True(writeAtModel.Wait(TimeSpan.FromSeconds(20), ct), "The write did not reach the model.");
        // The signal shows that the removal task runs. The call then goes to the lock with no wait before it, so the
        // bounded wait below does not start before the removal does.
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var forget = Task.Run(
            () =>
            {
                started.SetResult();
                return tool.ForgetNoteAsync(reference, ct);
            },
            ct);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(20), ct);
        // A bounded wait for an event that must not happen: with the lock, the removal does not finish while the write
        // holds it. With no lock, it finishes in a few milliseconds, and the test fails.
        var finished = await Task.WhenAny(forget, Task.Delay(TimeSpan.FromMilliseconds(750), ct));
        var overlapped = finished == forget;
        var episodesDuring = await EpisodeCountAsync(notes);
        gate.Set();
        await Task.WhenAll(write, forget);

        Assert.False(overlapped, "The removal finished while the write held the lock.");
        Assert.Equal(1, episodesDuring);
        Assert.Equal(1, (int)JsonNode.Parse(await forget)!["facts_removed"]!);
        Assert.Equal(1, await EpisodeCountAsync(notes));
    }

    // The part of a prompt that holds the current episode or the fact of the call.
    private static string Current(string prompt)
    {
        foreach (var tag in new[] { "CURRENT_MESSAGE", "TEXT", "NEW FACT", "FACT" })
        {
            var start = prompt.IndexOf($"<{tag}>", StringComparison.Ordinal);
            var end = start < 0 ? -1 : prompt.IndexOf($"</{tag}>", start, StringComparison.Ordinal);
            if (end > start)
            {
                return prompt[start..end];
            }
        }

        return string.Empty;
    }

    private static NotesTool Tool(GraphitiScope notes) =>
        new(notes.Graphiti, NotesServer.TestSettings("law-" + notes.Group, notes.Group), new FixedClock(NotesServer.Now), NullLogger<NotesTool>.Instance);

    private static Task<long> EpisodeCountAsync(GraphitiScope scope) =>
        scope.CountAsync("MATCH (n:Episodic) WHERE n.group_id = $g RETURN count(n) AS c");
}

// The notes tools on the graph, called directly: the limits of a note, search_notes, and one write at a time.
namespace Quickstart.Tests;

using System.Text.Json.Nodes;
using Graphiti;
using Graphiti.E2E.Tests;
using Microsoft.Extensions.Logging.Abstractions;

[Collection(Neo4jFixtureGroup.Name)]
public sealed class NotesToolTests
{
    [Fact]
    public async Task A_note_of_2000_characters_is_written_and_one_of_2001_is_refused()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var notes = new GraphitiScope(NotesScript.Reply);
        var tool = Tool(notes);

        var longest = await tool.RememberAsync(NotesTool.TextForm, new string('a', 2000), ct);
        Assert.NotNull(JsonNode.Parse(longest)!["ref"]);
        Assert.Equal(1, await EpisodeCountAsync(notes));

        var calls = notes.Chat.Calls.Count;
        Assert.Equal(
            "The content of a note has at most 2,000 characters. Nothing was saved.",
            await tool.RememberAsync(NotesTool.TextForm, new string('a', 2001), ct));
        // The limit is for the content as the model proposed it: white space at the two ends counts.
        Assert.Equal(
            "The content of a note has at most 2,000 characters. Nothing was saved.",
            await tool.RememberAsync(NotesTool.TextForm, " " + new string('a', 2000) + " ", ct));
        Assert.Equal("The content of a note is empty. Nothing was saved.", await tool.RememberAsync(NotesTool.TextForm, " \n\t ", ct));
        Assert.Equal("The form must be message or text. Nothing was saved.", await tool.RememberAsync("json", "Acme Pty Ltd", ct));
        Assert.Equal(1, await EpisodeCountAsync(notes));
        Assert.Equal(calls, notes.Chat.Calls.Count);
    }

    [Fact]
    public async Task A_message_with_no_run_input_is_refused()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var notes = new GraphitiScope(NotesScript.Reply);

        var result = await Tool(notes).RememberAsync(NotesTool.MessageForm, "Acme Pty Ltd runs a social media service", ct);

        Assert.Equal("The content of a message must be words of the user in this conversation.", result);
        Assert.Equal(0, await EpisodeCountAsync(notes));
    }

    [Fact]
    public async Task Search_notes_returns_the_fact_of_a_note_with_its_ref_and_no_fact_of_a_second_group()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var notes = new GraphitiScope(NotesScript.Reply);
        await using var law = new GraphitiScope(NotesScript.Reply);
        await notes.Graphiti.BuildIndicesAndConstraintsAsync(cancellationToken: ct);
        await law.Graphiti.AddEpisodeAsync(
            ResetNotesTests.Episode("Acme Pty Ltd provides a social media service."), new AddEpisodeOptions { GroupId = law.Group }, ct);
        var tool = new NotesTool(notes.Graphiti, NotesServer.TestSettings(law.Group, notes.Group), new FixedClock(NotesServer.Now), NullLogger<NotesTool>.Instance);
        var written = JsonNode.Parse(await tool.RememberAsync(NotesTool.TextForm, "Acme Pty Ltd runs a social media service.", ct))!;
        var reference = (string)written["ref"]!;

        var result = JsonNode.Parse(await tool.SearchNotesAsync("Acme Pty Ltd social media service", ct))!;

        var lawFacts = (await law.QueryAsync("MATCH ()-[r:RELATES_TO]->() WHERE r.group_id = $g RETURN r.uuid AS u"))
            .Select(r => r["u"].ToString()).ToHashSet();
        Assert.Single(lawFacts);
        var facts = result["facts"]!.AsArray();
        Assert.Equal(facts.Count, (int)result["count"]!);
        var fact = Assert.Single(facts, f => (string)f!["fact"]! == "Acme Pty Ltd provides a social media service.")!;
        Assert.Equal([reference], fact["notes"]!.AsArray().Select(n => (string)n!));
        Assert.Equal("Acme Pty Ltd", (string)fact["source"]!["name"]!);
        Assert.Equal(["Organisation"], fact["source"]!["labels"]!.AsArray().Select(n => (string)n!));
        Assert.Equal("social media service", (string)fact["target"]!["name"]!);
        Assert.DoesNotContain(facts, f => lawFacts.Contains((string)f!["uuid"]!));

        var note = Assert.Single(result["notes"]!.AsArray())!;
        Assert.Equal(reference, (string)note["ref"]!);
        Assert.Equal("text", (string)note["form"]!);
        Assert.Equal("2026-12-02", (string)note["date"]!);
        Assert.Equal("Acme Pty Ltd runs a social media service.", (string)note["text"]!);
    }

    [Fact]
    public async Task Two_writes_at_the_same_time_do_not_overlap()
    {
        var ct = TestContext.Current.CancellationToken;
        const string First = "Acme Pty Ltd runs a social media service.";
        const string Second = "Justin got a removal notice.";
        // The first model call of the first write stops at a gate. While it stands there, a second write with no lock
        // reaches the model, and the scripted model records that.
        using var firstAtModel = new ManualResetEventSlim();
        using var secondAtModel = new ManualResetEventSlim();
        using var gate = new ManualResetEventSlim();
        await using var notes = new GraphitiScope((prompt, user) =>
        {
            if (Current(user).Contains("Justin", StringComparison.Ordinal))
            {
                secondAtModel.Set();
            }
            else if (!firstAtModel.IsSet)
            {
                firstAtModel.Set();
                gate.Wait(ct);
            }

            return NotesScript.Reply(prompt, user);
        });
        var tool = Tool(notes);

        var first = Task.Run(() => tool.RememberAsync(NotesTool.TextForm, First, ct), ct);
        firstAtModel.Wait(ct);
        var second = Task.Run(() => tool.RememberAsync(NotesTool.TextForm, Second, ct), ct);
        // The second write must not reach the model while the first write holds the lock. This is a bounded wait for an
        // event that must not happen: with the lock, the wait always ends with false. With no lock, the second write
        // reaches the model in a few milliseconds, and the test fails.
        var overlapped = secondAtModel.Wait(TimeSpan.FromMilliseconds(750), ct);
        gate.Set();
        await Task.WhenAll(first, second);
        Assert.False(overlapped, "The second write reached the model while the first write was in its first model call.");

        // The write of a call is the one whose names are in the current part of the prompt: the current episode, or the
        // fact that the call is about. The calls of one write all come before the calls of the other.
        var owners = notes.Chat.Calls.Select(c => Current(c.User)).Select(t => t.Contains("Acme", StringComparison.Ordinal) ? 1 : t.Contains("Justin", StringComparison.Ordinal) ? 2 : 0).ToList();
        Assert.True(owners.Count >= 4);
        Assert.DoesNotContain(0, owners);
        var switches = owners.Zip(owners.Skip(1)).Count(p => p.First != p.Second);
        Assert.Equal(1, switches);
        Assert.Equal(2, await EpisodeCountAsync(notes));
    }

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

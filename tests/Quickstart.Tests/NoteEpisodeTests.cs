// The episode of a note, written through the AG-UI endpoint with an approved resume: the values of the episode table of
// plan 0009, the rule that a message is words of the user (decision 17), and the separation of the groups (decision 6).
namespace Quickstart.Tests;

using System.Text.Json.Nodes;
using Graphiti;
using Graphiti.E2E.Tests;

[Collection(Neo4jFixtureGroup.Name)]
public sealed class NoteEpisodeTests
{
    private const string MessageUser = "my client Acme Pty Ltd runs a social media service with 2 million users";
    private const string MessageWords = "Acme Pty Ltd runs a social media service";
    private const string TextUser = "please note what we said about the notice";
    private const string TextWords = "Acme Pty Ltd received a removal notice in March 2026.";

    [Fact]
    public async Task A_message_note_and_a_text_note_have_the_values_of_the_episode_table()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await NotesServer.StartAsync(AgentModel.Proposing(user =>
            user == MessageUser ? (NotesTool.MessageForm, MessageWords) : (NotesTool.TextForm, TextWords)));

        await WriteAsync(server, MessageUser, "Justin", ct);
        await WriteAsync(server, TextUser, "Justin", ct);

        var rows = await server.Notes.QueryAsync("""
            MATCH (n:Episodic) WHERE n.group_id = $g
            RETURN n.name AS name, n.content AS content, n.source AS source, n.source_description AS description,
                   n.group_id AS grp, n.valid_at AS valid_at
            ORDER BY n.source
            """);
        Assert.Equal(2, rows.Count);
        var message = rows.Single(r => r["source"].ToString() == "message");
        var text = rows.Single(r => r["source"].ToString() == "text");

        Assert.Equal("note-20261202T031500Z", message["name"].ToString());
        Assert.Equal("Justin: Acme Pty Ltd runs a social media service", message["content"].ToString());
        Assert.Equal("A statement of the user in the chat", message["description"].ToString());
        Assert.Equal(server.Settings.NotesGroupId, message["grp"].ToString());

        Assert.Equal("note-20261202T031500Z", text["name"].ToString());
        Assert.Equal("Acme Pty Ltd received a removal notice in March 2026.", text["content"].ToString());
        Assert.Equal("A note of the agent from the chat", text["description"].ToString());
        Assert.Equal(server.Settings.NotesGroupId, text["grp"].ToString());

        // The reference time is the clock of the server.
        var episodes = await server.Notes.Graphiti.Nodes.Episode.GetByGroupIdsAsync([server.Settings.NotesGroupId], cancellationToken: ct);
        Assert.All(episodes, e => Assert.Equal(NotesServer.Now, e.ValidAt));
        Assert.Equal([EpisodeType.Message, EpisodeType.Text], episodes.Select(e => e.Source).Order());
    }

    [Fact]
    public async Task A_note_leaves_the_counts_of_a_second_group_equal()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await NotesServer.StartAsync(AgentModel.Proposing(NotesTool.MessageForm, MessageWords));
        await server.Law.Graphiti.AddEpisodeAsync(
            ResetNotesTests.Episode("Acme Pty Ltd provides a social media service."), new AddEpisodeOptions { GroupId = server.Law.Group }, ct);
        var before = await ResetNotesTests.CountsAsync(server.Law);
        Assert.True(before.Episodes == 1 && before.Entities == 2);

        var result = await WriteAsync(server, MessageUser, "Justin", ct);

        Assert.NotNull(JsonNode.Parse(result)!["ref"]);
        Assert.Equal(1, await server.NoteCountAsync());
        Assert.Equal(before, await ResetNotesTests.CountsAsync(server.Law));
    }

    [Fact]
    public async Task A_message_that_the_user_did_not_write_is_refused_and_writes_nothing()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await NotesServer.StartAsync(
            AgentModel.Proposing(NotesTool.MessageForm, "Acme Pty Ltd has 9 million users"));

        var result = await WriteAsync(server, MessageUser, "Justin", ct);

        Assert.Equal("The content of a message must be words of the user in this conversation.", result);
        Assert.Equal(0, await server.NoteCountAsync());
        Assert.Empty(server.Notes.Chat.Calls);
    }

    [Fact]
    public async Task A_message_that_differs_only_in_white_space_is_accepted()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await NotesServer.StartAsync(
            AgentModel.Proposing(NotesTool.MessageForm, "  Acme Pty Ltd runs a\tsocial  media service "));

        var result = await WriteAsync(server, "my client   Acme Pty Ltd\nruns a social media service", null, ct);

        Assert.NotNull(JsonNode.Parse(result)!["ref"]);
        var row = Assert.Single(await server.Notes.QueryAsync("MATCH (n:Episodic) WHERE n.group_id = $g RETURN n.content AS c"));
        Assert.Equal("User: Acme Pty Ltd runs a\tsocial  media service", row["c"].ToString());
    }

    // One write through the endpoint: the first run, then the approved resume. Returns the text of the tool result.
    private static async Task<string> WriteAsync(NotesServer server, string user, string? displayName, CancellationToken ct)
    {
        var thread = Guid.NewGuid().ToString();
        var first = await server.RunAsync(RunInput.First(thread, user, displayName), ct);
        Assert.Equal("interrupt", (string)first.Finished["outcome"]!["type"]!);
        var resumed = await server.RunAsync(RunInput.Resume(thread, user, displayName, first, approved: true), ct);
        Assert.Equal("success", (string)resumed.Finished["outcome"]!["type"]!);
        return Assert.Single(resumed.ToolResults);
    }
}

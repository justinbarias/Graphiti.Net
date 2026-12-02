// The approval path of remember through the AG-UI endpoint of the server (plan 0009, decision 12): the run stops with an
// interrupt, and only an approved resume writes the note.
namespace Quickstart.Tests;

using System.Text.Json.Nodes;
using Graphiti.E2E.Tests;
using Microsoft.Extensions.AI;

[Collection(Neo4jFixtureGroup.Name)]
public sealed class ApprovalEndpointTests
{
    private const string User = "my client Acme Pty Ltd runs a social media service with 2 million users";
    private const string Words = "Acme Pty Ltd runs a social media service";

    /// <summary>The tool result that the agent framework gives the model for a declined call.</summary>
    private const string Rejected = "Tool call invocation was rejected by the approver and must not be retried.";

    [Fact]
    public async Task An_approved_resume_writes_one_episode_and_the_first_run_writes_none()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await NotesServer.StartAsync(AgentModel.Proposing(NotesTool.MessageForm, Words));
        var thread = Guid.NewGuid().ToString();

        var first = await server.RunAsync(RunInput.First(thread, User, null), ct);

        Assert.Equal("interrupt", (string)first.Finished["outcome"]!["type"]!);
        Assert.Equal("tool_call", (string)first.Finished["outcome"]!["interrupts"]![0]!["reason"]!);
        Assert.Equal("remember", first.ToolCallName);
        Assert.Empty(first.ToolResults);
        Assert.Equal(0, await server.NoteCountAsync());

        var resumed = await server.RunAsync(RunInput.Resume(thread, User, null, first, approved: true), ct);

        Assert.Equal("success", (string)resumed.Finished["outcome"]!["type"]!);
        var result = JsonNode.Parse(Assert.Single(resumed.ToolResults))!;
        Assert.Equal(NotesTool.MessageForm, (string)result["form"]!);
        Assert.Equal(1, await server.NoteCountAsync());
        var episode = (await server.Notes.QueryAsync("MATCH (n:Episodic) WHERE n.group_id = $g RETURN n.uuid AS u, n.content AS c"))[0];
        Assert.Equal($"{NotesTool.DefaultSpeaker}: {Words}", episode["c"].ToString());
        Assert.Equal(Guid.Parse(episode["u"].ToString()!).ToString("N")[..8], (string)result["ref"]!);
        // The page shows the note as the graph stores it: the stored text, the date, and the notes of each fact.
        Assert.Equal(episode["c"].ToString(), (string)result["text"]!);
        Assert.Equal("2026-12-02", (string)result["date"]!);
        // The entities and the fact of the scripted extraction, with the note as the source of the fact.
        Assert.Equal(["Acme Pty Ltd", "social media service"], result["entities"]!.AsArray().Select(e => (string)e!["name"]!).Order());
        var fact = Assert.Single(result["facts"]!.AsArray())!;
        Assert.Equal("Acme Pty Ltd provides a social media service.", (string)fact["fact"]!);
        Assert.Equal("Acme Pty Ltd", (string)fact["source"]!["name"]!);
        Assert.Equal([(string)result["ref"]!], fact["notes"]!.AsArray().Select(note => (string)note!));

        // The model gets the result of the write in the same run, and the call id is there one time.
        var last = server.Model.Calls.Last();
        ToolOrder.AssertValid(last);
        var call = Assert.Single(last.SelectMany(m => m.Contents).OfType<FunctionCallContent>());
        var answer = Assert.Single(last.SelectMany(m => m.Contents).OfType<FunctionResultContent>());
        Assert.Equal(call.CallId, answer.CallId);
        Assert.Equal(first.ToolCallId, call.CallId);
    }

    [Fact]
    public async Task A_declined_resume_writes_nothing()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await NotesServer.StartAsync(AgentModel.Proposing(NotesTool.MessageForm, Words));
        var thread = Guid.NewGuid().ToString();
        var first = await server.RunAsync(RunInput.First(thread, User, "Justin"), ct);

        var resumed = await server.RunAsync(RunInput.Resume(thread, User, "Justin", first, approved: false), ct);

        Assert.Equal("success", (string)resumed.Finished["outcome"]!["type"]!);
        Assert.Equal(0, await server.NoteCountAsync());
        Assert.Empty(server.Notes.Chat.Calls);
        var last = server.Model.Calls.Last();
        var answer = Assert.Single(last.SelectMany(m => m.Contents).OfType<FunctionResultContent>());
        Assert.Equal(first.ToolCallId, answer.CallId);
        Assert.Equal(Rejected, answer.Result?.ToString());
    }

    [Fact]
    public async Task A_resume_with_other_arguments_writes_the_words_that_the_model_proposed()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await NotesServer.StartAsync(AgentModel.Proposing(NotesTool.MessageForm, Words));
        var thread = Guid.NewGuid().ToString();
        var first = await server.RunAsync(RunInput.First(thread, User, "Justin"), ct);
        var other = new JsonObject { ["form"] = NotesTool.TextForm, ["content"] = "Acme Pty Ltd received a removal notice." };

        var resumed = await server.RunAsync(RunInput.Resume(thread, User, "Justin", first, approved: true, other), ct);

        Assert.Equal("success", (string)resumed.Finished["outcome"]!["type"]!);
        var rows = await server.Notes.QueryAsync("MATCH (n:Episodic) WHERE n.group_id = $g RETURN n.content AS c, n.source AS s");
        var row = Assert.Single(rows);
        Assert.Equal($"Justin: {Words}", row["c"].ToString());
        Assert.Equal("message", row["s"].ToString());
    }
}

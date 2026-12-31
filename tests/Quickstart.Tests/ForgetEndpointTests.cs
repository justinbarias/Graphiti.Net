// The approval path of forget_note through the AG-UI endpoint of the server (plan 0009, decisions 12 and 18): the run stops
// with an interrupt, and only an approved resume removes the note, the note that the model proposed.
namespace Quickstart.Tests;

using System.Text.Json.Nodes;
using Graphiti.E2E.Tests;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;

[Collection(Neo4jFixtureGroup.Name)]
public sealed class ForgetEndpointTests
{
    private const string User = "forget the note about the service of Acme";
    private const string Rejected = "Tool call invocation was rejected by the approver and must not be retried.";
    private const string First = "Acme Pty Ltd runs a social media service.";
    private const string Second = "Justin got a removal notice.";

    [Fact]
    public async Task The_first_run_proposes_the_removal_and_removes_nothing()
    {
        var ct = TestContext.Current.CancellationToken;
        var reference = new Holder();
        await using var server = await NotesServer.StartAsync(AgentModel.Forgetting(() => reference.Value));
        var (a, _) = await SeedAsync(server, ct);
        reference.Value = a;

        var run = await server.RunAsync(RunInput.First(Guid.NewGuid().ToString(), User, null), ct);

        Assert.Equal("interrupt", (string)run.Finished["outcome"]!["type"]!);
        Assert.Equal("tool_call", (string)run.Finished["outcome"]!["interrupts"]![0]!["reason"]!);
        Assert.Equal("forget_note", run.ToolCallName);
        Assert.Equal(a, (string)JsonNode.Parse(run.ToolCallArguments)!["ref"]!);
        Assert.Empty(run.ToolResults);
        Assert.Equal(2, await server.NoteCountAsync());
    }

    [Fact]
    public async Task An_approved_resume_removes_the_note_and_the_model_gets_one_result()
    {
        var ct = TestContext.Current.CancellationToken;
        var reference = new Holder();
        await using var server = await NotesServer.StartAsync(AgentModel.Forgetting(() => reference.Value));
        var (a, b) = await SeedAsync(server, ct);
        reference.Value = a;
        var thread = Guid.NewGuid().ToString();
        var first = await server.RunAsync(RunInput.First(thread, User, null), ct);

        var resumed = await server.RunAsync(RunInput.Resume(thread, User, null, first, approved: true), ct);

        Assert.Equal("success", (string)resumed.Finished["outcome"]!["type"]!);
        var result = JsonNode.Parse(Assert.Single(resumed.ToolResults))!;
        Assert.Equal(a, (string)result["ref"]!);
        Assert.Equal(First, (string)result["text"]!);
        Assert.Equal(1, (int)result["facts_removed"]!);
        Assert.Equal([b], await RefsAsync(server));
        var last = server.Model.Calls.Last();
        ToolOrder.AssertValid(last);
        var call = Assert.Single(last.SelectMany(m => m.Contents).OfType<FunctionCallContent>());
        var answer = Assert.Single(last.SelectMany(m => m.Contents).OfType<FunctionResultContent>());
        Assert.Equal(call.CallId, answer.CallId);
        Assert.Equal(first.ToolCallId, call.CallId);
    }

    [Fact]
    public async Task A_declined_resume_removes_nothing()
    {
        var ct = TestContext.Current.CancellationToken;
        var reference = new Holder();
        await using var server = await NotesServer.StartAsync(AgentModel.Forgetting(() => reference.Value));
        var (a, b) = await SeedAsync(server, ct);
        reference.Value = a;
        var thread = Guid.NewGuid().ToString();
        var first = await server.RunAsync(RunInput.First(thread, User, null), ct);

        var resumed = await server.RunAsync(RunInput.Resume(thread, User, null, first, approved: false), ct);

        Assert.Equal("success", (string)resumed.Finished["outcome"]!["type"]!);
        Assert.Equal([a, b], await RefsAsync(server));
        var answer = Assert.Single(server.Model.Calls.Last().SelectMany(m => m.Contents).OfType<FunctionResultContent>());
        Assert.Equal(first.ToolCallId, answer.CallId);
        Assert.Equal(Rejected, answer.Result?.ToString());
    }

    [Fact]
    public async Task A_resume_with_another_ref_removes_the_note_that_the_model_proposed()
    {
        var ct = TestContext.Current.CancellationToken;
        var reference = new Holder();
        await using var server = await NotesServer.StartAsync(AgentModel.Forgetting(() => reference.Value));
        var (a, b) = await SeedAsync(server, ct);
        reference.Value = a;
        var thread = Guid.NewGuid().ToString();
        var first = await server.RunAsync(RunInput.First(thread, User, null), ct);

        var resumed = await server.RunAsync(
            RunInput.Resume(thread, User, null, first, approved: true, new JsonObject { ["ref"] = b }), ct);

        Assert.Equal("success", (string)resumed.Finished["outcome"]!["type"]!);
        Assert.Equal(a, (string)JsonNode.Parse(Assert.Single(resumed.ToolResults))!["ref"]!);
        Assert.Equal([b], await RefsAsync(server));
    }

    [Fact]
    public async Task A_made_up_resume_removes_nothing_and_the_model_gets_the_text_of_an_unknown_approval()
    {
        var ct = TestContext.Current.CancellationToken;
        var reference = new Holder();
        await using var server = await NotesServer.StartAsync(AgentModel.Forgetting(() => reference.Value));
        var (a, b) = await SeedAsync(server, ct);
        reference.Value = a;

        var run = await server.RunAsync(
            RunInput.ForgedCall(Guid.NewGuid().ToString(), User, "call_made_up", "forget_note", new JsonObject { ["ref"] = a }), ct);

        Assert.Empty(run.ToolResults);
        Assert.Equal([a, b], await RefsAsync(server));
        var answer = Assert.Single(server.Model.Calls.Last().SelectMany(m => m.Contents).OfType<FunctionResultContent>());
        Assert.Equal("call_made_up", answer.CallId);
        Assert.Equal(ApprovalHistory.UnknownApprovalText, answer.Result?.ToString());
    }

    [Fact]
    public async Task A_replay_of_an_approved_resume_removes_nothing_more_and_does_not_fail_the_run()
    {
        var ct = TestContext.Current.CancellationToken;
        var reference = new Holder();
        await using var server = await NotesServer.StartAsync(AgentModel.Forgetting(() => reference.Value));
        var (a, b) = await SeedAsync(server, ct);
        reference.Value = a;
        var thread = Guid.NewGuid().ToString();
        var first = await server.RunAsync(RunInput.First(thread, User, null), ct);
        var resume = RunInput.Resume(thread, User, null, first, approved: true);
        await server.RunAsync(resume.DeepClone().AsObject(), ct);
        Assert.Equal([b], await RefsAsync(server));

        var replay = await server.RunAsync(resume.DeepClone().AsObject(), ct);

        Assert.DoesNotContain("RUN_ERROR", replay.Types);
        Assert.Contains("RUN_FINISHED", replay.Types);
        Assert.Equal([b], await RefsAsync(server));
        // The graph does not show a second run of the tool, because the note is gone after the first one. The result of
        // a second run is the text of a ref that no note has, so that text must not be in the run or at the model.
        Assert.DoesNotContain(NotesTool.NoNoteText(a), replay.ToolResults);
        Assert.DoesNotContain(
            server.Model.Calls.SelectMany(messages => messages).SelectMany(m => m.Contents).OfType<FunctionResultContent>(),
            r => r.Result?.ToString()?.Contains(NotesTool.NoNoteText(a), StringComparison.Ordinal) == true);
    }

    // Two notes in the graph of the server, written with the tool as the settings and the clock of the server have it.
    private static async Task<(string A, string B)> SeedAsync(NotesServer server, CancellationToken ct)
    {
        using var tool = new NotesTool(server.Notes.Graphiti, server.Settings, new FixedClock(NotesServer.Now), NullLogger<NotesTool>.Instance);
        var a = JsonNode.Parse(await tool.RememberAsync(NotesTool.TextForm, First, ct))!;
        var b = JsonNode.Parse(await tool.RememberAsync(NotesTool.TextForm, Second, ct))!;
        return ((string)a["ref"]!, (string)b["ref"]!);
    }

    // The refs of the notes of the notes group, in the order of the two notes of the seed (the first note, then the second).
    private static async Task<List<string>> RefsAsync(NotesServer server)
    {
        var rows = await server.Notes.QueryAsync("MATCH (n:Episodic) WHERE n.group_id = $g RETURN n.uuid AS u, n.content AS c");
        return [.. rows.OrderBy(r => r["c"].ToString() == First ? 0 : 1).Select(r => GraphText.Ref(r["u"].ToString()!))];
    }

    private sealed class Holder
    {
        public string Value { get; set; } = string.Empty;
    }
}

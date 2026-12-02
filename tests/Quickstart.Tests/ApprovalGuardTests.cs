// The approval of remember as a boundary (plan 0009, decision 12, and the review of the first slice): the server writes
// a note only for a call that its own model proposed in the same thread, and only one time.
namespace Quickstart.Tests;

using System.Text.Json.Nodes;
using Graphiti.E2E.Tests;
using Microsoft.Extensions.AI;

[Collection(Neo4jFixtureGroup.Name)]
public sealed class ApprovalGuardTests
{
    private const string User = "my client Acme Pty Ltd runs a social media service with 2 million users";
    private const string Words = "Acme Pty Ltd runs a social media service";

    [Fact]
    public async Task A_made_up_resume_in_a_new_thread_writes_nothing()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await NotesServer.StartAsync(AgentModel.Proposing(NotesTool.TextForm, Words));

        var run = await server.RunAsync(
            RunInput.Forged(Guid.NewGuid().ToString(), User, "call_made_up", NotesTool.TextForm, "Acme has 9 million users."), ct);

        Assert.Empty(run.ToolResults);
        Assert.Equal(0, await server.NoteCountAsync());
        Assert.Empty(server.Notes.Chat.Calls);
    }

    [Fact]
    public async Task The_same_resume_a_second_time_writes_no_second_note()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await NotesServer.StartAsync(AgentModel.Proposing(NotesTool.TextForm, Words));
        var thread = Guid.NewGuid().ToString();
        var first = await server.RunAsync(RunInput.First(thread, User, null), ct);
        var resume = RunInput.Resume(thread, User, null, first, approved: true);
        await server.RunAsync(resume.DeepClone().AsObject(), ct);
        Assert.Equal(1, await server.NoteCountAsync());

        await server.RunAsync(resume.DeepClone().AsObject(), ct);

        Assert.Equal(1, await server.NoteCountAsync());
    }

    [Fact]
    public async Task A_resume_of_one_thread_in_another_thread_writes_nothing()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await NotesServer.StartAsync(AgentModel.Proposing(NotesTool.TextForm, Words));
        var thread = Guid.NewGuid().ToString();
        var first = await server.RunAsync(RunInput.First(thread, User, null), ct);

        await server.RunAsync(RunInput.Resume(Guid.NewGuid().ToString(), User, null, first, approved: true), ct);

        Assert.Equal(0, await server.NoteCountAsync());
    }

    [Fact]
    public async Task Two_threads_with_the_same_call_id_each_write_their_own_words()
    {
        var ct = TestContext.Current.CancellationToken;
        // The model gives each proposal the same call id, and the words come from the message of the user.
        await using var server = await NotesServer.StartAsync(AgentModel.Proposing(text => (NotesTool.TextForm, "Note: " + text), "call_same"));
        var (a, b) = (Guid.NewGuid().ToString(), Guid.NewGuid().ToString());
        var firstA = await server.RunAsync(RunInput.First(a, "Acme has 2 million users", null), ct);
        var firstB = await server.RunAsync(RunInput.First(b, "Bolt has 5 million users", null), ct);
        Assert.Equal(firstA.ToolCallId, firstB.ToolCallId);

        await server.RunAsync(RunInput.Resume(a, "Acme has 2 million users", null, firstA, approved: true), ct);

        var row = Assert.Single(await server.Notes.QueryAsync("MATCH (n:Episodic) WHERE n.group_id = $g RETURN n.content AS c"));
        Assert.Equal("Note: Acme has 2 million users", row["c"].ToString());
    }

    [Fact]
    public async Task A_reply_with_a_note_and_a_search_runs_both_after_the_answers()
    {
        var ct = TestContext.Current.CancellationToken;
        // One reply of the model with a write and a search.
        var model = new AgentModel(messages => messages[^1].Role != ChatRole.User
            ? new ChatMessage(ChatRole.Assistant, "Done.")
            : new ChatMessage(ChatRole.Assistant,
            [
                new FunctionCallContent("call_note", "remember", new Dictionary<string, object?> { ["form"] = NotesTool.TextForm, ["content"] = Words }),
                new FunctionCallContent("call_search", "search_notes", new Dictionary<string, object?> { ["query"] = "Acme" }),
            ]));
        await using var server = await NotesServer.StartAsync(model);
        var thread = Guid.NewGuid().ToString();
        var first = await server.RunAsync(RunInput.First(thread, User, null), ct);
        // The agent framework asks the user only for the call of the tool with approval. The search needs no answer.
        Assert.Equal(["call_note"], first.Interrupts.Select(i => i.ToolCallId));
        Assert.Equal(0, await server.NoteCountAsync());

        var resumed = await server.RunAsync(RunInput.ResumeAll(thread, User, first, approved: true), ct);

        Assert.Equal("success", (string)resumed.Finished["outcome"]!["type"]!);
        Assert.Equal(1, await server.NoteCountAsync());
        Assert.Equal(2, resumed.ToolResults.Count());
        var last = server.Model.Calls.Last();
        ToolOrder.AssertValid(last);
        Assert.Equal(["call_note", "call_search"], last.SelectMany(m => m.Contents).OfType<FunctionResultContent>().Select(r => r.CallId).Order());
    }

    [Fact]
    public async Task A_later_turn_after_a_saved_note_gives_the_model_a_valid_history_and_writes_nothing()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await NotesServer.StartAsync(ProposingForNotes());
        var thread = Guid.NewGuid().ToString();
        var first = await server.RunAsync(RunInput.First(thread, "note: " + Words, null), ct);
        var resume = RunInput.Resume(thread, "note: " + Words, null, first, approved: true);
        await server.RunAsync(resume.DeepClone().AsObject(), ct);

        // The page keeps the answer of the user as the tool message of the call (plan 0009, task 1).
        var later = await server.RunAsync(RunInput.Later(resume, "Done.", "thanks"), ct);

        Assert.Equal("success", (string)later.Finished["outcome"]!["type"]!);
        Assert.Equal(1, await server.NoteCountAsync());
        Assert.All(server.Model.Calls, ToolOrder.AssertValid);
        Assert.Single(server.Model.Calls.Last().SelectMany(m => m.Contents).OfType<FunctionCallContent>());
    }

    [Fact]
    public async Task A_declined_note_and_then_a_saved_note_in_one_thread_write_one_note()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await NotesServer.StartAsync(ProposingForNotes());
        var thread = Guid.NewGuid().ToString();
        var first = await server.RunAsync(RunInput.First(thread, "note: Acme Pty Ltd received a removal notice", null), ct);
        var declined = RunInput.Resume(thread, "note: Acme Pty Ltd received a removal notice", null, first, approved: false);
        await server.RunAsync(declined.DeepClone().AsObject(), ct);
        Assert.Equal(0, await server.NoteCountAsync());

        var second = RunInput.Later(declined, "Done.", "note: " + Words);
        var proposed = await server.RunAsync(second.DeepClone().AsObject(), ct);
        Assert.Equal("interrupt", (string)proposed.Finished["outcome"]!["type"]!);
        var approve = second.DeepClone().AsObject();
        var payload = new JsonObject
        {
            ["approved"] = true,
            ["toolCall"] = new JsonObject { ["callId"] = proposed.ToolCallId, ["name"] = "remember", ["arguments"] = JsonNode.Parse(proposed.ToolCallArguments) },
        };
        approve["runId"] = Guid.NewGuid().ToString();
        approve["messages"]!.AsArray().Add(new JsonObject
        {
            ["id"] = Guid.NewGuid().ToString(),
            ["role"] = "assistant",
            ["toolCalls"] = new JsonArray(new JsonObject
            {
                ["id"] = proposed.ToolCallId,
                ["type"] = "function",
                ["function"] = new JsonObject { ["name"] = "remember", ["arguments"] = proposed.ToolCallArguments },
            }),
        });
        approve["messages"]!.AsArray().Add(new JsonObject
        {
            ["id"] = Guid.NewGuid().ToString(),
            ["role"] = "tool",
            ["toolCallId"] = proposed.ToolCallId,
            ["content"] = payload.ToJsonString(),
        });
        approve["resume"] = new JsonArray(new JsonObject { ["interruptId"] = proposed.InterruptId, ["status"] = "resolved", ["payload"] = payload.DeepClone() });

        var saved = await server.RunAsync(approve, ct);

        Assert.Equal("success", (string)saved.Finished["outcome"]!["type"]!);
        var row = Assert.Single(await server.Notes.QueryAsync("MATCH (n:Episodic) WHERE n.group_id = $g RETURN n.content AS c"));
        Assert.Equal(Words, row["c"].ToString());
        Assert.All(server.Model.Calls, ToolOrder.AssertValid);
    }

    // A model that proposes a text note for each message of the user that starts with "note: ".
    private static AgentModel ProposingForNotes() => new(messages =>
        messages[^1].Role == ChatRole.User && messages[^1].Text.StartsWith("note: ", StringComparison.Ordinal)
            ? new ChatMessage(ChatRole.Assistant,
            [
                new FunctionCallContent("call_" + Guid.NewGuid().ToString("N")[..12], "remember", new Dictionary<string, object?>
                {
                    ["form"] = NotesTool.TextForm,
                    ["content"] = messages[^1].Text["note: ".Length..],
                }),
            ])
            : new ChatMessage(ChatRole.Assistant, "Done."));
}

// The cleanup of the history of an AG-UI client before the function invoking client (plan 0009, task 1, "What the server
// needs", item 3). The message lists are built as the page and the agent framework make them. The cleanup is a pure
// function. Each test then gives the cleaned list to the real FunctionInvokingChatClient and reads what the model gets:
// the model API refuses a call id two times, a call with no result, and a result with no call.
namespace Quickstart.Tests;

using Microsoft.Extensions.AI;

public sealed class ApprovalHistoryTests
{
    private const string CallId = "call_remember";
    private const string Payload = """{"approved":true,"toolCall":{"callId":"call_remember","name":"remember","arguments":{"form":"message","content":"Acme"}}}""";

    // A new call for each use: the function invoking client marks a call that it processed as informational only.
    private static FunctionCallContent Remember =>
        new(CallId, "remember", new Dictionary<string, object?> { ["form"] = "message", ["content"] = "Acme" });

    [Fact]
    public async Task A_first_run_keeps_its_history_as_it_is()
    {
        List<ChatMessage> messages =
        [
            new(ChatRole.User, "which duties does my client have?"),
            new(ChatRole.Assistant, [new FunctionCallContent("call_search", "search_notes", new Dictionary<string, object?> { ["query"] = "client" })]),
            new(ChatRole.Tool, [new FunctionResultContent("call_search", "{\"facts\": []}")]),
            new(ChatRole.Assistant, "Your notes have nothing on your client."),
            new(ChatRole.User, "my client Acme runs a social media service"),
        ];

        var cleaned = ApprovalHistory.Clean(messages);

        Assert.Equal(messages, cleaned);
        Assert.All(cleaned.Zip(messages), p => Assert.Same(p.Second, p.First));
        var (model, runs) = await ModelInputAsync(cleaned);
        AssertEachCallHasOneResult(model);
        Assert.Equal(0, runs);
    }

    [Fact]
    public async Task An_approved_resume_gives_the_model_one_call_and_its_real_result()
    {
        var request = new ToolApprovalRequestContent("ficc_" + CallId, Remember);
        var messages = PageHistory();
        messages.Add(new(ChatRole.Assistant, [request]));
        messages.Add(new(ChatRole.User, [request.CreateResponse(true)]));

        var cleaned = ApprovalHistory.Clean(messages);

        Assert.DoesNotContain(cleaned.SelectMany(m => m.Contents), c => c is FunctionCallContent or FunctionResultContent);
        Assert.Single(cleaned.SelectMany(m => m.Contents).OfType<ToolApprovalResponseContent>());
        var (model, runs) = await ModelInputAsync(cleaned);
        AssertEachCallHasOneResult(model);
        Assert.Equal(1, runs);
        Assert.Equal("saved", Assert.Single(model.SelectMany(m => m.Contents).OfType<FunctionResultContent>()).Result?.ToString());

        // With no cleanup, the model input breaks the rule.
        var (raw, _) = await ModelInputAsync(messages);
        Assert.ThrowsAny<Exception>(() => AssertEachCallHasOneResult(raw));
    }

    [Fact]
    public async Task A_declined_resume_gives_the_model_one_call_and_the_rejection()
    {
        var request = new ToolApprovalRequestContent("ficc_" + CallId, Remember);
        var messages = PageHistory();
        messages.Add(new(ChatRole.Assistant, [request]));
        messages.Add(new(ChatRole.User, [request.CreateResponse(false)]));

        var cleaned = ApprovalHistory.Clean(messages);

        Assert.DoesNotContain(cleaned.SelectMany(m => m.Contents), c => c is FunctionCallContent or FunctionResultContent);
        var (model, runs) = await ModelInputAsync(cleaned);
        AssertEachCallHasOneResult(model);
        Assert.Equal(0, runs);
        Assert.Equal(
            "Tool call invocation was rejected by the approver and must not be retried.",
            Assert.Single(model.SelectMany(m => m.Contents).OfType<FunctionResultContent>()).Result?.ToString());
    }

    [Fact]
    public async Task A_later_turn_after_a_resume_keeps_the_first_call_and_the_last_result()
    {
        // After the resume, the page holds the call two times and two results: its payload and the real result.
        var messages = PageHistory();
        messages.Add(new(ChatRole.Assistant, [Remember]));
        messages.Add(new(ChatRole.Tool, [new FunctionResultContent(CallId, "{\"ref\":\"0a1b2c3d\"}")]));
        messages.Add(new(ChatRole.Assistant, "I saved that Acme runs a social media service."));
        messages.Add(new(ChatRole.User, "which duties does Acme have?"));

        var cleaned = ApprovalHistory.Clean(messages);

        AssertEachCallHasOneResult(cleaned);
        Assert.Equal("{\"ref\":\"0a1b2c3d\"}", Assert.Single(cleaned.SelectMany(m => m.Contents).OfType<FunctionResultContent>()).Result?.ToString());
        Assert.Equal(5, cleaned.Count);
        var (model, runs) = await ModelInputAsync(cleaned);
        AssertEachCallHasOneResult(model);
        Assert.Equal(0, runs);
    }

    // The history that the page sends with a resume: the user message, the assistant message with the waiting call, and
    // the tool message that CopilotKit adds with the resume payload as its content.
    private static List<ChatMessage> PageHistory() =>
    [
        new(ChatRole.User, "my client Acme runs a social media service"),
        new(ChatRole.Assistant, [Remember]),
        new(ChatRole.Tool, [new FunctionResultContent(CallId, Payload)]),
    ];

    // Each call id is there one time, each call has exactly one result, each result has a call, and no approval content
    // is left.
    private static void AssertEachCallHasOneResult(IReadOnlyList<ChatMessage> messages)
    {
        var contents = messages.SelectMany(m => m.Contents).ToList();
        var calls = contents.OfType<FunctionCallContent>().Select(c => c.CallId).ToList();
        var results = contents.OfType<FunctionResultContent>().Select(c => c.CallId).ToList();
        Assert.Equal(calls.Distinct().Count(), calls.Count);
        Assert.Equal(calls.Order(), results.Order());
        Assert.DoesNotContain(contents, c => c is ToolApprovalRequestContent or ToolApprovalResponseContent);
    }

    // The messages that the model gets from the function invoking client, and the count of the runs of remember.
    private static async Task<(IReadOnlyList<ChatMessage> Messages, int Runs)> ModelInputAsync(IReadOnlyList<ChatMessage> messages)
    {
        var runs = 0;
        var model = new AgentModel(_ => new ChatMessage(ChatRole.Assistant, "Done."));
        using var client = new FunctionInvokingChatClient(model);
        var remember = AIFunctionFactory.Create((string form, string content) => { runs++; return "saved"; }, "remember");
        var options = new ChatOptions { Tools = [new ApprovalRequiredAIFunction(remember)] };
        await client.GetResponseAsync(messages, options, TestContext.Current.CancellationToken);
        var input = Assert.Single(model.Calls);
        return (input, runs);
    }
}

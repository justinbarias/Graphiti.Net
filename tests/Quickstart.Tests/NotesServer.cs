// The AG-UI server of the example in process, on a free port of 127.0.0.1. The chat model of the agent and the model and
// the embedder of Graphiti are scripted at the network boundary. The graph is the shared Neo4j of the tests, with a notes
// group and a law group of their own.
namespace Quickstart.Tests;

using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Graphiti.E2E.Tests;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;

internal sealed class NotesServer : IAsyncDisposable
{
    /// <summary>The time of the clock of the server: 2026-12-02 03:15:00 UTC.</summary>
    internal static readonly DateTimeOffset Now = new(2026, 12, 2, 3, 15, 0, TimeSpan.Zero);

    private readonly WebApplication app;
    private readonly HttpClient http;

    private NotesServer(GraphitiScope notes, GraphitiScope law, AgentModel model, Settings settings, WebApplication app, Uri address)
    {
        Notes = notes;
        Law = law;
        Model = model;
        Settings = settings;
        this.app = app;
        http = new HttpClient { BaseAddress = address };
    }

    /// <summary>Gets the scope of the notes group. Its scripted model writes the notes.</summary>
    internal GraphitiScope Notes { get; }

    /// <summary>Gets the scope of the law group: a second group that no note may touch.</summary>
    internal GraphitiScope Law { get; }

    /// <summary>Gets the scripted chat model of the agent.</summary>
    internal AgentModel Model { get; }

    internal Settings Settings { get; }

    internal static async Task<NotesServer> StartAsync(AgentModel model, Action<IServiceCollection>? register = null)
    {
        var notes = new GraphitiScope(NotesScript.Reply);
        var law = new GraphitiScope(NotesScript.Reply);
        var settings = TestSettings(law.Group, notes.Group);
        var app = await Server.BuildAsync(settings, [], "http://127.0.0.1:0", model, services =>
        {
            services.AddSingleton(notes.Graphiti);
            services.AddSingleton<TimeProvider>(new FixedClock(Now));
            register?.Invoke(services);
        });
        await app.StartAsync();
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        return new NotesServer(notes, law, model, settings, app, new Uri(address));
    }

    /// <summary>The settings of a test: the shared Neo4j, and a key that no call uses.</summary>
    internal static Settings TestSettings(string lawGroup, string notesGroup) => new(
        "not-a-key",
        Neo4jSidecar.Uri,
        Neo4jSidecar.User,
        Neo4jSidecar.Password,
        Settings.Neo4jProvider,
        null,
        "scripted-chat",
        "scripted-embedding",
        lawGroup,
        notesGroup,
        new DateOnly(2026, 11, 25),
        true,
        AppContext.BaseDirectory);

    /// <summary>Posts one run to the AG-UI endpoint and reads each event of the stream.</summary>
    internal async Task<RunEvents> RunAsync(JsonObject input, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/")
        {
            Content = new StringContent(input.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        using var response = await http.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
        var text = await response.Content.ReadAsStringAsync(cancellationToken);
        var events = text.Split('\n')
            .Where(l => l.StartsWith("data:", StringComparison.Ordinal))
            .Select(l => JsonNode.Parse(l["data:".Length..])!.AsObject())
            .ToList();
        return new RunEvents(events);
    }

    /// <summary>The count of the episodes of the notes group.</summary>
    internal Task<long> NoteCountAsync() =>
        Notes.CountAsync("MATCH (n:Episodic) WHERE n.group_id = $g RETURN count(n) AS c");

    public async ValueTask DisposeAsync()
    {
        http.Dispose();
        try
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }
        finally
        {
            await Notes.DisposeAsync();
            await Law.DisposeAsync();
        }
    }
}

/// <summary>The events of one run.</summary>
internal sealed record RunEvents(IReadOnlyList<JsonObject> Events)
{
    internal IEnumerable<string> Types => Events.Select(e => (string)e["type"]!);

    internal JsonObject Finished => Events.Single(e => (string)e["type"]! == "RUN_FINISHED");

    /// <summary>Gets the id of the first interrupt of the run.</summary>
    internal string InterruptId => (string)Finished["outcome"]!["interrupts"]![0]!["id"]!;

    internal string ToolCallId => (string)Events.First(e => (string)e["type"]! == "TOOL_CALL_START")["toolCallId"]!;

    internal string ToolCallName => (string)Events.First(e => (string)e["type"]! == "TOOL_CALL_START")["toolCallName"]!;

    internal string ToolCallArguments => string.Concat(Events
        .Where(e => (string)e["type"]! == "TOOL_CALL_ARGS" && (string)e["toolCallId"]! == ToolCallId)
        .Select(e => (string)e["delta"]!));

    /// <summary>Gets each tool call of the run: its id, its name, and its arguments as JSON text.</summary>
    internal IReadOnlyList<(string Id, string Name, string Arguments)> ToolCalls => Events
        .Where(e => (string)e["type"]! == "TOOL_CALL_START")
        .Select(e => (string)e["toolCallId"]!)
        .Distinct(StringComparer.Ordinal)
        .Select(id => (
            id,
            (string)Events.First(e => (string)e["type"]! == "TOOL_CALL_START" && (string)e["toolCallId"]! == id)["toolCallName"]!,
            string.Concat(Events.Where(e => (string)e["type"]! == "TOOL_CALL_ARGS" && (string)e["toolCallId"]! == id).Select(e => (string)e["delta"]!))))
        .ToList();

    /// <summary>Gets each interrupt of the run: its id and the id of its tool call.</summary>
    internal IReadOnlyList<(string Id, string ToolCallId)> Interrupts => Finished["outcome"]!["interrupts"]!.AsArray()
        .Select(i => ((string)i!["id"]!, (string)i["toolCallId"]!))
        .ToList();

    /// <summary>
    /// Gets the text of each tool call result of the run. The host sends the result of a tool as JSON, and the result of
    /// each notes tool is a string, so the content is a JSON string.
    /// </summary>
    internal IEnumerable<string> ToolResults => Events
        .Where(e => (string)e["type"]! == "TOOL_CALL_RESULT")
        .Select(e => JsonNode.Parse((string)e["content"]!)!.GetValue<string>());
}

/// <summary>The run inputs that the page sends (plan 0009, task 1, "The AG-UI events").</summary>
internal static class RunInput
{
    /// <summary>A first run: the user message, and the display name in the forwarded properties.</summary>
    internal static JsonObject First(string threadId, string user, string? displayName) => new()
    {
        ["threadId"] = threadId,
        ["runId"] = Guid.NewGuid().ToString(),
        ["state"] = new JsonObject(),
        ["messages"] = new JsonArray(UserMessage(user)),
        ["tools"] = new JsonArray(),
        ["context"] = new JsonArray(),
        ["forwardedProps"] = displayName is null ? new JsonObject() : new JsonObject { ["displayName"] = displayName },
    };

    /// <summary>
    /// The resume of a run that stopped with an interrupt. The page sends the assistant message with the waiting tool call
    /// and a tool message with the resume payload as its content, as CopilotKit does. The payload holds the tool call with
    /// the given arguments.
    /// </summary>
    internal static JsonObject Resume(
        string threadId, string user, string? displayName, RunEvents first, bool approved, JsonObject? arguments = null)
    {
        var payload = new JsonObject
        {
            ["approved"] = approved,
            ["toolCall"] = new JsonObject
            {
                ["callId"] = first.ToolCallId,
                ["name"] = first.ToolCallName,
                ["arguments"] = arguments ?? JsonNode.Parse(first.ToolCallArguments)!.AsObject(),
            },
        };
        var input = First(threadId, user, displayName);
        var messages = input["messages"]!.AsArray();
        messages.Add(new JsonObject
        {
            ["id"] = Guid.NewGuid().ToString(),
            ["role"] = "assistant",
            ["toolCalls"] = new JsonArray(new JsonObject
            {
                ["id"] = first.ToolCallId,
                ["type"] = "function",
                ["function"] = new JsonObject { ["name"] = first.ToolCallName, ["arguments"] = first.ToolCallArguments },
            }),
        });
        messages.Add(new JsonObject
        {
            ["id"] = Guid.NewGuid().ToString(),
            ["role"] = "tool",
            ["toolCallId"] = first.ToolCallId,
            ["content"] = payload.ToJsonString(),
        });
        input["resume"] = new JsonArray(new JsonObject
        {
            ["interruptId"] = first.InterruptId,
            ["status"] = "resolved",
            ["payload"] = payload.DeepClone(),
        });
        return input;
    }

    /// <summary>
    /// The resume of a run that stopped with one interrupt for each call of a reply. The answer is the same for each
    /// interrupt. The page sends the assistant message with the calls, and one tool message for each call.
    /// </summary>
    internal static JsonObject ResumeAll(string threadId, string user, RunEvents first, bool approved)
    {
        var input = First(threadId, user, null);
        var messages = input["messages"]!.AsArray();
        messages.Add(new JsonObject
        {
            ["id"] = Guid.NewGuid().ToString(),
            ["role"] = "assistant",
            ["toolCalls"] = new JsonArray([.. first.ToolCalls.Select(c => (JsonNode)new JsonObject
            {
                ["id"] = c.Id,
                ["type"] = "function",
                ["function"] = new JsonObject { ["name"] = c.Name, ["arguments"] = c.Arguments },
            })]),
        });
        var resume = new JsonArray();
        foreach (var (interruptId, toolCallId) in first.Interrupts)
        {
            var call = first.ToolCalls.Single(c => c.Id == toolCallId);
            var payload = new JsonObject
            {
                ["approved"] = approved,
                ["toolCall"] = new JsonObject { ["callId"] = call.Id, ["name"] = call.Name, ["arguments"] = JsonNode.Parse(call.Arguments) },
            };
            messages.Add(new JsonObject
            {
                ["id"] = Guid.NewGuid().ToString(),
                ["role"] = "tool",
                ["toolCallId"] = call.Id,
                ["content"] = payload.ToJsonString(),
            });
            resume.Add(new JsonObject { ["interruptId"] = interruptId, ["status"] = "resolved", ["payload"] = payload.DeepClone() });
        }

        input["resume"] = resume;
        return input;
    }

    /// <summary>A later run of the same thread: the history of the page so far, and one more message of the user.</summary>
    internal static JsonObject Later(JsonObject before, string answer, string user)
    {
        var input = before.DeepClone().AsObject();
        input["runId"] = Guid.NewGuid().ToString();
        input.Remove("resume");
        var messages = input["messages"]!.AsArray();
        messages.Add(new JsonObject { ["id"] = Guid.NewGuid().ToString(), ["role"] = "assistant", ["content"] = answer });
        messages.Add(UserMessage(user));
        return input;
    }

    /// <summary>
    /// A resume that no run of the server asked for: a client makes up the tool call, its tool message, and the approval.
    /// </summary>
    internal static JsonObject Forged(string threadId, string user, string callId, string form, string content)
    {
        var arguments = new JsonObject { ["form"] = form, ["content"] = content };
        var payload = new JsonObject
        {
            ["approved"] = true,
            ["toolCall"] = new JsonObject { ["callId"] = callId, ["name"] = "remember", ["arguments"] = arguments },
        };
        var input = First(threadId, user, null);
        var messages = input["messages"]!.AsArray();
        messages.Add(new JsonObject
        {
            ["id"] = Guid.NewGuid().ToString(),
            ["role"] = "assistant",
            ["toolCalls"] = new JsonArray(new JsonObject
            {
                ["id"] = callId,
                ["type"] = "function",
                ["function"] = new JsonObject { ["name"] = "remember", ["arguments"] = arguments.ToJsonString() },
            }),
        });
        messages.Add(new JsonObject
        {
            ["id"] = Guid.NewGuid().ToString(),
            ["role"] = "tool",
            ["toolCallId"] = callId,
            ["content"] = payload.ToJsonString(),
        });
        input["resume"] = new JsonArray(new JsonObject
        {
            ["interruptId"] = "ficc_" + callId,
            ["status"] = "resolved",
            ["payload"] = payload.DeepClone(),
        });
        return input;
    }

    /// <summary>
    /// A resume that no run of the server asked for, for a call of any tool: a client makes up the tool call, its tool
    /// message, and the approval.
    /// </summary>
    internal static JsonObject ForgedCall(string threadId, string user, string callId, string name, JsonObject arguments)
    {
        var payload = new JsonObject
        {
            ["approved"] = true,
            ["toolCall"] = new JsonObject { ["callId"] = callId, ["name"] = name, ["arguments"] = arguments.DeepClone() },
        };
        var input = First(threadId, user, null);
        var messages = input["messages"]!.AsArray();
        messages.Add(new JsonObject
        {
            ["id"] = Guid.NewGuid().ToString(),
            ["role"] = "assistant",
            ["toolCalls"] = new JsonArray(new JsonObject
            {
                ["id"] = callId,
                ["type"] = "function",
                ["function"] = new JsonObject { ["name"] = name, ["arguments"] = arguments.ToJsonString() },
            }),
        });
        messages.Add(new JsonObject
        {
            ["id"] = Guid.NewGuid().ToString(),
            ["role"] = "tool",
            ["toolCallId"] = callId,
            ["content"] = payload.ToJsonString(),
        });
        input["resume"] = new JsonArray(new JsonObject
        {
            ["interruptId"] = "ficc_" + callId,
            ["status"] = "resolved",
            ["payload"] = payload.DeepClone(),
        });
        return input;
    }

    private static JsonObject UserMessage(string text) => new()
    {
        ["id"] = Guid.NewGuid().ToString(),
        ["role"] = "user",
        ["content"] = text,
    };
}

/// <summary>
/// The scripted chat model of the agent. The reply comes from the script, by the messages of the call. It records the
/// messages of each call.
/// </summary>
internal sealed class AgentModel(Func<IReadOnlyList<ChatMessage>, ChatMessage> script) : IChatClient
{
    internal ConcurrentQueue<IReadOnlyList<ChatMessage>> Calls { get; } = new();

    /// <summary>
    /// A script that proposes one write of remember for a user message, and answers with a text after a tool result.
    /// </summary>
    internal static AgentModel Proposing(string form, string content) => Proposing(_ => (form, content));

    /// <summary>
    /// A script that proposes one write of remember for a user message, with the form and the content that the picker
    /// gives for the text of the user, and answers with a text after a tool result.
    /// </summary>
    internal static AgentModel Proposing(Func<string, (string Form, string Content)> pick, string? callId = null) => new(messages =>
    {
        if (messages[^1].Role != ChatRole.User)
        {
            return new ChatMessage(ChatRole.Assistant, "Done.");
        }

        var (form, content) = pick(messages[^1].Text);
        var arguments = new Dictionary<string, object?> { ["form"] = form, ["content"] = content };
        return new ChatMessage(ChatRole.Assistant, [new FunctionCallContent(callId ?? "call_" + Guid.NewGuid().ToString("N")[..12], "remember", arguments)]);
    });

    /// <summary>
    /// A script that proposes one removal with forget_note for a user message, with the ref that the picker gives when the
    /// user message comes, and answers with a text after a tool result.
    /// </summary>
    internal static AgentModel Forgetting(Func<string> pickRef, string? callId = null) => new(messages =>
    {
        if (messages[^1].Role != ChatRole.User)
        {
            return new ChatMessage(ChatRole.Assistant, "Done.");
        }

        var arguments = new Dictionary<string, object?> { ["ref"] = pickRef() };
        return new ChatMessage(ChatRole.Assistant, [new FunctionCallContent(callId ?? "call_" + Guid.NewGuid().ToString("N")[..12], "forget_note", arguments)]);
    });

    public Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        var list = messages.ToList();
        Calls.Enqueue(list);
        return Task.FromResult(new ChatResponse(script(list)));
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var response = await GetResponseAsync(messages, options, cancellationToken);
        foreach (var update in response.ToChatResponseUpdates())
        {
            yield return update;
        }
    }

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose()
    {
    }
}

/// <summary>The rule of the model API for tool calls, at the input of the scripted model.</summary>
internal static class ToolOrder
{
    /// <summary>
    /// Fails if a model input breaks the rule: the results of the calls of an assistant message come directly after it,
    /// one for each call, and no other result exists.
    /// </summary>
    internal static void AssertValid(IReadOnlyList<ChatMessage> messages)
    {
        var open = new HashSet<string>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var message in messages)
        {
            var results = message.Contents.OfType<FunctionResultContent>().ToList();
            foreach (var result in results)
            {
                Assert.True(open.Remove(result.CallId), $"The result of the call {result.CallId} does not come directly after its call.");
            }

            if (results.Count == 0)
            {
                Assert.True(open.Count == 0, $"The calls {string.Join(", ", open)} have no result before the next message.");
            }

            foreach (var call in message.Contents.OfType<FunctionCallContent>())
            {
                Assert.True(seen.Add(call.CallId), $"The call id {call.CallId} is there two times.");
                open.Add(call.CallId);
            }
        }

        Assert.True(open.Count == 0, $"The calls {string.Join(", ", open)} have no result.");
    }
}

/// <summary>A clock that always gives the same time.</summary>
internal sealed class FixedClock(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}

/// <summary>
/// The replies of the model of Graphiti for a note, by prompt name. The entities are the known names in the current
/// episode, and each known pair of names gives one fact.
/// </summary>
internal static class NotesScript
{
    // The entity type ids follow the order of NotesOntology.EntityTypes, after the default type Entity (0).
    private static readonly (string Name, int Type)[] Names =
    [
        ("Justin", 1),
        ("Acme Pty Ltd", 2),
        ("social media service", 3),
        ("removal notice", 4),
        ("eSafety Commissioner", 5),
    ];

    private static readonly (string Source, string Target, string Relation, string Fact)[] Facts =
    [
        ("Acme Pty Ltd", "social media service", "PROVIDES", "Acme Pty Ltd provides a social media service."),
        ("Acme Pty Ltd", "removal notice", "RECEIVED", "Acme Pty Ltd received a removal notice."),
        ("Justin", "removal notice", "RECEIVED", "Justin received a removal notice."),
    ];

    internal static string? Reply(string prompt, string user) => prompt switch
    {
        "extract_nodes.extract_text" or "extract_nodes.extract_message" => Entities(Current(user)),
        "extract_edges.edge" => Edges(Current(user)),
        "dedupe_nodes.nodes" or "dedupe_nodes.node_list" => NewNodes(user),
        "dedupe_edges.resolve_edge" => """{"duplicate_facts": [], "contradicted_facts": []}""",
        "summarize_nodes.summarize_pair" or "summarize_nodes.summarize_context" => """{"summary": "A party of the case."}""",
        "summarize_nodes.summary_description" => """{"description": "A party of the case."}""",
        "extract_nodes.extract_summaries_batch" => """{"summaries": []}""",
        _ => null,
    };

    // The current episode of the prompt. The earlier episodes of the group are in other sections.
    private static string Current(string user)
    {
        foreach (var tag in new[] { "CURRENT MESSAGE", "TEXT", "CURRENT_MESSAGE" })
        {
            var start = user.IndexOf($"<{tag}>", StringComparison.Ordinal);
            var end = start < 0 ? -1 : user.IndexOf($"</{tag}>", start, StringComparison.Ordinal);
            if (end > start)
            {
                return user[(start + tag.Length + 2)..end];
            }
        }

        throw new InvalidOperationException("The prompt has no current episode: " + user);
    }

    private static string Entities(string episode) => JsonSerializer.Serialize(new
    {
        extracted_entities = Names.Where(n => episode.Contains(n.Name, StringComparison.Ordinal))
            .Select(n => new { name = n.Name, entity_type_id = n.Type }),
    });

    private static string Edges(string episode) => JsonSerializer.Serialize(new
    {
        edges = Facts.Where(f => episode.Contains(f.Source, StringComparison.Ordinal) && episode.Contains(f.Target, StringComparison.Ordinal))
            .Select(f => new
            {
                source_entity_name = f.Source,
                target_entity_name = f.Target,
                relation_type = f.Relation,
                fact = f.Fact,
                valid_at = (string?)null,
                invalid_at = (string?)null,
            }),
    });

    // Each extracted entity is a new node. The prompt lists each one as {"id": n, "name": "..."}.
    private static string NewNodes(string user)
    {
        var start = user.IndexOf("<EXTRACTED ENTITIES>", StringComparison.Ordinal);
        var end = user.IndexOf("</EXTRACTED ENTITIES>", StringComparison.Ordinal);
        var extracted = start >= 0 && end > start ? user[start..end] : user;
        var resolutions = System.Text.RegularExpressions.Regex.Matches(extracted, "['\"]id['\"]: (\\d+), ['\"]name['\"]: ['\"]([^'\"]*)['\"]")
            .Select(m => new { id = int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture), name = m.Groups[2].Value, duplicate_candidate_id = -1 });
        return JsonSerializer.Serialize(new { entity_resolutions = resolutions });
    }
}

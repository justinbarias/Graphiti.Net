namespace Quickstart;

using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using AGUI.Server;
using Microsoft.Extensions.AI;

/// <summary>
/// The parts of the tool approval path that make the history of an AG-UI client fit the agent framework
/// (plan 0009, task 1, "What the server needs"). The behaviour depends on Microsoft.Agents.AI 1.28.0 and on the AG-UI
/// hosting package at its pinned preview version.
/// </summary>
internal static class ApprovalHistory
{
    /// <summary>
    /// Cleans the message list of a run before the function invoking client gets it. The history of an AG-UI client does
    /// not fit the approval flow of the agent framework:
    /// 1. The client sends the assistant message with the tool call that waits for approval. CopilotKit also sends a tool
    ///    message for that call, with the resume payload as its content.
    /// 2. The agent framework adds the same call again: as an approval request and response (a resume), or as a response
    ///    with approved = false (a run with no answer). The function invoking client makes the call and its result from
    ///    them.
    /// 3. After the resume, the client holds the call two times and two results: its payload and the real result.
    /// The model API refuses a call id two times, a call with no result, and a result with no call. So a call that has an
    /// approval content in this run loses its client copies, and each other call id keeps its first call and its last
    /// result.
    /// </summary>
    /// <param name="messages">The messages of the run.</param>
    /// <returns>The cleaned messages. A message that keeps all its contents is the same object.</returns>
    public static List<ChatMessage> Clean(IReadOnlyList<ChatMessage> messages)
    {
        var pending = messages.SelectMany(m => m.Contents)
            .Select(c => c switch { ToolApprovalRequestContent r => r.ToolCall, ToolApprovalResponseContent r => r.ToolCall, _ => null })
            .OfType<FunctionCallContent>().Select(c => c.CallId).ToHashSet(StringComparer.Ordinal);
        var lastResult = new Dictionary<string, FunctionResultContent>(StringComparer.Ordinal);
        foreach (var result in messages.SelectMany(m => m.Contents).OfType<FunctionResultContent>())
        {
            lastResult[result.CallId] = result;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var cleaned = new List<ChatMessage>();
        foreach (var message in messages)
        {
            var contents = message.Contents.Where(c => c switch
            {
                FunctionCallContent f => !pending.Contains(f.CallId) && seen.Add(f.CallId),
                FunctionResultContent f => !pending.Contains(f.CallId) && ReferenceEquals(lastResult[f.CallId], f),
                _ => true,
            }).ToList();
            if (contents.Count == message.Contents.Count)
            {
                cleaned.Add(message);
            }
            else if (contents.Count > 0)
            {
                cleaned.Add(new ChatMessage(message.Role, contents) { MessageId = message.MessageId, AuthorName = message.AuthorName });
            }
        }

        return cleaned;
    }

    /// <summary>The tool result that the model gets for an approval that the server does not know.</summary>
    public const string UnknownApprovalText = "The server has no record of this proposal. Nothing was saved. Tell the user, and propose the note again if the user still wants it.";

    /// <summary>
    /// Makes each approval of the run an approval of a call that the model of this server proposed in this thread.
    /// The resume of the page carries the tool call with its arguments, and the agent framework 1.28.0 runs the call that
    /// the approval content carries. With the cleanup of the history, a client can thus make up a call, a result, and an
    /// approval, and the tool runs (the review of the first slice of plan 0009). So the server keeps each proposal:
    /// 1. An approval of a call that the record has gets the recorded call, with the arguments of the model.
    /// 2. An answer of the user takes its call out of the record, so the same answer counts one time.
    /// 3. An approval of a call that the record does not have is removed. The page copy of the call then keeps a result,
    ///    and no tool runs. A call that the record never had gets a result that says so.
    /// </summary>
    /// <param name="messages">The messages of the run.</param>
    /// <param name="proposals">The calls that the model proposed.</param>
    /// <param name="thread">The id of the AG-UI thread of the run.</param>
    /// <returns>The messages. A message that keeps all its contents is the same object.</returns>
    public static List<ChatMessage> Rebind(IReadOnlyList<ChatMessage> messages, ProposedCalls proposals, string thread)
    {
        // The answers first: each one takes its call. A request of the same run then gets the same call.
        var taken = new Dictionary<string, FunctionCallContent>(StringComparer.Ordinal);
        var unknown = new HashSet<string>(StringComparer.Ordinal);
        foreach (var response in messages.SelectMany(m => m.Contents).OfType<ToolApprovalResponseContent>())
        {
            if (response.ToolCall is not FunctionCallContent call || taken.ContainsKey(call.CallId))
            {
                continue;
            }

            if (proposals.Take(thread, call.CallId) is { } proposed)
            {
                taken[call.CallId] = proposed;
            }
            else if (!proposals.WasAnswered(thread, call.CallId))
            {
                unknown.Add(call.CallId);
            }
        }

        var rebound = new List<ChatMessage>();
        foreach (var message in messages)
        {
            var contents = new List<AIContent>();
            foreach (var content in message.Contents)
            {
                switch (content)
                {
                    case ToolApprovalRequestContent { ToolCall: FunctionCallContent call } request:
                        if ((taken.GetValueOrDefault(call.CallId) ?? proposals.Find(thread, call.CallId)) is { } requested)
                        {
                            contents.Add(new ToolApprovalRequestContent(request.RequestId, Copy(requested)));
                        }

                        break;
                    case ToolApprovalResponseContent { ToolCall: FunctionCallContent call } response:
                        if (taken.TryGetValue(call.CallId, out var answered))
                        {
                            contents.Add(new ToolApprovalResponseContent(response.RequestId, response.Approved, Copy(answered)) { Reason = response.Reason });
                        }

                        break;
                    case ToolApprovalRequestContent or ToolApprovalResponseContent:
                        // An approval of something other than a function call: this server has no such tool.
                        break;
                    case FunctionResultContent result when unknown.Contains(result.CallId):
                        contents.Add(new FunctionResultContent(result.CallId, UnknownApprovalText));
                        break;
                    default:
                        contents.Add(content);
                        break;
                }
            }

            if (contents.SequenceEqual(message.Contents))
            {
                rebound.Add(message);
            }
            else if (contents.Count > 0)
            {
                rebound.Add(new ChatMessage(message.Role, contents) { MessageId = message.MessageId, AuthorName = message.AuthorName });
            }
        }

        return rebound;
    }

    /// <summary>The id of the AG-UI thread of a model call, or an empty text for a call with no run input.</summary>
    /// <param name="options">The options of the call.</param>
    /// <returns>The thread id.</returns>
    public static string ThreadOf(ChatOptions? options) =>
        options is not null && options.TryGetRunAgentInput(out var input) && input is not null ? input.ThreadId ?? string.Empty : string.Empty;

    private static FunctionCallContent Copy(FunctionCallContent call) =>
        new(call.CallId, call.Name, call.Arguments is null ? null : new Dictionary<string, object?>(call.Arguments));

    /// <summary>
    /// The calls that the model proposed and that wait for the answer of the user, by thread and call id. The record is
    /// in memory: a call with no answer stays until the server stops, as in the session store, and a restart of the server
    /// forgets each open proposal.
    /// </summary>
    internal sealed class ProposedCalls
    {
        private readonly ConcurrentDictionary<(string Thread, string CallId), FunctionCallContent> _open = new();
        private readonly ConcurrentDictionary<(string Thread, string CallId), bool> _answered = new();

        /// <summary>Records the calls of one reply of the model.</summary>
        /// <param name="thread">The thread of the run.</param>
        /// <param name="calls">The calls of the reply.</param>
        public void Record(string thread, IEnumerable<FunctionCallContent> calls)
        {
            foreach (var call in calls)
            {
                _open[(thread, call.CallId)] = Copy(call);
                _answered.TryRemove((thread, call.CallId), out _);
            }
        }

        /// <summary>Gives the open call with this id, or null.</summary>
        /// <param name="thread">The thread of the run.</param>
        /// <param name="callId">The call id.</param>
        /// <returns>The call of the model, or null.</returns>
        public FunctionCallContent? Find(string thread, string callId) =>
            _open.TryGetValue((thread, callId), out var proposed) ? proposed : null;

        /// <summary>Takes the open call with this id out of the record, for the answer of the user. A second take gives null.</summary>
        /// <param name="thread">The thread of the run.</param>
        /// <param name="callId">The call id.</param>
        /// <returns>The call of the model, or null.</returns>
        public FunctionCallContent? Take(string thread, string callId)
        {
            if (!_open.TryRemove((thread, callId), out var proposed))
            {
                return null;
            }

            _answered[(thread, callId)] = true;
            return proposed;
        }

        /// <summary>Says whether the user already answered this call. The history of the page then has its real state.</summary>
        /// <param name="thread">The thread of the run.</param>
        /// <param name="callId">The call id.</param>
        /// <returns>True for a call that had an answer.</returns>
        public bool WasAnswered(string thread, string callId) => _answered.ContainsKey((thread, callId));
    }

    /// <summary>
    /// A chat client that records the calls that the model proposes. It sits below the function invoking client, so it
    /// sees each reply of the model. The function invoking client asks for an approval of each call of a reply that has
    /// one call of a tool with approval, so the record takes each call of such a reply.
    /// </summary>
    /// <param name="inner">The chat client of the model.</param>
    /// <param name="proposals">The record.</param>
    internal sealed class ProposalChatClient(IChatClient inner, ProposedCalls proposals) : DelegatingChatClient(inner)
    {
        /// <inheritdoc/>
        public override async Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            var response = await base.GetResponseAsync(messages, options, cancellationToken);
            Record(response.Messages.SelectMany(m => m.Contents).OfType<FunctionCallContent>().ToList(), options);
            return response;
        }

        /// <inheritdoc/>
        public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            // The record is complete before the stream ends, so the function invoking client finds each call in it.
            var calls = new List<FunctionCallContent>();
            await foreach (var update in base.GetStreamingResponseAsync(messages, options, cancellationToken))
            {
                calls.AddRange(update.Contents.OfType<FunctionCallContent>());
                yield return update;
            }

            Record(calls, options);
        }

        private void Record(List<FunctionCallContent> calls, ChatOptions? options)
        {
            var approval = options?.Tools?.OfType<ApprovalRequiredAIFunction>().Select(t => t.Name).ToHashSet(StringComparer.Ordinal) ?? [];
            if (calls.Any(c => approval.Contains(c.Name)))
            {
                proposals.Record(ThreadOf(options), calls);
            }
        }
    }

    /// <summary>
    /// A chat client that binds the approvals of the run to the calls of the model (<see cref="Rebind"/>) and cleans the
    /// message list (<see cref="Clean"/>). It must sit above the function invoking client, because that client makes the
    /// call and the result of an approved call.
    /// </summary>
    /// <param name="inner">The function invoking client.</param>
    /// <param name="proposals">The calls that the model proposed.</param>
    internal sealed class CleanupChatClient(IChatClient inner, ProposedCalls proposals) : DelegatingChatClient(inner)
    {
        /// <inheritdoc/>
        public override Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            base.GetResponseAsync(Clean(Rebind([.. messages], proposals, ThreadOf(options))), options, cancellationToken);

        /// <inheritdoc/>
        public override IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            base.GetStreamingResponseAsync(Clean(Rebind([.. messages], proposals, ThreadOf(options))), options, cancellationToken);
    }

    /// <summary>
    /// A chat history provider that stores nothing: the AG-UI client sends the whole conversation in each run. With the
    /// default provider, the session adds its own copy, each message is there two times, and a resume fails. The session
    /// then holds only the state of the agent framework, for example the pending approval requests.
    /// </summary>
    internal sealed class ClientHistoryProvider : Microsoft.Agents.AI.ChatHistoryProvider
    {
        /// <inheritdoc/>
        protected override ValueTask<IEnumerable<ChatMessage>> ProvideChatHistoryAsync(InvokingContext context, CancellationToken cancellationToken = default) =>
            new(Array.Empty<ChatMessage>());

        /// <inheritdoc/>
        protected override ValueTask StoreChatHistoryAsync(InvokedContext context, CancellationToken cancellationToken = default) => default;
    }
}

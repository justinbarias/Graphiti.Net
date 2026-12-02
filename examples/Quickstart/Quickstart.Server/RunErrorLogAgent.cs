namespace Quickstart;

using System.Runtime.CompilerServices;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;

/// <summary>
/// Logs the cause of each run error. The AG-UI host answers an error with the event RUN_ERROR and a general text, and it
/// writes no log. This agent sits around the agent of the server, so it sees each exception of a run. It logs the type,
/// the message, and the stack, and it throws the exception again, so the host still answers RUN_ERROR.
/// </summary>
/// <param name="inner">The agent of the server.</param>
/// <param name="logger">The logger.</param>
internal sealed class RunErrorLogAgent(AIAgent inner, ILogger logger) : DelegatingAIAgent(inner)
{
    /// <inheritdoc/>
    protected override async Task<AgentResponse> RunCoreAsync(
        IEnumerable<ChatMessage> messages, AgentSession? session = null, AgentRunOptions? options = null, CancellationToken cancellationToken = default)
    {
        try
        {
            return await base.RunCoreAsync(messages, session, options, cancellationToken);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            Log(error);
            throw;
        }
    }

    /// <inheritdoc/>
    protected override async IAsyncEnumerable<AgentResponseUpdate> RunCoreStreamingAsync(
        IEnumerable<ChatMessage> messages,
        AgentSession? session = null,
        AgentRunOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        // A yield cannot be in a try block with a catch clause, so the loop moves the enumerator by hand.
        var updates = base.RunCoreStreamingAsync(messages, session, options, cancellationToken).GetAsyncEnumerator(cancellationToken);
        await using (updates.ConfigureAwait(false))
        {
            while (true)
            {
                try
                {
                    if (!await updates.MoveNextAsync())
                    {
                        break;
                    }
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    Log(error);
                    throw;
                }

                yield return updates.Current;
            }
        }
    }

    // The web project has two generators of logger messages (the shared framework and the package), so the class
    // defines its message with LoggerMessage.Define. The exception adds the stack to the log.
    private static readonly Action<ILogger, string?, string, Exception?> LogRunFailed =
        LoggerMessage.Define<string?, string>(LogLevel.Error, new EventId(1, "RunFailed"), "The agent run failed: {Type}: {Message}");

    // A canceled run is no error, so it is not logged.
    private void Log(Exception error) => LogRunFailed(logger, error.GetType().FullName, error.Message, error);
}

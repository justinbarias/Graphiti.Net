// The log line with the cause of a run error. The AG-UI host answers RUN_ERROR with a general text and logs nothing.
namespace Quickstart.Tests;

using System.Collections.Concurrent;
using Graphiti.E2E.Tests;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

[Collection(Neo4jFixtureGroup.Name)]
public sealed class RunErrorLogTests
{
    [Fact]
    public async Task A_run_error_logs_the_type_the_message_and_the_stack()
    {
        var ct = TestContext.Current.CancellationToken;
        var logs = new LogCapture();
        var model = new AgentModel(_ => throw new InvalidOperationException("The scripted model failed."));
        await using var server = await NotesServer.StartAsync(model, services => services.AddSingleton<ILoggerProvider>(logs));

        var run = await server.RunAsync(RunInput.First(Guid.NewGuid().ToString(), "hello", null), ct);

        Assert.Contains("RUN_ERROR", run.Types);
        var entry = Assert.Single(logs.Entries, e => e.Level == LogLevel.Error && e.Category == "Quickstart.Agent");
        Assert.Equal("The agent run failed: System.InvalidOperationException: The scripted model failed.", entry.Message);
        Assert.IsType<InvalidOperationException>(entry.Error);
        Assert.Contains(nameof(AgentModel), entry.Error!.StackTrace, StringComparison.Ordinal);
    }

    private sealed class LogCapture : ILoggerProvider
    {
        internal ConcurrentQueue<(string Category, LogLevel Level, string Message, Exception? Error)> Entries { get; } = new();

        public ILogger CreateLogger(string categoryName) => new Logger(this, categoryName);

        public void Dispose()
        {
        }

        private sealed class Logger(LogCapture capture, string category) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                capture.Entries.Enqueue((category, logLevel, formatter(state, exception), exception));
        }
    }
}

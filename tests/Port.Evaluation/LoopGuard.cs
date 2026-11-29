// The time limit that a test of the search units and of the decorators puts on a body that runs on the scheduler
// (port/RULES.md, R25). The E2E project links this file.
namespace Graphiti.Port.Evaluation;

using Graphiti.PyCompat;

// A time limit for a body that runs on the scheduler (R25). [Fact(Timeout)] cannot end a test whose body blocks the one
// thread of the scheduler: xunit waits for the test, and each later test queues behind the blocked thread, so a
// blocking call in ported code hangs the whole run. The guard waits for the body with a limit, and it ends the process
// with a message if the scheduler does not answer after the limit, so that the run fails and does not hang.
internal static class LoopGuard
{
    private static readonly Lock Gate = new();

    // The count of the guarded bodies that have not ended, in all test classes. A body that passes its limit stays in
    // the count until it ends, because it can still take turns of the scheduler.
    private static int inFlight;

    // True while a body of RunAloneAsync has not ended.
    private static bool alone;

    // A test with a fake at each boundary ends in a few milliseconds, so its limit is 4 seconds. A test on a real
    // database gives a larger limit, because a slow server is not a blocked scheduler.
    internal static Task<T> RunAsync<T>(Func<Task<T>> body, double seconds = 4) => RunAsync(body, seconds, exclusive: false);

    // A body that holds the scheduler for one long turn, for example a body that fills the digest cache of delta. All
    // test classes share the one scheduler thread, so each body of another test waits behind that turn, and its own
    // limit of 4 seconds can end on a slow machine. Such a body runs alone: its class is in a test collection with
    // DisableParallelization = true. The guard fails this test if another guarded body has not ended, and it fails
    // each test that enters the guard before this body ends. The body has no await, so it is one turn.
    internal static Task<T> RunAloneAsync<T>(Func<T> body, double seconds = 30) =>
        RunAsync(() => Task.FromResult(body()), seconds, exclusive: true);

    internal static async Task RunAloneAsync(Action body, double seconds = 30) =>
        await RunAloneAsync<object?>(
            () =>
            {
                body();
                return null;
            },
            seconds);

    private static async Task<T> RunAsync<T>(Func<Task<T>> body, double seconds, bool exclusive)
    {
        Enter(exclusive);

        // The body leaves the count on the scheduler when it ends, before its task ends. So the count is exact when
        // the awaiter of this call resumes, and a body that passes the limit stays in the count.
        var task = Asyncio.Run(async () =>
        {
            try
            {
                return await body();
            }
            finally
            {
                Exit(exclusive);
            }
        });
        try
        {
            return await task.WaitAsync(TimeSpan.FromSeconds(seconds));
        }
        catch (TimeoutException)
        {
            try
            {
                await Asyncio.Run(() => Task.CompletedTask).WaitAsync(TimeSpan.FromSeconds(1));
            }
            catch (TimeoutException)
            {
                Environment.FailFast("The scheduler of the port is blocked: a call in ported code blocks its thread (R8, R25).");
            }

            throw;
        }
    }

    private static void Enter(bool exclusive)
    {
        lock (Gate)
        {
            if (alone)
            {
                Assert.Fail(
                    "Another test holds the scheduler for a long turn (LoopGuard.RunAloneAsync), and this test entered the guard before that turn ended. "
                    + "The class of that test must be in a test collection with DisableParallelization = true (R25).");
            }

            if (exclusive && inFlight != 0)
            {
                Assert.Fail(
                    $"A test that holds the scheduler for a long turn must run alone, and {inFlight} other guarded bodies have not ended. "
                    + "Put its class in a test collection with DisableParallelization = true (R25).");
            }

            inFlight++;
            alone = exclusive;
        }
    }

    private static void Exit(bool exclusive)
    {
        lock (Gate)
        {
            inFlight--;
            if (exclusive)
            {
                alone = false;
            }
        }
    }

    internal static async Task RunAsync(Func<Task> body, double seconds = 4) =>
        await RunAsync<object?>(
            async () =>
            {
                await body();
                return null;
            },
            seconds);
}

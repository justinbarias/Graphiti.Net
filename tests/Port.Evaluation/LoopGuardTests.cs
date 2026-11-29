// Tests of the rule of LoopGuard for a body that holds the scheduler for a long turn (port/RULES.md, R25).
namespace Graphiti.Port.Evaluation;

using Xunit.Sdk;

// The tests keep a guarded body in flight on purpose, and one holds the scheduler thread. So the class runs alone, as a
// class with a long turn does.
[CollectionDefinition(nameof(LoopGuardTests), DisableParallelization = true)]
public class LoopGuardIsolation
{
}

[Collection(nameof(LoopGuardTests))]
public class LoopGuardTests
{
    [Fact(Timeout = 5000)]
    public async Task A_long_turn_does_not_start_while_another_guarded_body_is_in_flight()
    {
        var gate = new TaskCompletionSource();
        var first = LoopGuard.RunAsync(() => gate.Task);

        var failure = await Assert.ThrowsAsync<FailException>(() => LoopGuard.RunAloneAsync(() => { }));
        Assert.Contains("1 other guarded bodies have not ended", failure.Message);

        gate.SetResult();
        await first.WaitAsync(TestContext.Current.CancellationToken);
        await LoopGuard.RunAloneAsync(() => { });
    }

    [Fact(Timeout = 5000)]
    public async Task A_test_that_enters_the_guard_during_a_long_turn_fails_with_the_reason()
    {
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var longTurn = LoopGuard.RunAloneAsync(() =>
        {
            started.Set();
            release.Wait(TestContext.Current.CancellationToken);
        });
        started.Wait(TestContext.Current.CancellationToken);

        try
        {
            var failure = await Assert.ThrowsAsync<FailException>(() => LoopGuard.RunAsync(() => Task.CompletedTask));
            Assert.Contains("Another test holds the scheduler for a long turn", failure.Message);
        }
        finally
        {
            release.Set();
        }

        await longTurn;
        await LoopGuard.RunAsync(() => Task.CompletedTask);
    }

    // The guard stops its wait at the limit, and the body lives on. It stays in the count until it ends.
    [Fact(Timeout = 5000)]
    public async Task A_body_that_passes_its_limit_stays_in_flight_until_it_ends()
    {
        var never = new TaskCompletionSource();
        await Assert.ThrowsAsync<TimeoutException>(() => LoopGuard.RunAsync(() => never.Task, seconds: 0.05));

        await Assert.ThrowsAsync<FailException>(() => LoopGuard.RunAloneAsync(() => { }));

        // SetResult queues the rest of the first body on the scheduler. The next body runs after it.
        never.SetResult();
        await LoopGuard.RunAsync(() => Task.CompletedTask).WaitAsync(TestContext.Current.CancellationToken);
        await LoopGuard.RunAloneAsync(() => { });
    }
}

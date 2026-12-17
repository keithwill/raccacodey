using Raccacodey.Agent.Sessions;

namespace Raccacodey.Agent.Tests.Sessions;

public class ChatRunSlotTests
{
    private readonly Lock _gate = new();

    [Test]
    public void ANewSlotCanStart()
    {
        var slot = new ChatRunSlot(_gate);

        Assert.Multiple(() =>
        {
            Assert.That(slot.CanStart, Is.True);
            Assert.That(slot.IsRunning, Is.False);
            Assert.That(slot.StopAsync().IsCompleted, Is.True);
        });
    }

    [Test]
    public async Task ARunCountsUntilItEnds()
    {
        var slot = new ChatRunSlot(_gate);
        var result = new TaskCompletionSource<int>();

        var run = Start(slot, _ => result.Task);

        Assert.Multiple(() =>
        {
            Assert.That(slot.IsRunning, Is.True);
            Assert.That(slot.CanStart, Is.False);
            Assert.That(() => Start(slot, _ => Task.FromResult(0)), Throws.InvalidOperationException);
        });

        result.SetResult(7);
        Assert.That(await run, Is.EqualTo(7));
        // The run ends the slot itself, which it hasn't done here.
        Assert.That(slot.IsRunning, Is.True);

        lock (_gate) slot.End();
        Assert.That(slot.CanStart, Is.True);
    }

    [Test]
    public async Task StoppingCancelsTheRunAndReturnsItsTask()
    {
        var slot = new ChatRunSlot(_gate);
        var run = Start(slot, UntilCancelledAsync);

        var stopped = slot.StopAsync();
        var wasCancelled = await run;

        Assert.Multiple(() =>
        {
            Assert.That(stopped, Is.SameAs(run));
            Assert.That(wasCancelled, Is.True);
            Assert.That(slot.IsStopRequested, Is.True);
        });
    }

    [Test]
    public async Task AStopAfterTheEndCancelsNothing()
    {
        var slot = new ChatRunSlot(_gate);
        var run = Start(slot, _ => Task.FromResult(true));
        await run;
        lock (_gate) slot.End();

        Assert.Multiple(() =>
        {
            Assert.That(slot.StopAsync(), Is.SameAs(run));
            Assert.That(slot.IsStopRequested, Is.False);
        });
    }

    [Test]
    public void AClosedSlotDoesntStartUntilReopened()
    {
        var slot = new ChatRunSlot(_gate);

        slot.Close();

        Assert.Multiple(() =>
        {
            Assert.That(slot.IsClosed, Is.True);
            Assert.That(slot.CanStart, Is.False);
            Assert.That(() => Start(slot, _ => Task.FromResult(0)), Throws.InvalidOperationException);
        });

        slot.Reopen();
        Assert.That(slot.CanStart, Is.True);
    }

    [Test]
    public async Task ARunWithoutAResultCanBeStoppedToo()
    {
        var slot = new ChatRunSlot(_gate);
        Task run;
        lock (_gate) run = slot.Start(async token => { await UntilCancelledAsync(token); });

        await slot.StopAsync();

        Assert.That(run.IsCompletedSuccessfully, Is.True);
    }

    private Task<T> Start<T>(ChatRunSlot slot, Func<CancellationToken, Task<T>> run)
    {
        lock (_gate) return slot.Start(run);
    }

    private static async Task<bool> UntilCancelledAsync(CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return false;
        }
        catch (OperationCanceledException)
        {
            return true;
        }
    }
}

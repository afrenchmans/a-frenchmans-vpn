using VpnClient.Service.Checking;

namespace VpnClient.Stage6.Tests;

public sealed class ServerCheckGateTests
{
    [Fact]
    public async Task HighPriorityWaiterRunsBeforeQueuedBackgroundWaiters()
    {
        using var gate = new ServerCheckGate();
        var order = new List<string>();
        var holderStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseHolder = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var holder = gate.RunAsync(async _ =>
        {
            holderStarted.SetResult();
            await releaseHolder.Task;
            return 0;
        });
        await holderStarted.Task;

        var background1 = gate.RunAsync(_ =>
        {
            lock (order)
            {
                order.Add("background1");
            }

            return Task.FromResult(1);
        });
        var background2 = gate.RunAsync(_ =>
        {
            lock (order)
            {
                order.Add("background2");
            }

            return Task.FromResult(2);
        });
        var foreground = gate.RunForegroundAsync(
            _ =>
            {
                lock (order)
                {
                    order.Add("foreground");
                }

                return Task.FromResult(3);
            });

        releaseHolder.SetResult();
        await Task.WhenAll(holder, background1, background2, foreground);

        Assert.Equal(["foreground", "background1", "background2"], order);
    }

    [Fact]
    public async Task CancelledHighPriorityWaiterReleasesItsPlaceWithoutBlockingBackgroundWork()
    {
        using var gate = new ServerCheckGate();
        var holderStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseHolder = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var holder = gate.RunAsync(async _ =>
        {
            holderStarted.SetResult();
            await releaseHolder.Task;
            return 0;
        });
        await holderStarted.Task;

        var background = gate.RunAsync(_ => Task.FromResult(1));
        using var cancellation = new CancellationTokenSource();
        var cancelled = gate.RunForegroundAsync(_ => Task.FromResult(2), cancellation.Token);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);

        releaseHolder.SetResult();
        Assert.Equal(0, await holder);
        Assert.Equal(1, await background);
    }
}

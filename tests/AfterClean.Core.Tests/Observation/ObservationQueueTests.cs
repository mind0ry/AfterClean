using AfterClean.Core.Candidates;
using AfterClean.Core.Observation;

namespace AfterClean.Core.Tests.Observation;

public class ObservationQueueTests
{
    private readonly ObservationEpoch _epoch = new();

    [Fact]
    public async Task A12_overflow_drops_without_blocking_and_invalidates_earlier_observations()
    {
        var queue = new ObservationQueue<int>(_epoch, capacity: 2);
        var before = _epoch.Stamp();
        Assert.True(queue.TryPublish(1));
        Assert.True(queue.TryPublish(2));
        Assert.True(before.IsCurrent);
        Assert.False(queue.TakeLoss());

        Assert.False(queue.TryPublish(3));

        Assert.False(before.IsCurrent);
        Assert.True(await queue.WaitAsync(default));
        Assert.True(queue.TakeLoss());
        Assert.False(queue.TakeLoss());
        Assert.True(queue.TryRead(out var first));
        Assert.True(queue.TryRead(out var second));
        Assert.False(queue.TryRead(out _));
        Assert.Equal((1, 2), (first, second));
    }

    [Fact]
    public async Task A12_loss_wakes_the_worker_when_the_queue_is_empty()
    {
        var queue = new ObservationQueue<int>(_epoch);
        var waiting = queue.WaitAsync(default).AsTask();
        Assert.False(waiting.IsCompleted);

        queue.ReportLoss();

        Assert.True(await waiting.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.True(queue.TakeLoss());
    }

    [Fact]
    public async Task A12_waiting_ends_on_cancellation_and_completion()
    {
        var queue = new ObservationQueue<int>(_epoch);
        using var cancel = new CancellationTokenSource();
        var waiting = queue.WaitAsync(cancel.Token).AsTask();
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);

        queue.Complete();
        Assert.False(await queue.WaitAsync(default));
    }
}

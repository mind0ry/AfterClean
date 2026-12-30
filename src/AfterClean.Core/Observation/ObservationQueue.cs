using System.Diagnostics.CodeAnalysis;
using System.Threading.Channels;
using AfterClean.Core.Candidates;

namespace AfterClean.Core.Observation;

/// <summary>
/// Bounded queue between observers and one worker. Producers never wait: when it is full the
/// event is dropped, the epoch is invalidated, and the worker is woken to rescan.
/// </summary>
/// <remarks>
/// Worker loop: while <see cref="WaitAsync"/> is true, first check <see cref="TakeLoss"/>, then
/// call <see cref="TryRead"/> until it is false.
/// </remarks>
public sealed class ObservationQueue<T>(ObservationEpoch epoch, int capacity = ObservationQueue<T>.DefaultCapacity)
{
    public const int DefaultCapacity = 512;

    private readonly Channel<T> _items = Channel.CreateBounded<T>(
        new BoundedChannelOptions(capacity) { FullMode = BoundedChannelFullMode.Wait });

    // Separate from the items, so that a loss wakes the worker even when the queue is empty.
    private readonly Channel<bool> _signal = Channel.CreateBounded<bool>(
        new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });

    private int _lost;

    public bool TryPublish(T item)
    {
        if (!_items.Writer.TryWrite(item))
        {
            ReportLoss();
            return false;
        }

        _signal.Writer.TryWrite(true);
        return true;
    }

    /// <summary>Also call this when an observer reports that it missed events itself.</summary>
    public void ReportLoss()
    {
        epoch.Invalidate();
        Interlocked.Exchange(ref _lost, 1);
        _signal.Writer.TryWrite(true);
    }

    /// <summary>True once per loss; the worker must then reconcile with what is on disk.</summary>
    public bool TakeLoss() => Interlocked.Exchange(ref _lost, 0) == 1;

    public bool TryRead([MaybeNullWhen(false)] out T item) => _items.Reader.TryRead(out item);

    /// <summary>Waits for an event or a loss. False after <see cref="Complete"/>.</summary>
    public async ValueTask<bool> WaitAsync(CancellationToken cancellationToken)
    {
        while (await _signal.Reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false))
        {
            if (_signal.Reader.TryRead(out _))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Waits at most this long, for a worker that also has periodic work.</summary>
    public async ValueTask WaitAsync(TimeSpan limit, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(limit);
        try
        {
            await WaitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
        }
    }

    public void Complete()
    {
        _items.Writer.TryComplete();
        _signal.Writer.TryComplete();
    }
}

using AfterClean.Core.Archives;
using AfterClean.Core.Candidates;
using AfterClean.Core.Installers;
using AfterClean.Core.Observation;

namespace AfterClean.Core.Monitoring;

public interface IDownloadSource
{
    bool IsDown { get; }

    void Start();

    bool TryRestart();

    /// <summary>Goes down if the folder was moved or replaced, which causes no event.</summary>
    void CheckFolder();

    IReadOnlyList<string> Scan();
}

public interface IMsiEventSource
{
    bool IsDown { get; }

    bool TryStart();
}

/// <summary>
/// Runs the background loops that move events from the observers to the detection modules. An
/// unexpected error ends everything in progress (files are kept) and the loop goes on.
/// </summary>
public sealed class DownloadMonitor(
    ObservationEpoch epoch,
    IDownloadSource downloadSource,
    ObservationQueue<DownloadEvent> downloadEvents,
    IMsiEventSource? msiSource,
    ObservationQueue<MsiEvent>? msiEvents,
    DownloadTracker downloads,
    MsiInstallDetector? installs,
    ArchiveExtractionDetector extractions,
    Action<Candidate> onEnded,
    Action<Exception> onError,
    TimeSpan? minScanInterval = null,
    ExeInstallDetector? exeInstalls = null) : IAsyncDisposable
{
    private static readonly TimeSpan Tick = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan RestartInterval = TimeSpan.FromSeconds(10);

    /// <summary>A long burst of changes must not cause one scan after another.</summary>
    private readonly TimeSpan _minScanInterval = minScanInterval ?? TimeSpan.FromSeconds(10);
    private long? _scannedAt;

    private readonly CancellationTokenSource _stop = new();
    private Task _loops = Task.CompletedTask;
    private bool _disposed;

    public bool IsPaused { get; private set; }

    public bool IsDown => downloadSource.IsDown || msiSource is { IsDown: true };

    public void Start()
    {
        // Watch first, then scan, so that nothing falls in between.
        downloadSource.Start();
        downloads.Reconcile(downloadSource.Scan());
        msiSource?.TryStart();
        var stop = _stop.Token;
        _loops = Task.WhenAll(
            Task.Run(() => RunAsync(HandleDownloadsAsync, stop), CancellationToken.None),
            Task.Run(() => RunAsync(HandleInstallsAsync, stop), CancellationToken.None),
            Task.Run(() => RunAsync(HandleExtractionsAsync, stop), CancellationToken.None),
            Task.Run(() => RunAsync(HandleExeFilesAsync, stop), CancellationToken.None),
            Task.Run(() => RunAsync(HousekeepAsync, stop), CancellationToken.None));
    }

    /// <summary>Ends everything in progress. What happens while paused is never suggested later.</summary>
    public void Pause()
    {
        epoch.Suspend(this);
        IsPaused = true;
    }

    public void Resume()
    {
        epoch.Resume(this);
        IsPaused = false;
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        await _stop.CancelAsync().ConfigureAwait(false);
        await _loops.ConfigureAwait(false);
        _stop.Dispose();
        ReportEnded(); // For example a file recycled just before the app exits.
    }

    private async Task RunAsync(Func<CancellationToken, Task> step, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                await step(stop).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                return;
            }
            catch (Exception e)
            {
                epoch.Invalidate();
                onError(e);
                await Task.Delay(Tick, stop).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
    }

    private async Task HandleDownloadsAsync(CancellationToken stop)
    {
        await downloadEvents.WaitAsync(stop).ConfigureAwait(false);
        if (downloadEvents.TakeLoss())
        {
            // File events wait until the scan is done. Everything seen before the loss has ended.
            if (_scannedAt is { } last && _minScanInterval - TimeProvider.System.GetElapsedTime(last) is { Ticks: > 0 } wait)
            {
                await Task.Delay(wait, stop).ConfigureAwait(false);
                downloadEvents.TakeLoss(); // covered by this scan
            }

            _scannedAt = TimeProvider.System.GetTimestamp();
            downloads.Reconcile(downloadSource.Scan());
        }

        while (downloadEvents.TryRead(out var e))
        {
            downloads.Handle(e);
            extractions.Handle(e);
        }
    }

    private async Task HandleInstallsAsync(CancellationToken stop)
    {
        if (msiEvents is null || installs is null)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, stop).ConfigureAwait(false); // archives only
            return;
        }

        await msiEvents.WaitAsync(Tick, stop).ConfigureAwait(false);
        if (msiEvents.TakeLoss())
        {
            await installs.ResetAsync(stop).ConfigureAwait(false);
        }

        while (msiEvents.TryRead(out var e))
        {
            await installs.HandleAsync(e, stop).ConfigureAwait(false);
        }

        // Only here is the queue known to be empty.
        await installs.CompleteDueAsync(stop).ConfigureAwait(false);
    }

    private async Task HandleExtractionsAsync(CancellationToken stop)
    {
        await Task.Delay(Tick, stop).ConfigureAwait(false);
        await extractions.RunDueAsync(stop).ConfigureAwait(false);
    }

    private async Task HandleExeFilesAsync(CancellationToken stop)
    {
        await Task.Delay(exeInstalls is null ? Timeout.InfiniteTimeSpan : Tick, stop).ConfigureAwait(false);
        await exeInstalls!.RunDueAsync(stop).ConfigureAwait(false);
    }

    private void ReportEnded()
    {
        foreach (var candidate in downloads.TakeEnded())
        {
            onEnded(candidate);
        }
    }

    private async Task HousekeepAsync(CancellationToken stop)
    {
        for (var waited = TimeSpan.Zero; waited < RestartInterval; waited += Tick)
        {
            await Task.Delay(Tick, stop).ConfigureAwait(false);
            ReportEnded();
        }

        downloadSource.CheckFolder();
        if (downloadSource.IsDown)
        {
            downloadSource.TryRestart();
        }

        if (msiSource is { IsDown: true })
        {
            msiSource.TryStart();
        }
    }
}

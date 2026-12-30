using AfterClean.Core.Monitoring;
using AfterClean.Core.Observation;
using AfterClean.Core.Candidates;

namespace AfterClean.Windows.Files;

/// <summary>
/// One watcher per folder, seen as one source. A folder that is missing or was replaced is set
/// aside while another one works, so that it does not stop the rest. Its files fail every
/// location check until it is back.
/// </summary>
public sealed class DownloadWatchers : IDownloadSource, IDisposable
{
    private readonly IReadOnlyList<DownloadWatcher> _watchers;

    public DownloadWatchers(
        IReadOnlyList<WatchedFolder> folders, ObservationEpoch epoch, ObservationQueue<DownloadEvent> queue)
    {
        _watchers = [.. folders.Select(f => new DownloadWatcher(f, epoch, queue))];
    }

    public bool IsDown => _watchers.Any(w => w is { IsDown: true, IsAside: false });

    /// <summary>Folders that cannot be watched now.</summary>
    public int AsideCount => _watchers.Count(w => w.IsAside);

    public void Start()
    {
        foreach (var watcher in _watchers)
        {
            watcher.Start();
        }
    }

    /// <summary>Takes turns, so that every folder keeps its newest files if there are too many.</summary>
    public IReadOnlyList<string> Scan() =>
    [
        .. _watchers.SelectMany(w => w.Scan().Select((path, rank) => (path, rank)))
            .OrderBy(f => f.rank).Select(f => f.path),
    ];

    public void CheckFolder()
    {
        foreach (var watcher in _watchers)
        {
            if (watcher.IsAside)
            {
                watcher.TryRestart();
            }
            else
            {
                watcher.CheckFolder();
            }
        }
    }

    public bool TryRestart()
    {
        foreach (var watcher in _watchers.Where(w => w is { IsDown: true, IsAside: false }))
        {
            if (!watcher.TryRestart()
                && watcher.IsFolderGone()
                && _watchers.Any(w => w != watcher && !w.IsAside))
            {
                watcher.SetAside();
            }
        }

        return !IsDown;
    }

    public void Dispose()
    {
        foreach (var watcher in _watchers)
        {
            watcher.Dispose();
        }
    }
}

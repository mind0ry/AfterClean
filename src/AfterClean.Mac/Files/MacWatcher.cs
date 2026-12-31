using AfterClean.Core.Candidates;
using AfterClean.Core.Evidence;
using AfterClean.Core.Files;
using AfterClean.Core.Monitoring;
using AfterClean.Core.Observation;

namespace AfterClean.Mac.Files;

/// <summary>
/// Reports file events below the watched folders, and any gap in them as a loss. A folder that is
/// missing or was replaced is set aside while another one works; its files fail every location
/// check until it is back.
/// </summary>
internal sealed class MacWatcher : IDownloadSource, IDisposable
{
    /// <summary>Limits a scan of one folder.</summary>
    public const int MaxScanned = 50_000;

    private const int MaxKnown = 2000;

    private sealed class Watch(MacFolder folder, FileSystemWatcher watcher)
    {
        public MacFolder Folder { get; } = folder;
        public FileSystemWatcher Watcher { get; } = watcher;
        public bool IsDown { get; set; }
        public bool IsAside { get; set; }
        public int Failures { get; set; }
    }

    private readonly ObservationEpoch _epoch;
    private readonly ObservationQueue<DownloadEvent> _queue;
    private readonly IReadOnlyList<Watch> _watches;
    private readonly Lock _gate = new();

    /// <summary>Archives as last reported.</summary>
    private readonly Dictionary<string, FileSnapshot> _known = new(StringComparer.OrdinalIgnoreCase);

    public MacWatcher(IReadOnlyList<MacFolder> folders, ObservationEpoch epoch, ObservationQueue<DownloadEvent> queue)
    {
        (_epoch, _queue) = (epoch, queue);
        _watches = [.. folders.Select(Create)];
    }

    public bool IsDown
    {
        get
        {
            lock (_gate)
            {
                return _watches.Any(w => w is { IsDown: true, IsAside: false });
            }
        }
    }

    /// <summary>Folders that cannot be watched now.</summary>
    public int AsideCount
    {
        get
        {
            lock (_gate)
            {
                return _watches.Count(w => w.IsAside);
            }
        }
    }

    public void Start()
    {
        foreach (var watch in _watches)
        {
            watch.Watcher.EnableRaisingEvents = true;
        }
    }

    public void CheckFolder()
    {
        foreach (var watch in _watches)
        {
            if (watch.IsAside)
            {
                TryRestart(watch);
            }
            else if (!watch.IsDown && !watch.Folder.IsUnchanged())
            {
                HandleError(watch, new DirectoryNotFoundException());
            }
        }
    }

    public bool TryRestart()
    {
        foreach (var watch in _watches.Where(w => w is { IsDown: true, IsAside: false }))
        {
            if (!TryRestart(watch) && !watch.Folder.IsUnchanged())
            {
                lock (_gate)
                {
                    if (_watches.Any(w => w != watch && !w.IsAside))
                    {
                        watch.IsAside = true;
                        _epoch.Resume(watch);
                    }
                }
            }
        }

        return !IsDown;
    }

    /// <summary>
    /// Archives in the folders, newest first. The folders take turns, so that each keeps its
    /// newest files if there are too many.
    /// </summary>
    public IReadOnlyList<string> Scan()
    {
        List<string> found =
        [
            .. _watches.SelectMany(w => Scan(w.Folder).Select((path, rank) => (path, rank)))
                .OrderBy(f => f.rank).Select(f => f.path),
        ];
        foreach (var path in found.Take(DownloadTracker.MaxFiles))
        {
            try
            {
                var now = Native.Read(path).Snapshot;
                lock (_gate)
                {
                    _known.TryAdd(path, now);
                }
            }
            catch (Exception)
            {
                // Just removed. Its event follows.
            }
        }

        return found;
    }

    public void Dispose()
    {
        foreach (var watch in _watches)
        {
            watch.Watcher.Dispose();
        }
    }

    internal void HandleError(string folder, Exception error) =>
        HandleError(_watches.First(w => w.Folder.Path == folder), error);

    private static List<string> Scan(MacFolder folder)
    {
        try
        {
            return
            [
                .. new DirectoryInfo(folder.Path)
                    .EnumerateFiles("*", new EnumerationOptions
                    {
                        IgnoreInaccessible = true,
                        RecurseSubdirectories = true,
                        AttributesToSkip = FileAttributes.ReparsePoint,
                    })
                    .Take(MaxScanned)
                    .Where(f => DownloadTracker.KindOf(f.Name) == CandidateKind.Archive)
                    .OrderByDescending(f => f.LastWriteTimeUtc)
                    .Select(f => f.FullName.Normalize()),
            ];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private Watch Create(MacFolder folder)
    {
        var watcher = new FileSystemWatcher(folder.Path)
        {
            IncludeSubdirectories = true, // to notice extracted files
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName
                | NotifyFilters.Size | NotifyFilters.LastWrite,
        };
        var watch = new Watch(folder, watcher);
        watcher.Created += (_, e) => Publish(DownloadEventKind.Created, e.FullPath);
        watcher.Changed += (_, e) => Publish(DownloadEventKind.Changed, e.FullPath);
        watcher.Deleted += (_, e) => Publish(DownloadEventKind.Removed, e.FullPath);
        watcher.Renamed += (_, e) =>
        {
            Publish(DownloadEventKind.Removed, e.OldFullPath);
            Publish(DownloadEventKind.Created, e.FullPath);
        };
        watcher.Error += (_, e) => HandleError(watch, e.GetException());
        return watch;
    }

    private bool TryRestart(Watch watch)
    {
        try
        {
            if (!watch.Folder.IsUnchanged())
            {
                return false;
            }

            int failures;
            lock (_gate)
            {
                failures = watch.Failures;
            }

            watch.Watcher.EnableRaisingEvents = false;
            watch.Watcher.EnableRaisingEvents = true;
            lock (_gate)
            {
                if (watch.Failures != failures)
                {
                    return false; // It failed again right away.
                }

                watch.IsDown = watch.IsAside = false;
                _epoch.Resume(watch);
            }
        }
        catch (Exception)
        {
            return false;
        }

        _queue.ReportLoss(); // makes the worker rescan
        return true;
    }

    private void HandleError(Watch watch, Exception error)
    {
        // Overflow loses events but the watcher goes on; anything else may have stopped it.
        if (error is not InternalBufferOverflowException)
        {
            lock (_gate)
            {
                watch.Failures++;
                watch.IsDown = true;
                if (!watch.IsAside)
                {
                    _epoch.Suspend(watch);
                }
            }
        }

        _queue.ReportLoss();
    }

    /// <summary>
    /// macOS merges events of the same file: a file that was just replaced can be reported as
    /// removed, and any later change as created again. So the present state decides.
    /// </summary>
    private void Publish(DownloadEventKind kind, string path)
    {
        var stamp = _epoch.Stamp();
        path = path.Normalize();
        var isArchive = DownloadTracker.KindOf(path) == CandidateKind.Archive;
        FileSnapshot? now = null;
        if (kind == DownloadEventKind.Removed || isArchive)
        {
            try
            {
                now = Native.Read(path).Snapshot;
                kind = kind == DownloadEventKind.Removed ? DownloadEventKind.Created : kind;
            }
            catch (Exception)
            {
                kind = DownloadEventKind.Removed;
            }
        }

        if (isArchive)
        {
            lock (_gate)
            {
                if (now is null)
                {
                    _known.Remove(path);
                }
                else if (_known.TryGetValue(path, out var before) && before == now)
                {
                    return; // Only its attributes, for example the last use noted by the Finder.
                }
                else
                {
                    if (_known.Count >= MaxKnown)
                    {
                        _known.Clear();
                    }

                    _known[path] = now;
                }
            }
        }
        else if (kind == DownloadEventKind.Changed)
        {
            return; // Writes to other files would only fill the queue.
        }

        _queue.TryPublish(new(kind, path, stamp));
    }
}

using AfterClean.Core.Candidates;
using AfterClean.Core.Evidence;
using AfterClean.Core.Monitoring;
using AfterClean.Core.Observation;

namespace AfterClean.Windows.Files;

/// <summary>Reports file events below the root, and any gap in them as a loss.</summary>
public sealed class DownloadWatcher : IDownloadSource, IDisposable
{
    /// <summary>Limits a scan. Folders near the top come first.</summary>
    public const int MaxScanned = 50_000;

    private readonly WatchedFolder _root;
    private readonly ObservationEpoch _epoch;
    private readonly ObservationQueue<DownloadEvent> _queue;
    private readonly FileSystemWatcher _watcher;
    private readonly Lock _gate = new();
    private int _failures;

    public DownloadWatcher(WatchedFolder root, ObservationEpoch epoch, ObservationQueue<DownloadEvent> queue)
    {
        (_root, _epoch, _queue) = (root, epoch, queue);

        // Subfolders are needed to notice files extracted from an archive.
        _watcher = new(root.Path)
        {
            IncludeSubdirectories = true,
            InternalBufferSize = 64 * 1024,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName
                | NotifyFilters.Size | NotifyFilters.LastWrite,
        };
        _watcher.Created += (_, e) => Publish(DownloadEventKind.Created, e.FullPath);
        _watcher.Changed += (_, e) => Publish(DownloadEventKind.Changed, e.FullPath);
        _watcher.Deleted += (_, e) => Publish(DownloadEventKind.Removed, e.FullPath);
        _watcher.Renamed += (_, e) =>
        {
            Publish(DownloadEventKind.Removed, e.OldFullPath);
            Publish(DownloadEventKind.Created, e.FullPath);
        };
        _watcher.Error += (_, e) => HandleError(e.GetException());
    }

    /// <summary>True after a failure that stopped observation. Nothing is suggested until it restarts.</summary>
    public bool IsDown { get; private set; }

    /// <summary>True while a missing folder does not hold up the others.</summary>
    public bool IsAside { get; private set; }

    /// <summary>Lets the others go on. <see cref="TryRestart"/> brings this one back.</summary>
    public void SetAside()
    {
        lock (_gate)
        {
            IsAside = true;
            _epoch.Resume(this);
        }
    }

    /// <summary>Start before the first scan, so that nothing falls in between.</summary>
    public void Start() => _watcher.EnableRaisingEvents = true;

    /// <summary>Call now and then while <see cref="IsDown"/>. Refuses if the folder was replaced.</summary>
    public bool TryRestart()
    {
        try
        {
            if (!_root.IsUnchanged())
            {
                return false;
            }

            var failures = Volatile.Read(ref _failures);

            _watcher.EnableRaisingEvents = false;
            _watcher.EnableRaisingEvents = true;
            AfterRestart?.Invoke();
            lock (_gate)
            {
                if (_failures != failures)
                {
                    return false; // It failed again right away.
                }

                IsDown = false;
                IsAside = false;
                _epoch.Resume(this);
            }
        }
        catch (Exception)
        {
            return false;
        }

        _queue.ReportLoss(); // makes the worker rescan
        return true;
    }

    /// <summary>True if the folder is missing or another one took its place.</summary>
    public bool IsFolderGone()
    {
        try
        {
            return !_root.IsUnchanged();
        }
        catch (Exception)
        {
            return true;
        }
    }

    public void CheckFolder()
    {
        if (!IsDown && IsFolderGone())
        {
            HandleError(new DirectoryNotFoundException());
        }
    }

    /// <summary>For tests: runs between restarting and resuming.</summary>
    internal Action? AfterRestart { get; set; }

    internal void HandleError(Exception error)
    {
        // Overflow loses events but the watcher goes on; anything else may have stopped it.
        if (error is not InternalBufferOverflowException)
        {
            lock (_gate)
            {
                _failures++;
                IsDown = true;
                if (!IsAside)
                {
                    _epoch.Suspend(this);
                }
            }
        }

        _queue.ReportLoss();
    }

    /// <summary>
    /// Lists archives in the whole folder and installers directly in it, newest first. Archives
    /// further down matter because one of them may be the copy that was really extracted.
    /// </summary>
    public IReadOnlyList<string> Scan()
    {
        try
        {
            return
            [
                .. new DirectoryInfo(_root.Path)
                    .EnumerateFiles("*", new EnumerationOptions
                    {
                        IgnoreInaccessible = true,
                        RecurseSubdirectories = true,
                        AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System,
                    })
                    .Take(MaxScanned)
                    .Where(f => DownloadTracker.KindOf(f.Name) switch
                    {
                        CandidateKind.Archive => true,
                        CandidateKind.Installer =>
                            string.Equals(f.DirectoryName, _root.Path, StringComparison.OrdinalIgnoreCase),
                        _ => false,
                    })
                    .OrderByDescending(f => f.LastWriteTimeUtc)
                    .Select(f => f.FullName),
            ];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    public void Dispose() => _watcher.Dispose();

    private void Publish(DownloadEventKind kind, string path)
    {
        // Writes to other files, for example during an extraction, would only fill the queue.
        if (kind != DownloadEventKind.Changed
            || DownloadTracker.KindOf(path) != CandidateKind.Unknown)
        {
            _queue.TryPublish(new(kind, path, _epoch.Stamp()));
        }
    }
}

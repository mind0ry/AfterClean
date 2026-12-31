using AfterClean.Core.Candidates;
using AfterClean.Core.Evidence;
using AfterClean.Core.Files;

namespace AfterClean.Core.Observation;

/// <summary>
/// Knows the finished downloads and owns their candidates. A file is inspected and hashed only
/// when a detection module reports that it is being used, not when it is downloaded.
/// </summary>
public sealed class DownloadTracker(TimeProvider clock, IFileInspector inspector, IFileSnapshotReader snapshots)
{
    /// <summary>For each kind, so that many installers cannot hide an archive.</summary>
    public const int MaxFiles = 500;

    /// <summary>A file must have been unchanged for this long to count as a finished download.</summary>
    public static readonly TimeSpan QuietPeriod = TimeSpan.FromSeconds(2);

    private sealed class Entry
    {
        public long ChangedAt { get; set; }

        /// <summary>False for a file outside the watched folders, which is known only from its use.</summary>
        public bool Observed { get; set; } = true;
        public long Version { get; set; }
        public bool Opening { get; set; }

        /// <summary>Another use was reported while the file was being opened.</summary>
        public bool Contended { get; set; }
        public Candidate? Candidate { get; set; }
        public Candidate? Live => Candidate is { State: < CandidateState.Kept } live ? live : null;
    }

    private readonly Lock _gate = new();
    private readonly List<Candidate> _opened = [];
    private readonly Dictionary<string, Entry> _files = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>By extension only, to select what to observe. It is never evidence.</summary>
    public static CandidateKind KindOf(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".exe" or ".msi" => CandidateKind.Installer,
        ".zip" or ".rar" or ".7z" => CandidateKind.Archive,
        _ => CandidateKind.Unknown,
    };

    /// <summary>Most recently changed first.</summary>
    public IReadOnlyList<string> GetFiles(CandidateKind kind)
    {
        lock (_gate)
        {
            return [.. _files.Where(f => KindOf(f.Key) == kind).OrderByDescending(f => f.Value.ChangedAt).Select(f => f.Key)];
        }
    }

    public void Handle(DownloadEvent e)
    {
        if (e.Kind == DownloadEventKind.Removed)
        {
            lock (_gate)
            {
                // Only the folder itself is reported when a folder is moved or deleted.
                foreach (var path in _files.Keys.Where(p => IsAtOrBelow(p, e.Path)).ToList())
                {
                    Forget(path);
                }
            }

            return;
        }

        if (KindOf(e.Path) == CandidateKind.Unknown)
        {
            return;
        }

        Candidate? live;
        lock (_gate)
        {
            if (!_files.TryGetValue(e.Path, out var entry))
            {
                entry = Add(e.Path);
            }

            entry.ChangedAt = clock.GetTimestamp();
            entry.Version++;
            entry.Observed = true;
            live = entry.Live;
        }

        // Opening a file or a virus scan can raise Changed without changing the file. Read
        // outside the lock, because a slow disk must not block other callers.
        if (live is { Identity: { } identity } && snapshots.TryRead(e.Path)?.Matches(identity) != true)
        {
            live.TryRetain(new(VerdictKind.Unknown, ReasonCode.FileChanged));
        }
    }

    /// <summary>
    /// Updates what is known at startup and after events were lost. The scan may cover only part
    /// of the tree, so a known file that is not in it is kept while it still exists.
    /// </summary>
    public void Reconcile(IEnumerable<string> scanned)
    {
        var found = scanned.Where(p => KindOf(p) != CandidateKind.Unknown)
            .GroupBy(KindOf)
            .SelectMany(g => g.Take(MaxFiles))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        List<string> known;
        lock (_gate)
        {
            known = [.. _files.Keys];
        }

        var gone = known.Where(p => !found.Contains(p) && snapshots.TryRead(p) is null).ToList();
        lock (_gate)
        {
            foreach (var path in gone)
            {
                Forget(path);
            }

            // Any of them may have changed unnoticed.
            foreach (var entry in _files.Values)
            {
                entry.ChangedAt = clock.GetTimestamp();
                entry.Version++;
            }

            foreach (var path in found.Where(p => !_files.ContainsKey(p)))
            {
                Add(path);
            }
        }
    }

    /// <summary>
    /// Returns a stable candidate for a download that is being used, or null when it is unknown,
    /// still changing or fails inspection. While a candidate is live the same one is returned,
    /// so that a second operation on the file is seen as a conflict.
    /// </summary>
    /// <param name="usedAt">
    /// When the use began. The file must not have been touched since then; otherwise what is
    /// inspected now may not be what was used.
    /// </param>
    /// <param name="observedIn">Stamp of the event that reported the use.</param>
    /// <param name="allowUnobserved">
    /// Also accepts a file whose changes are not watched. That it is unchanged then rests on
    /// <paramref name="usedAt"/> and the checks at approval.
    /// </param>
    public async Task<Candidate?> OpenAsync(
        string path, DateTimeOffset usedAt, EpochStamp observedIn, CancellationToken cancellationToken,
        bool allowUnobserved = false)
    {
        Entry entry;
        long version;
        lock (_gate)
        {
            if (!_files.TryGetValue(path, out entry!))
            {
                if (!allowUnobserved)
                {
                    return null;
                }

                entry = Add(path);
                entry.Observed = false;
            }

            if (entry.Opening)
            {
                entry.Contended = true;
                return null;
            }

            if (entry.Live is { } live)
            {
                return live;
            }

            if (entry.Observed ? clock.GetElapsedTime(entry.ChangedAt) < QuietPeriod : !allowUnobserved)
            {
                return null;
            }

            entry.Opening = true;
            entry.Contended = false;
            version = entry.Version;
        }

        try
        {
            var candidate = new Candidate(KindOf(path), path, clock, observedIn);
            var inspection = await inspector.InspectAsync(path, cancellationToken).ConfigureAwait(false);
            lock (_gate)
            {
                if (inspection.Identity is not { } identity
                    || inspection.ChangedAt is not { } changedAt
                    || changedAt >= usedAt
                    || entry.Contended
                    || entry.Version != version
                    || !_files.TryGetValue(path, out var current)
                    || current != entry
                    || !candidate.TryMarkStable(identity))
                {
                    return null;
                }

                entry.Candidate = candidate;
                _opened.Add(candidate);
                return candidate;
            }
        }
        finally
        {
            lock (_gate)
            {
                entry.Opening = false;
            }
        }
    }

    /// <summary>Candidates that ended since the last call, each reported once, for the history.</summary>
    public IReadOnlyList<Candidate> TakeEnded()
    {
        lock (_gate)
        {
            var ended = _opened.Where(c => c.State >= CandidateState.Kept).ToList();
            _opened.RemoveAll(ended.Contains);
            return ended;
        }
    }

    private static bool IsAtOrBelow(string path, string folder) =>
        path.StartsWith(folder, StringComparison.OrdinalIgnoreCase)
        && (path.Length == folder.Length || path[folder.Length] == Path.DirectorySeparatorChar);

    private Entry Add(string path)
    {
        var kind = KindOf(path);
        if (_files.Keys.Count(p => KindOf(p) == kind) >= MaxFiles)
        {
            // Forget files in deeper folders first, so that extracting many files cannot push out
            // the downloads themselves, and files in use only when there is nothing else.
            var evicted = _files.Where(f => KindOf(f.Key) == kind)
                .OrderBy(f => f.Value.Opening || f.Value.Live is not null)
                .ThenByDescending(f => f.Key.Count(c => c == Path.DirectorySeparatorChar))
                .ThenBy(f => f.Value.ChangedAt)
                .First().Key;
            Forget(evicted);
        }

        return _files[path] = new() { ChangedAt = clock.GetTimestamp() };
    }

    private void Forget(string path)
    {
        if (_files.Remove(path, out var entry))
        {
            entry.Candidate?.TryRetain(new(VerdictKind.Unknown, ReasonCode.FileChanged));
        }
    }
}

using AfterClean.Core.Approval;
using AfterClean.Core.Candidates;
using AfterClean.Core.Evidence;
using AfterClean.Core.Files;
using AfterClean.Core.Observation;

namespace AfterClean.Core.Archives;

/// <summary>
/// Notices when files listed in a downloaded archive appear in Downloads, waits until all of
/// them are there, and then verifies their content. It does not depend on the program used.
/// <see cref="Handle"/> is quick and may be called from the event worker; the slow work is in
/// <see cref="RunDueAsync"/>, which one separate loop calls about once a second.
/// </summary>
/// <param name="onUndecided">
/// For the history: an archive that seemed to be extracted, but without a result to judge.
/// </param>
public sealed class ArchiveExtractionDetector(
    TimeProvider clock,
    DownloadTracker downloads,
    IFileSnapshotReader snapshots,
    IArchiveReader archives,
    IExtractionOutputReader outputs,
    Action<Candidate> onEligible,
    Action<string, ReasonCode>? onUndecided = null) : ICompletionProbe
{
    public const int MaxSessions = 20;
    public const int MaxCreated = 256;
    public const int MaxFolders = 10_000;
    public const int MaxContentReads = 3;
    private const int MaxIndexedFiles = 200_000;
    public static readonly TimeSpan QuietPeriod = TimeSpan.FromSeconds(2);
    public static readonly TimeSpan MaxCheckInterval = TimeSpan.FromMinutes(1);

    /// <summary>Files can be written shortly before their event is handled.</summary>
    public static readonly TimeSpan EventDelay = TimeSpan.FromSeconds(5);

    private sealed record Created(string Path, DateTimeOffset At, EpochStamp Stamp);

    private sealed record Index(
        FileSnapshot File, IReadOnlyDictionary<string, long> Files, IReadOnlySet<string> Folders)
    {
        /// <summary>The file or folder that holds everything, or null if there are several.</summary>
        public string? Top { get; } = FindTop(Files.Keys);

        private static string? FindTop(IEnumerable<string> paths)
        {
            string? top = null;
            foreach (var path in paths)
            {
                var end = path.IndexOf(Path.DirectorySeparatorChar);
                var name = end < 0 ? path : path[..end];
                if (top is not null && !top.Equals(name, StringComparison.OrdinalIgnoreCase))
                {
                    return null;
                }

                top ??= name;
            }

            return top;
        }
    }

    /// <summary>
    /// The only file or folder at the top of an archive, as the Finder named it because the name
    /// was taken: "name 2".
    /// </summary>
    private sealed record Renamed(string From, string To)
    {
        /// <summary>The path in the archive as it is on disk.</summary>
        public string Apply(string path) =>
            path.Equals(From, StringComparison.OrdinalIgnoreCase) ? To
            : IsBelow(path, From) ? To + path[From.Length..] : path;

        public Index Apply(Index index) => new(
            index.File,
            index.Files.ToDictionary(f => Apply(f.Key), f => f.Value, StringComparer.OrdinalIgnoreCase),
            index.Folders.Select(Apply).ToHashSet(StringComparer.OrdinalIgnoreCase));

        public ArchiveListing Apply(ArchiveListing listing) => listing with
        {
            Files = [.. listing.Files.Select(f =>
                ArchiveEntryPath.TryNormalize(f.Path, out var path) ? f with { Path = Apply(path) } : f)],
        };
    }

    private sealed class Session(
        string archive, string destination, Index index, Created first, long now, Renamed? renamed = null)
    {
        public Renamed? Renamed { get; } = renamed;

        /// <summary>For the user, and to tell extractions apart. A renamed item is named itself.</summary>
        public string Place => Renamed is { } r ? Destination + Path.DirectorySeparatorChar + r.To : Destination;

        public Guid OperationId { get; } = Guid.NewGuid();
        public string Archive { get; } = archive;
        public string Destination { get; } = destination;
        public Index Index { get; } = index;
        public EpochStamp Stamp { get; } = first.Stamp;
        public DateTimeOffset Since { get; } = first.At - EventDelay;
        public long StartedAt { get; } = now;
        public long ActiveAt { get; set; } = now;
        public long CheckedAt { get; set; } = now;
        public int ContentReads { get; set; }

        /// <summary>How many new paths fitted.</summary>
        public int Matches { get; set; } = 1;

        /// <summary>For the history only. A single common name elsewhere is often a coincidence.</summary>
        public bool IsLikely => Matches > 1 || IsNamedAfter(Destination, Archive);

        /// <summary>Files that were there before the session, as they were then.</summary>
        public IReadOnlyDictionary<string, FileSnapshot?> Existing { get; set; } = new Dictionary<string, FileSnapshot?>();
    }

    private sealed record Result(Candidate Candidate, string Destination, IReadOnlyDictionary<string, FileSnapshot> Files);

    private readonly SemaphoreSlim _worker = new(1, 1);
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Created> _created = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Session> _sessions = [];
    private readonly Dictionary<Guid, Result> _results = [];

    // Used by the RunDueAsync loop only. The outputs judged last, newest at the end.
    private readonly List<(string Archive, FileSnapshot File, IReadOnlySet<FileSnapshot> Files)>
        _judged = [];

    // Used by the RunDueAsync loop only. A null index means that the listing cannot be verified.
    private readonly Dictionary<string, (FileSnapshot File, Index? Index)> _indexes =
        new(StringComparer.OrdinalIgnoreCase);

    public void Handle(DownloadEvent e)
    {
        lock (_gate)
        {
            if (e.Kind == DownloadEventKind.Removed)
            {
                foreach (var result in _results.Values.Where(r => Touches(r, e.Path)))
                {
                    result.Candidate.TryRetain(new(VerdictKind.Unknown, ReasonCode.ResultMissing));
                }
            }
            else if (e.Kind == DownloadEventKind.Created)
            {
                foreach (var session in _sessions.Where(s => IsBelow(e.Path, s.Destination)))
                {
                    session.ActiveAt = clock.GetTimestamp();
                }

                // A few paths are enough to recognize an extraction; the rest is found on disk.
                if (_created.Count < MaxCreated)
                {
                    _created.TryAdd(e.Path, new(e.Path, clock.GetUtcNow(), e.Stamp));
                }
            }
        }
    }

    public async Task RunDueAsync(CancellationToken cancellationToken)
    {
        await _worker.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await RunAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _worker.Release();
        }
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        List<Created> created;
        lock (_gate)
        {
            created = [.. _created.Values];
            _created.Clear();
            foreach (var ended in _results.Where(r => r.Value.Candidate.State >= CandidateState.Kept).ToList())
            {
                _results.Remove(ended.Key);
            }
        }

        if (created.Count > 0)
        {
            await StartSessionsAsync(created, cancellationToken).ConfigureAwait(false);
        }

        foreach (var session in TakeDue())
        {
            try
            {
                await CheckAsync(session, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                End(session); // One bad archive must not stop the others.
            }
        }
    }

    public Task<CompletionStatus> GetStatusAsync(Candidate candidate, CancellationToken cancellationToken)
    {
        Result? result;
        lock (_gate)
        {
            if (candidate.OperationId is not { } operationId || !_results.TryGetValue(operationId, out result))
            {
                return Task.FromResult(CompletionStatus.Unknown);
            }

            if (_sessions.Any(s => string.Equals(s.Archive, candidate.Path, StringComparison.OrdinalIgnoreCase)))
            {
                return Task.FromResult(CompletionStatus.Active);
            }
        }

        foreach (var (path, snapshot) in result.Files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (snapshots.TryRead(path) != snapshot)
            {
                return Task.FromResult(CompletionStatus.ResultMissing);
            }
        }

        return Task.FromResult(CompletionStatus.Finished);
    }

    private async Task StartSessionsAsync(List<Created> created, CancellationToken cancellationToken)
    {
        foreach (var archive in downloads.GetFiles(CandidateKind.Archive))
        {
            try
            {
                if ((await GetIndexAsync(archive, cancellationToken).ConfigureAwait(false)).Index is not { } index)
                {
                    continue;
                }

                foreach (var item in created.Where(c => !string.Equals(c.Path, archive, StringComparison.OrdinalIgnoreCase)))
                {
                    foreach (var destination in FindDestinations(archive, item.Path, index))
                    {
                        Start(new(archive, destination, index, item, clock.GetTimestamp()));
                    }

                    if (OperatingSystem.IsMacOS() && FindRenamed(item.Path, index) is var (parent, renamed))
                    {
                        if (IsKnown(archive, parent, renamed) is false)
                        {
                            Start(new(archive, parent, renamed.Apply(index), item, clock.GetTimestamp(), renamed));
                        }
                    }
                }
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // Without a session this archive is never suggested.
            }
        }
    }

    /// <summary>
    /// Every folder below which the new path is one that the archive lists, plus a new folder
    /// named after the archive (which may have been moved there as a whole). It does not matter
    /// where the archive is; folders that are not watched are refused by the later checks.
    /// </summary>
    private static IEnumerable<string> FindDestinations(string archive, string path, Index index)
    {
        for (var at = path.LastIndexOf(Path.DirectorySeparatorChar); at > 2; at = path.LastIndexOf(Path.DirectorySeparatorChar, at - 1))
        {
            var relative = path[(at + 1)..];
            if (index.Files.ContainsKey(relative) || index.Folders.Contains(relative))
            {
                yield return path[..at];
            }
        }

        if (IsNamedAfter(path, archive))
        {
            yield return path;
        }
    }

    private static bool IsNamedAfter(string folder, string archive)
    {
        var (name, stem) = (Path.GetFileName(folder), Path.GetFileNameWithoutExtension(archive));
        return string.Equals(name, stem, StringComparison.OrdinalIgnoreCase)
            || (OperatingSystem.IsMacOS() && IsNumbered(name, stem, ""));
    }

    /// <summary>The Finder appends a number, as in "name 2", if the name is taken.</summary>
    private static bool IsNumbered(string name, string stem, string extension) =>
        name.Length > stem.Length + 1 + extension.Length
        && name.StartsWith(stem + ' ', StringComparison.OrdinalIgnoreCase)
        && name.EndsWith(extension, StringComparison.OrdinalIgnoreCase)
        && name.AsSpan((stem.Length + 1)..^extension.Length).IndexOfAnyExceptInRange('0', '9') < 0;

    /// <summary>
    /// The part of the new path that is the archive's single top item with a number, and the
    /// folder it is in. Only starts a session: every file is then verified below that name.
    /// </summary>
    private static (string Parent, Renamed Renamed)? FindRenamed(string path, Index index)
    {
        if (index.Top is not { } top)
        {
            return null;
        }

        var extension = Path.GetExtension(top);
        var stem = Path.GetFileNameWithoutExtension(top);
        for (var (at, end) = (path.LastIndexOf(Path.DirectorySeparatorChar), path.Length);
            at > 0;
            (at, end) = (path.LastIndexOf(Path.DirectorySeparatorChar, at - 1), at))
        {
            var name = path[(at + 1)..end];
            var listed = top + path[end..];
            if ((IsNumbered(name, stem, extension) || IsNumbered(name, top, ""))
                && (index.Files.ContainsKey(listed) || index.Folders.Contains(listed)))
            {
                return (path[..at], new(top, name));
            }
        }

        return null;
    }

    /// <summary>Notes another file of a session. Saves building its index again.</summary>
    private bool IsKnown(string archive, string destination, Renamed renamed)
    {
        lock (_gate)
        {
            if (_sessions.Find(s => IsSame(s, archive, destination, renamed)) is not { } known)
            {
                return false;
            }

            known.Matches++;
            known.ActiveAt = clock.GetTimestamp();
            return true;
        }
    }

    private static bool IsSame(Session s, string archive, string destination, Renamed? renamed) =>
        string.Equals(s.Archive, archive, StringComparison.OrdinalIgnoreCase)
        && string.Equals(s.Destination, destination, StringComparison.OrdinalIgnoreCase)
        && s.Renamed == renamed;

    private void Start(Session session)
    {
        lock (_gate)
        {
            if (Find() is { } known)
            {
                known.Matches++;
                known.ActiveAt = clock.GetTimestamp();
                return;
            }
        }

        // Sessions are added only here, on the single worker.
        session.Existing = outputs.FindExisting(session.Destination, session.Index.Files, session.Since);
        lock (_gate)
        {
            // Common names such as readme.txt also start sessions. The least likely one makes
            // room, and its archive is simply not suggested.
            if (_sessions.Count >= MaxSessions)
            {
                _sessions.Remove(_sessions.MinBy(s => (s.Matches, s.ActiveAt))!);
            }

            _sessions.Add(session);
        }

        Session? Find() => _sessions.Find(s => IsSame(s, session.Archive, session.Destination, session.Renamed));
    }

    private List<Session> TakeDue()
    {
        List<Session> expired;
        List<Session> due;
        lock (_gate)
        {
            _sessions.RemoveAll(s => !s.Stamp.IsCurrent);
            expired = [.. _sessions.Where(s => clock.GetElapsedTime(s.StartedAt) >= Candidate.MaxTracking)];
            _sessions.RemoveAll(expired.Contains);
            due =
            [
                .. _sessions.Where(s => clock.GetElapsedTime(s.ActiveAt) >= QuietPeriod
                    && clock.GetElapsedTime(s.CheckedAt) >= GetInterval(s)),
            ];
        }

        ReportUndecided(expired.Where(s => s.IsLikely), ReasonCode.TrackingExpired);
        return due;
    }

    /// <summary>
    /// A tenth of the time so far: a long extraction is noticed soon after its end, and one that
    /// never completes costs little.
    /// </summary>
    private TimeSpan GetInterval(Session session) => session.ContentReads > 0
        ? TimeSpan.FromSeconds(session.ContentReads == 1 ? 10 : 30) // each look reads everything again
        : TimeSpan.FromTicks(
        Math.Clamp(
            clock.GetElapsedTime(session.StartedAt, session.CheckedAt).Ticks / 10,
            QuietPeriod.Ticks,
            MaxCheckInterval.Ticks));

    private async Task CheckAsync(Session session, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            // Reading other archives takes time. Events that arrived meanwhile belong to this
            // session; judged now, they would start a second one that contradicts it.
            if (clock.GetElapsedTime(session.ActiveAt) < QuietPeriod
                || _created.Keys.Any(p => IsAtOrBelow(p, session.Destination)))
            {
                return;
            }
        }

        session.CheckedAt = clock.GetTimestamp();

        List<Session> others;
        lock (_gate)
        {
            if (!_sessions.Contains(session))
            {
                return;
            }

            others = [.. _sessions.Where(s => s != session)];
        }

        switch (outputs.Check(session.Destination, session.Index.Files))
        {
            case OutputStatus.Complete:
                break;
            case OutputStatus.OutOfScope:
                End(session);
                return;
            default:
                return; // Not all there yet. If that never changes, nothing is ever suggested.
        }

        // Late events of an extraction that was judged already, for example of its folders. Comes
        // first, because the session takes the earlier files of a long extraction for old ones.
        if (IsJudged(session))
        {
            End(session);
            return;
        }

        // Old files have the right names and sizes too. Reading them now could get in the way of
        // the program that is about to replace them.
        if (IsWaitingForOldFiles(session))
        {
            return;
        }

        // Two copies of an archive, or two places that fit: the right one cannot be known.
        var rivals = others.Where(s => !IsJudged(s) && !IsWaitingForOldFiles(s)
            && outputs.Check(s.Destination, s.Index.Files) == OutputStatus.Complete).ToList();
        if (rivals.Count > 0)
        {
            End([session, .. rivals]);
            ReportUndecided([session, .. rivals], ReasonCode.ExtractionNotLinked);
            return;
        }

        // Limits on sessions must not hide another archive that fits, wherever it is.
        switch (await FindRivalAsync(session, cancellationToken).ConfigureAwait(false))
        {
            case null:
                return; // One of them is in use now. Look again later.
            case true:
                End(session);
                ReportUndecided([session], ReasonCode.ExtractionNotLinked);
                return;
        }

        var output = await outputs.ReadAsync(
            session.Destination, session.Index.Files, session.Since, cancellationToken).ConfigureAwait(false);
        if (output.Status is OutputStatus.Incomplete or OutputStatus.NotSettled)
        {
            if (output.ContentRead)
            {
                session.CheckedAt = clock.GetTimestamp();
                if (++session.ContentReads >= MaxContentReads)
                {
                    End(session);
                    ReportUndecided([session], ReasonCode.ExtractionNotSettled);
                }
            }

            return;
        }

        if (output.Snapshots.Count > 0)
        {
            if (_judged.Count >= MaxSessions)
            {
                _judged.RemoveAt(0);
            }

            _judged.Add((session.Archive, session.Index.File, output.Snapshots.Values.ToHashSet()));
        }

        try
        {
            await JudgeAsync(session, output, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            // The same events can also have started sessions for other folders. They would block
            // the approval as an active extraction. New events start new ones.
            lock (_gate)
            {
                _sessions.RemoveAll(
                    s => string.Equals(s.Archive, session.Archive, StringComparison.OrdinalIgnoreCase));

                // Late events of files that were just judged.
                foreach (var path in _created.Keys.Where(output.Snapshots.ContainsKey).ToList())
                {
                    _created.Remove(path);
                }
            }
        }
    }

    /// <summary>
    /// True if another archive also explains all files of this session and is itself complete on
    /// disk. Null if an archive could not be read now.
    /// </summary>
    private async Task<bool?> FindRivalAsync(Session session, CancellationToken cancellationToken)
    {
        var sample = session.Destination + Path.DirectorySeparatorChar + session.Index.Files.Keys.First();
        foreach (var archive in downloads.GetFiles(CandidateKind.Archive))
        {
            if (string.Equals(archive, session.Archive, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var (index, isBusy) = await GetIndexAsync(archive, cancellationToken).ConfigureAwait(false);
            if (isBusy)
            {
                return null;
            }

            if (index is null)
            {
                // Its content is not known, but a copy of the same archive has the same size.
                if (snapshots.TryRead(archive)?.Size == session.Index.File.Size)
                {
                    return true;
                }

                continue;
            }

            // Its top item could have been given the number that the sample has.
            if (OperatingSystem.IsMacOS() && FindRenamed(sample, index) is var (_, renamed) && Explains(renamed.Apply(index)))
            {
                return true;
            }

            if (Explains(index))
            {
                return true;
            }
        }

        return false;

        bool Explains(Index index)
        {
            // Every folder below which the sample file would have the name that this archive lists.
            for (var at = sample.LastIndexOf(Path.DirectorySeparatorChar); at > 0; at = sample.LastIndexOf(Path.DirectorySeparatorChar, at - 1))
            {
                var destination = sample[..at];
                if (index.Files.ContainsKey(sample[(at + 1)..])
                    && session.Index.Files.All(f => Lists(index, destination, session.Destination + Path.DirectorySeparatorChar + f.Key, f.Value))
                    && outputs.Check(destination, index.Files) != OutputStatus.Incomplete)
                {
                    return true;
                }
            }

            return false;
        }

        static bool Lists(Index index, string destination, string path, long size) =>
            IsBelow(path, destination)
            && index.Files.TryGetValue(path[(destination.Length + 1)..], out var listed)
            && listed == size;
    }

    private async Task JudgeAsync(Session session, ExtractionOutput output, CancellationToken cancellationToken)
    {
        // Unchanged since the session began, so this is the archive that was extracted.
        if (await downloads.OpenAsync(session.Archive, session.Since, session.Stamp, cancellationToken)
                .ConfigureAwait(false) is not { } candidate
            || candidate.Identity is not { } identity
            || !candidate.TryLinkExecution(session.OperationId, identity)
            || !candidate.TryAwaitEvidence())
        {
            return;
        }

        var contents = await archives.TryReadAsync(session.Archive, cancellationToken).ConfigureAwait(false);
        var evidence = new ExtractionEvidence(
            session.OperationId,
            identity,
            ExactEligibleFile: contents?.File.Matches(identity) == true,
            ConfirmedSingleMatch: true,
            ConfirmedDestinationInScope: output.Status != OutputStatus.OutOfScope,
            ConfirmedSettled: output.Status == OutputStatus.Complete,
            contents is null ? ArchiveListing.Failed(ListingStatus.Unreadable)
                : session.Renamed?.Apply(contents.Listing) ?? contents.Listing,
            session.Place,
            [.. output.Files.Select(f => IsRewritten(session, f.RelativePath, output.Snapshots.GetValueOrDefault) ? f : f with { CreatedInSession = false })]);
        if (!candidate.TryApplyEvidence(evidence) || candidate.State != CandidateState.Eligible)
        {
            return;
        }

        lock (_gate)
        {
            _results[session.OperationId] = new(candidate, session.Destination, output.Snapshots);
        }

        // From here on removals are noticed; this covers the time while the files were read.
        if (output.Snapshots.Any(s => snapshots.TryRead(s.Key) != s.Value))
        {
            candidate.TryRetain(new(VerdictKind.Unknown, ReasonCode.ResultMissing));
            return;
        }

        onEligible(candidate);
    }

    /// <summary>
    /// True for new files too. A file that was there must be another one or have been written
    /// again; a mere change of its attributes or an extraction that skipped it does not count.
    /// </summary>
    private static bool IsRewritten(Session session, string file, Func<string, FileSnapshot?> read) =>
        !session.Existing.TryGetValue(file, out var before)
        || (before is not null
            && read(session.Destination + Path.DirectorySeparatorChar + file) is { } now
            && (now.FileId != before.FileId || now.LastWriteUtc != before.LastWriteUtc));

    /// <summary>
    /// These very files were judged already and not written since, also if the user moved them.
    /// Compares metadata only.
    /// </summary>
    private bool IsJudged(Session session) => _judged.Exists(j =>
        string.Equals(j.Archive, session.Archive, StringComparison.OrdinalIgnoreCase)
        && j.File == session.Index.File
        && session.Index.Files.Keys.All(f =>
            snapshots.TryRead(session.Destination + Path.DirectorySeparatorChar + f) is { } now && j.Files.Contains(now)));

    /// <summary>A file whose earlier state is not known is left to the judgement, which refuses it.</summary>
    private bool IsWaitingForOldFiles(Session session) =>
        session.Existing.Any(e => e.Value is not null && !IsRewritten(session, e.Key, snapshots.TryRead));

    /// <summary>No index means not verifiable. Busy means that it could not be read just now.</summary>
    private async Task<(Index? Index, bool IsBusy)> GetIndexAsync(string archive, CancellationToken cancellationToken)
    {
        if (snapshots.TryRead(archive) is not { } current)
        {
            return default;
        }

        if (_indexes.TryGetValue(archive, out var known) && known.File == current)
        {
            return (known.Index, false);
        }

        if (await archives.TryReadAsync(archive, cancellationToken).ConfigureAwait(false) is not { } contents)
        {
            return (null, true);
        }

        Index? index = null;
        if (ExtractionPolicy.TryIndexListing(contents.Listing, out var files))
        {
            var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var path in files.Keys.TakeWhile(_ => folders.Count <= MaxFolders))
            {
                for (var f = Path.GetDirectoryName(path); !string.IsNullOrEmpty(f) && folders.Add(f);)
                {
                    f = Path.GetDirectoryName(f);
                }
            }

            index = folders.Count > MaxFolders ? null : new(
                contents.File,
                files.ToDictionary(f => f.Key, f => f.Value.Size!.Value, StringComparer.OrdinalIgnoreCase),
                folders);
        }

        _indexes.Remove(archive);
        var listed = _indexes.Values.Sum(i => i.Index?.Files.Count ?? 0) + (index?.Files.Count ?? 0);
        while (_indexes.Count > 0 && (_indexes.Count >= DownloadTracker.MaxFiles || listed > MaxIndexedFiles))
        {
            // Large ones first: few reads replace them.
            var largest = _indexes.MaxBy(i => i.Value.Index?.Files.Count ?? 0);
            listed -= largest.Value.Index?.Files.Count ?? 0;
            _indexes.Remove(largest.Key);
        }

        _indexes[archive] = (contents.File, index);
        return (index, false);
    }

    private void ReportUndecided(IEnumerable<Session> sessions, ReasonCode reason)
    {
        foreach (var archive in sessions.Select(s => s.Archive).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            onUndecided?.Invoke(archive, reason);
        }
    }

    private void End(params IReadOnlyCollection<Session> sessions)
    {
        lock (_gate)
        {
            _sessions.RemoveAll(sessions.Contains);
        }
    }

    private static bool Touches(Result result, string path) =>
        result.Files.ContainsKey(path)
        || IsBelow(result.Destination, path)
        || string.Equals(result.Destination, path, StringComparison.OrdinalIgnoreCase)
        || (IsBelow(path, result.Destination) && result.Files.Keys.Any(f => IsBelow(f, path)));

    private static bool IsAtOrBelow(string path, string folder) =>
        string.Equals(path, folder, StringComparison.OrdinalIgnoreCase) || IsBelow(path, folder);

    private static bool IsBelow(string path, string folder) =>
        path.Length > folder.Length + 1
        && path[folder.Length] == Path.DirectorySeparatorChar
        && path.StartsWith(folder, StringComparison.OrdinalIgnoreCase);
}

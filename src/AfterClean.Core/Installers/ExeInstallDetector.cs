using AfterClean.Core.Approval;
using AfterClean.Core.Candidates;
using AfterClean.Core.Evidence;
using AfterClean.Core.Observation;

namespace AfterClean.Core.Installers;

/// <summary>
/// Notices when an EXE in a watched folder runs, and compares the list of installed apps before
/// and after. A fitting new entry, or a fitting one whose version changed, makes it a probable
/// installation; there is no certain proof for EXE files. One loop calls
/// <see cref="RunDueAsync"/> about once a second.
/// </summary>
/// <param name="isWatched">Whether a path is in a watched folder.</param>
/// <param name="onUndecided">For the history: an EXE ran, but nothing fitting was installed. Once per file.</param>
public sealed class ExeInstallDetector(
    TimeProvider clock,
    DownloadTracker downloads,
    IExeSystem system,
    ObservationEpoch epoch,
    Func<string, bool> isWatched,
    Action<Candidate> onEligible,
    Action<string, ReasonCode>? onUndecided = null) : ICompletionProbe, IAsyncDisposable
{
    public const int MaxRuns = 20;

    /// <summary>Lets late entries and rollbacks finish after the last installer process ended.</summary>
    public static readonly TimeSpan SettlePeriod = TimeSpan.FromSeconds(3);

    /// <summary>For an entry that appears late, or that fits only by its publisher.</summary>
    public static readonly TimeSpan MaxSettlePeriod = TimeSpan.FromSeconds(10);

    /// <summary>After a longer gap, for example while the PC slept, processes may have been missed.</summary>
    public static readonly TimeSpan MaxGap = TimeSpan.FromSeconds(30);

    private sealed class Run(string path, ExeInfo info, IReadOnlyList<InstalledApp> before, EpochStamp stamp, long now)
    {
        public Guid OperationId { get; } = Guid.NewGuid();
        public string Path { get; } = path;
        public ExeInfo Info { get; } = info;
        public Dictionary<string, InstalledApp> Before { get; } = before.ToDictionary(a => a.Id, StringComparer.OrdinalIgnoreCase);
        public IReadOnlySet<string>? PendingBefore { get; init; }
        public EpochStamp Stamp { get; } = stamp;
        public long StartedAt { get; } = now;
        public DateTimeOffset UsedAt { get; init; }

        /// <summary>The EXE itself; it can start itself again with more rights.</summary>
        public Dictionary<ProcessKey, IExeProcess> Own { get; } = [];

        /// <summary>Everything it started, directly or not. No path if it could not be opened.</summary>
        public Dictionary<ProcessKey, (IExeProcess? Process, bool IsInstalledProgram)> Children { get; } = [];

        /// <summary>Other EXE files that ran at the same time.</summary>
        public HashSet<ExeInfo> Others { get; } = [];
        public long? EndedAt { get; set; }

        /// <summary>Reading a large file takes time, so the loop goes on meanwhile.</summary>
        public Task? Judging { get; set; }

        /// <summary>The EXE was started again while it was being judged.</summary>
        public bool IsDisturbed { get; set; }

        /// <summary>The last answer of AreInNewFolder, which reads the whole list.</summary>
        public (long At, int Count, bool Result)? InNewFolder { get; set; }

        public bool Has(ProcessKey process) => Own.ContainsKey(process) || Children.ContainsKey(process);

        public ProcessKey? Find(int id, DateTimeOffset before) =>
            Own.Keys.Concat(Children.Keys).Where(k => k.Id == id && k.StartedAt <= before)
                .Select(k => (ProcessKey?)k).MaxBy(k => k!.Value.StartedAt);
    }

    private sealed record Installed(
        Candidate Candidate, InstalledApp App, IReadOnlySet<string>? PendingBefore);

    private readonly SemaphoreSlim _worker = new(1, 1);

    // Used by the RunDueAsync loop only.
    private volatile HashSet<ProcessKey> _known = [];
    private long? _checkedAt;
    private readonly HashSet<string> _reported = new(StringComparer.OrdinalIgnoreCase);

    private readonly List<Task> _judging = [];

    // Also read by GetStatusAsync on other threads.
    private readonly Lock _gate = new();
    private readonly List<Run> _runs = [];
    private readonly Dictionary<Guid, Installed> _installed = [];

    public async Task RunDueAsync(CancellationToken cancellationToken)
    {
        await _worker.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var processes = system.GetProcesses();
            var isGap = _checkedAt is not { } last || clock.GetElapsedTime(last) > MaxGap;
            _checkedAt = clock.GetTimestamp();
            if (isGap)
            {
                // What already runs has no list from before it started.
                Withdraw(null);
                End(Runs());
            }
            else
            {
                // Parents first, so that a whole chain between two looks is recognized.
                foreach (var process in processes.Where(p => !_known.Contains(p.Key)).OrderBy(p => p.Key.StartedAt))
                {
                    Add(process, processes);
                }
            }

            _known = [.. processes.Select(p => p.Key)];
            foreach (var run in Runs())
            {
                if (run.Judging is null && (!run.Stamp.IsCurrent || clock.GetElapsedTime(run.StartedAt) >= Candidate.MaxTracking))
                {
                    End([run]);
                }
                else if (run.Judging is not null || IsOver(run))
                {
                    if (run.Judging is null)
                    {
                        run.Judging = JudgeAsync(run, cancellationToken);
                        _judging.RemoveAll(t => t.IsCompleted);
                        _judging.Add(run.Judging);
                    }

                    if (run.Judging.IsCompleted)
                    {
                        End([run]);
                        await run.Judging.ConfigureAwait(false);
                    }
                }
            }
        }
        finally
        {
            _worker.Release();
        }
    }

    public Task<CompletionStatus> GetStatusAsync(Candidate candidate, CancellationToken cancellationToken)
    {
        Installed? installed;
        lock (_gate)
        {
            if (candidate.OperationId is not { } operationId || !_installed.TryGetValue(operationId, out installed))
            {
                return Task.FromResult(CompletionStatus.Unknown);
            }

            // Its own run can still be listed for a moment after it was judged.
            if (_runs.Any(r => IsSame(r.Path, candidate.Path) && r.OperationId != operationId))
            {
                return Task.FromResult(CompletionStatus.Active);
            }
        }

        // It may have been started again since the loop last looked.
        var known = _known;
        foreach (var process in system.GetProcesses().Where(p => !known.Contains(p.Key)))
        {
            using var opened = system.TryOpen(process.Key);
            if (opened is not null && IsSame(opened.Path, candidate.Path))
            {
                return Task.FromResult(CompletionStatus.Active);
            }
        }

        // Something may still have asked for a restart after the card appeared.
        if (installed.PendingBefore is not { } before || system.GetPendingReplacements() is not { } pending
            || !pending.IsSubsetOf(before))
        {
            return Task.FromResult(CompletionStatus.Unknown);
        }

        return Task.FromResult(
            system.GetInstalledApps() is not { } apps ? CompletionStatus.Unknown
            : apps.Any(a => IsSame(a.Id, installed.App.Id) && a.Version == installed.App.Version)
                ? CompletionStatus.Finished : CompletionStatus.ResultMissing);
    }

    /// <summary>An installer of another kind ended. What it installed is not the work of an EXE.</summary>
    public void NoteOtherInstall(string? productName)
    {
        if (string.IsNullOrWhiteSpace(productName))
        {
            return;
        }

        var other = new ExeInfo(productName, null, null);
        lock (_gate)
        {
            _runs.ForEach(r => r.Others.Add(other));
            foreach (var installed in _installed.Values.Where(i => AppMatch.FitsName(other, i.App)))
            {
                installed.Candidate.TryRetain(new(VerdictKind.Unknown, ReasonCode.ConflictingEvidence));
            }
        }
    }

    /// <summary>Call after the loop has stopped and its token was cancelled.</summary>
    public async ValueTask DisposeAsync()
    {
        await Task.WhenAll(_judging).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        End(Runs());
        _worker.Dispose();
    }

    private static bool IsSame(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private List<Run> Runs()
    {
        lock (_gate)
        {
            return [.. _runs];
        }
    }

    private void Add(ProcessEntry process, IReadOnlyList<ProcessEntry> all)
    {
        // A running parent is known exactly. One that already ended is found by its number.
        var living = all.Where(p => p.Key.Id == process.ParentId && p.Key.StartedAt <= process.Key.StartedAt)
            .Select(p => (ProcessKey?)p.Key).FirstOrDefault();
        var parents = Runs()
            .Where(r => living is { } key ? r.Has(key) : r.Find(process.ParentId, process.Key.StartedAt) is not null)
            .ToList();
        var opened = system.TryOpen(process.Key);
        var path = opened?.Path;
        if (path is not null)
        {
            Withdraw(path);
        }

        // An EXE of a watched folder gets its own run even if another one started it, so that the
        // two are seen as ambiguous.
        var own = path is null ? null : Runs().Find(r => IsSame(r.Path, path));
        if (own is null && path is not null && path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && isWatched(path))
        {
            own = Start(path, process.Key.StartedAt);
        }

        if (own is not null)
        {
            own.Own[process.Key] = opened!;
            own.EndedAt = null;
        }

        var isShared = own is not null;
        foreach (var parent in parents.Where(p => p != own).Intersect(Runs()))
        {
            // What an installed program starts is no longer part of the installation.
            var byProgram = parent.Find(process.ParentId, process.Key.StartedAt) is { } starter
                && parent.Children.GetValueOrDefault(starter).IsInstalledProgram;
            parent.Children[process.Key] =
                (isShared ? system.TryOpen(process.Key) : opened,
                    opened is not { IsNamedInstaller: true } && (byProgram || opened is { IsInstalledProgram: true }));
            isShared = true;
        }

        if (!isShared)
        {
            opened?.Dispose();
        }
    }

    /// <summary>The EXE runs again, and may repair or remove what it installed. Null means any.</summary>
    private void Withdraw(string? path)
    {
        lock (_gate)
        {
            // Together with the check at the end of judging: one of the two always notices.
            foreach (var run in _runs.Where(r => path is null || IsSame(r.Path, path)))
            {
                run.IsDisturbed |= run.Judging is not null;
            }

            foreach (var installed in _installed.Values.Where(i => path is null || IsSame(i.Candidate.Path, path)))
            {
                installed.Candidate.TryRetain(new(
                    VerdictKind.Unknown, path is null ? ReasonCode.ObservationLost : ReasonCode.ConflictingEvidence));
            }

            foreach (var gone in _installed.Where(i => i.Value.Candidate.State >= CandidateState.Kept).ToList())
            {
                _installed.Remove(gone.Key);
            }
        }
    }

    private Run? Start(string path, DateTimeOffset startedAt)
    {
        var stamp = epoch.Stamp();
        if (!stamp.IsCurrent || system.TryReadInfo(path) is not { } info || system.GetInstalledApps() is not { } before)
        {
            return null;
        }

        var run = new Run(path, info, before, stamp, clock.GetTimestamp())
        {
            UsedAt = startedAt,
            PendingBefore = system.GetPendingReplacements(),
        };
        var others = Runs();
        lock (_gate)
        {
            foreach (var other in others)
            {
                other.Others.Add(info);
                run.Others.Add(other.Info);
            }
        }

        if (others.Count >= MaxRuns)
        {
            End([others[0]]);
        }

        lock (_gate)
        {
            _runs.Add(run);
        }

        return run;
    }

    /// <summary>All parts of the installer ended a while ago. A program that it started may go on.</summary>
    private bool IsOver(Run run)
    {
        var rest = run.Children.Where(c => _known.Contains(c.Key) && !c.Value.IsInstalledProgram).ToList();
        if (run.Own.Keys.Any(_known.Contains)
            || (rest.Count > 0 && (rest.Any(c => c.Value.Process is null or { IsNamedInstaller: true })
                    || !AreInNewFolder(run, [.. rest.Select(c => c.Value.Process!.Path)]))))
        {
            run.EndedAt = null;
            return false;
        }

        run.EndedAt ??= clock.GetTimestamp();
        var ended = clock.GetElapsedTime(run.EndedAt.Value);
        return ended >= MaxSettlePeriod
            || (ended >= SettlePeriod
                && GetChanges(run)?.Any(c => c.Fits && AppMatch.FitsName(run.Info, c.App)) == true);
    }

    /// <summary>The new program itself, installed to a folder of the user's choice.</summary>
    private bool AreInNewFolder(Run run, IReadOnlyList<string> paths)
    {
        if (run.InNewFolder is not { } last
            || last.Count != run.Children.Count
            || clock.GetElapsedTime(last.At) >= MaxSettlePeriod)
        {
            var folders = GetChanges(run)?.Where(c => c.Fits).Select(c => c.App.Folder).OfType<string>().ToList() ?? [];
            last = (clock.GetTimestamp(), run.Children.Count,
                paths.All(p => folders.Any(f => IsBelow(p, f))));
            run.InNewFolder = last;
        }

        return last.Result;
    }

    private static bool IsBelow(string path, string folder) =>
        path.StartsWith(folder.TrimEnd('\\') + '\\', StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The EXE belongs to an installed program, for example its updater. Icons and uninstallers
    /// are often one folder further down, so the folder above them counts too. A watched folder itself,
    /// or one above it, does not count, so that a bad entry cannot block all downloads.
    /// </summary>
    private bool IsPartOfProgram(Run run) =>
        run.Before.Values.Concat(system.GetInstalledApps() ?? [])
            .SelectMany(a => (a.OtherFolders ?? []).SelectMany(f => new[] { f, Path.GetDirectoryName(f) }).Append(a.Folder))
            .OfType<string>()
            .Any(f => isWatched(f) && IsBelow(run.Path, f));

    private List<(InstalledApp App, bool IsNew, bool Fits)>? GetChanges(Run run) =>
        system.GetInstalledApps()?
            .Select(a => (App: a, Old: run.Before.GetValueOrDefault(a.Id)))
            .Where(a => a.Old is null || (a.App.Version is not null && a.Old.Version is not null && a.App.Version != a.Old.Version))
            .Select(a => (a.App, a.Old is null, AppMatch.Fits(run.Info, a.App, a.Old is null)))
            .ToList();

    private async Task JudgeAsync(Run run, CancellationToken cancellationToken)
    {
        var changes = GetChanges(run);
        if (changes?.Where(c => c.Fits).OrderByDescending(c => AppMatch.FitsName(run.Info, c.App)).FirstOrDefault().App
            is not { } app)
        {
            Report(ReasonCode.InstalledAppNotFound);
            return;
        }

        if (IsPartOfProgram(run))
        {
            return;
        }

        // Before the file is read, since that takes time.
        var outcome = GetOutcome(run);
        if (await downloads.OpenAsync(run.Path, run.UsedAt, run.Stamp, cancellationToken, allowUnobserved: true)
                .ConfigureAwait(false) is not { } candidate
            || candidate.Identity is not { } identity)
        {
            Report(ReasonCode.FileNotVerifiable);
            return;
        }

        if (!candidate.TryLinkExecution(run.OperationId, identity) || !candidate.TryAwaitEvidence())
        {
            return;
        }

        // Another EXE that ran meanwhile and also installed something makes both uncertain.
        bool isAlone;
        lock (_gate)
        {
            isAlone = !changes.Any(c => run.Others.Any(o => AppMatch.Fits(o, c.App, c.IsNew)));
        }

        var evidence = new InstallEvidence(
            run.OperationId,
            identity,
            ExactEligibleFile: true,
            ExactInstallLinkage: true,
            outcome,
            ConfirmedUnambiguous: isAlone)
        {
            ProductName = app.Name,
        };
        if (!candidate.TryApplyEvidence(evidence) || candidate.State != CandidateState.Eligible)
        {
            return;
        }

        lock (_gate)
        {
            if (run.IsDisturbed)
            {
                candidate.TryRetain(new(VerdictKind.Unknown, ReasonCode.ConflictingEvidence));
                return;
            }

            _installed[run.OperationId] = new(candidate, app, run.PendingBefore);
        }

        onEligible(candidate);

        void Report(ReasonCode reason)
        {
            lock (_gate)
            {
                if (_reported.Count >= DownloadTracker.MaxFiles || !_reported.Add(run.Path))
                {
                    return;
                }
            }

            onUndecided?.Invoke(run.Path, reason);
        }
    }

    private InstallOutcome GetOutcome(Run run)
    {
        var codes = run.Own.Values.Select(p => p.ExitCode).ToList();
        if (codes.Any(c => c is 1641 or 3010))
        {
            return InstallOutcome.RebootRequired;
        }

        if (codes.Any(c => c is 1602 or 1223))
        {
            return InstallOutcome.Cancelled;
        }

        // A part, usually msiexec, can fail behind a program that reports success.
        var parts = run.Children.Values.Where(c => !c.IsInstalledProgram).Select(c => c.Process?.ExitCode).ToList();
        if (parts.Any(c => c is 1641 or 3010))
        {
            return InstallOutcome.RebootRequired;
        }

        if (codes.Any(c => c != 0)
            || parts.Any(c => c is 1602 or 1603 or 1223)
            || run.PendingBefore is not { } before
            || system.GetPendingReplacements() is not { } pending)
        {
            return InstallOutcome.Unknown;
        }

        return pending.IsSubsetOf(before) ? InstallOutcome.ProbableSuccess : InstallOutcome.RebootRequired;
    }

    private void End(IReadOnlyList<Run> runs)
    {
        lock (_gate)
        {
            _runs.RemoveAll(runs.Contains);
        }

        foreach (var process in runs.SelectMany(r => r.Own.Values.Concat(r.Children.Values.Select(c => c.Process))))
        {
            process?.Dispose();
        }
    }
}

using AfterClean.Core.Approval;
using AfterClean.Core.Archives;
using AfterClean.Core.Candidates;
using AfterClean.Core.Evidence;
using AfterClean.Core.Installers;
using AfterClean.Core.Monitoring;
using AfterClean.Core.Observation;
using AfterClean.Core.Storage;
using AfterClean.Windows.Archives;
using AfterClean.Windows.Files;
using AfterClean.Windows.Installers;
using AfterClean.Windows.Recycling;

namespace AfterClean.App;

/// <summary>Everything that observes the folders and Windows Installer. Has no user interface.</summary>
internal sealed class AppHost : IAsyncDisposable
{
    private readonly DownloadWatchers _watcher;
    private readonly ExeInstallDetector _exeInstalls;
    /// <summary>Larger than usual: Documents and Desktop can see bursts of unrelated new files.</summary>
    private const int DownloadQueueCapacity = 8192;

    private readonly MsiEventWatcher _msiWatcher;
    private readonly StateStore _state;
    private readonly DiagnosticLog _log;

    /// <param name="recycler">For tests only, as is the EXE system.</param>
    /// <param name="onQueued">Called on a worker thread when a card is waiting to be shown.</param>
    public AppHost(
        IReadOnlyList<WatchedFolder> folders,
        AppSettings settings,
        StateStore state,
        DiagnosticLog log,
        TimeProvider clock,
        Action onQueued,
        IRecycleGateway? recycler = null,
        IExeSystem? exeSystem = null)
    {
        (_state, _log) = (state, log);
        var scope = new FileScope(folders);
        var epoch = new ObservationEpoch();
        var downloadEvents = new ObservationQueue<DownloadEvent>(epoch, DownloadQueueCapacity);
        var msiEvents = new ObservationQueue<MsiEvent>(epoch);
        var inspector = new WindowsFileInspector(scope);
        var downloads = new DownloadTracker(clock, inspector, inspector);
        var installs = new MsiInstallDetector(
            clock, downloads, new MsiPackageReader(scope), new MsiSystem(), Offer,
            product => _exeInstalls!.NoteOtherInstall(product)); // set before anything is observed
        var extractions = new ArchiveExtractionDetector(
            clock, downloads, inspector, new ArchiveReader(scope), new ExtractionOutputReader(scope, clock), Offer,
            (path, reason) => Record(CandidateKind.Archive, path, CandidateState.Unknown, reason));
        _exeInstalls = new(
            clock, downloads, exeSystem ?? new ExeSystem(), epoch, path => folders.Any(f => f.Contains(path)), Offer,
            (path, reason) =>
            {
                // Downloads lie directly in a folder. Programs further down, for example the
                // user's own builds, would only fill the history.
                if (folders.Any(f => string.Equals(f.Path, Path.GetDirectoryName(path), StringComparison.OrdinalIgnoreCase)))
                {
                    Record(CandidateKind.Installer, path, CandidateState.Unknown, reason);
                }
            });
        Coordinator = new(
            clock,
            inspector,
            new Dictionary<CandidateKind, ICompletionProbe>
            {
                [CandidateKind.Installer] = new InstallProbe(installs, _exeInstalls),
                [CandidateKind.Archive] = extractions,
            },
            recycler ?? new RecycleGateway(scope, log.Write));

        // Before anything can be offered.
        Coordinator.Restore(state.Current.Suggested);
        Apply(settings);

        _watcher = new(folders, epoch, downloadEvents);
        _msiWatcher = new(epoch, msiEvents);
        Monitor = new(
            epoch, _watcher, downloadEvents, _msiWatcher, msiEvents, downloads, installs, extractions, OnEnded, OnError,
            exeInstalls: _exeInstalls);

        void Offer(Candidate candidate)
        {
            if (Coordinator!.Offer(candidate)) // set before anything is observed
            {
                onQueued();
            }
        }

        void OnEnded(Candidate candidate) =>
            Record(candidate.Kind, candidate.Path, candidate.State, candidate.Reason);

        void Record(CandidateKind kind, string path, CandidateState result, ReasonCode reason)
        {
            var name = Path.GetFileName(path);
            state.AddHistory(new(clock.GetUtcNow(), kind, name, result, reason));
            log.Write($"{kind} {name}: {result} {reason}");
        }

        void OnError(Exception e) => log.Write(e);
    }

    /// <summary>Folders that disappeared while they were watched, until they are back.</summary>
    public int MissingFolders => _watcher.AsideCount;

    public SuggestionCoordinator Coordinator { get; }

    public DownloadMonitor Monitor { get; }

    public void Apply(AppSettings settings)
    {
        Coordinator.SetEnabled(CandidateKind.Installer, settings.NotifyInstallers);
        Coordinator.SetEnabled(CandidateKind.Archive, settings.NotifyArchives);
    }

    /// <summary>The next card. Saved as suggested before it is shown, so that a restart does not repeat it.</summary>
    public Suggestion? ShowNext()
    {
        var suggestion = Coordinator.ShowNext();
        if (suggestion is not null)
        {
            if (!_state.SetSuggested(Coordinator.GetSuggested()))
            {
                _log.Write("State could not be saved; a file may be suggested again after a restart.");
            }
        }

        return suggestion;
    }

    /// <summary>Call only from an explicit click on the recycle button.</summary>
    public async Task<ApprovalResult> ApproveAsync(Guid token, CancellationToken cancellationToken)
    {
        var result = await Coordinator.ApproveAsync(token, cancellationToken).ConfigureAwait(false);
        _state.SetSuggested(Coordinator.GetSuggested()); // without a file that could not be moved
        return result;
    }

    public async ValueTask DisposeAsync()
    {
        await Monitor.DisposeAsync().ConfigureAwait(false);
        _watcher.Dispose();
        _msiWatcher.Dispose();
        await _exeInstalls.DisposeAsync().ConfigureAwait(false);
    }
}

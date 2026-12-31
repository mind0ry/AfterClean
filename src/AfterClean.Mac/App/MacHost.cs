using AfterClean.Core.Approval;
using AfterClean.Core.Archives;
using AfterClean.Core.Candidates;
using AfterClean.Core.Evidence;
using AfterClean.Core.Monitoring;
using AfterClean.Core.Observation;
using AfterClean.Core.Storage;
using AfterClean.Mac.Archives;
using AfterClean.Mac.Files;

namespace AfterClean.Mac.App;

/// <summary>Everything that observes the folders. Has no user interface.</summary>
internal sealed class MacHost : IAsyncDisposable
{
    /// <summary>Documents and Desktop can see bursts of unrelated new files.</summary>
    private const int QueueCapacity = 8192;

    private readonly MacWatcher _watcher;
    private readonly StateStore _state;
    private readonly DiagnosticLog _log;

    /// <param name="onQueued">Called on a worker thread when a card is waiting to be shown.</param>
    public MacHost(
        IReadOnlyList<MacFolder> folders,
        StateStore state,
        DiagnosticLog log,
        TimeProvider clock,
        Func<MacScope, IRecycleGateway> createRecycler,
        Action onQueued)
    {
        (_state, _log) = (state, log);
        var scope = new MacScope(folders);
        var epoch = new ObservationEpoch();
        var events = new ObservationQueue<DownloadEvent>(epoch, QueueCapacity);
        var inspector = new MacFileInspector(scope);
        var downloads = new DownloadTracker(clock, inspector, inspector);
        var extractions = new ArchiveExtractionDetector(
            clock, downloads, inspector, new MacArchiveReader(scope), new MacOutputReader(scope, clock), Offer,
            (path, reason) => Record(path, CandidateState.Unknown, reason));
        Coordinator = new(
            clock,
            inspector,
            new Dictionary<CandidateKind, ICompletionProbe> { [CandidateKind.Archive] = extractions },
            createRecycler(scope));
        Coordinator.SetEnabled(CandidateKind.Installer, false);
        Coordinator.Restore(state.Current.Suggested);
        _watcher = new(folders, epoch, events);
        Monitor = new(
            epoch, _watcher, events, msiSource: null, msiEvents: null, downloads, installs: null, extractions,
            c => Record(c.Path, c.State, c.Reason), log.Write);

        void Offer(Candidate candidate)
        {
            if (Coordinator!.Offer(candidate)) // set before anything is observed
            {
                onQueued();
            }
        }

        void Record(string path, CandidateState result, ReasonCode reason)
        {
            var name = Path.GetFileName(path);
            state.AddHistory(new(clock.GetUtcNow(), CandidateKind.Archive, name, result, reason));
            log.Write($"{name}: {result} {reason}");
        }
    }

    /// <summary>Folders that disappeared while they were watched, until they are back.</summary>
    public int MissingFolders => _watcher.AsideCount;

    public SuggestionCoordinator Coordinator { get; }

    public DownloadMonitor Monitor { get; }

    /// <summary>The next card. Saved as suggested before it is shown.</summary>
    public Suggestion? ShowNext()
    {
        var suggestion = Coordinator.ShowNext();
        if (suggestion is not null && !_state.SetSuggested(Coordinator.GetSuggested()))
        {
            _log.Write("State could not be saved.");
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
    }
}

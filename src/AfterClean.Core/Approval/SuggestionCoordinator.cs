using AfterClean.Core.Candidates;
using AfterClean.Core.Evidence;
using AfterClean.Core.Files;

namespace AfterClean.Core.Approval;

/// <summary>What the UI may display. Decisions refer to the token, never to a path.</summary>
/// <param name="Path">For display only.</param>
/// <param name="IsProbable">Installed as far as can be seen; the card must not claim more.</param>
public sealed record Suggestion(
    Guid Token, CandidateKind Kind, string Path, long Size, string? ProductName, string? Destination,
    bool IsProbable = false);

/// <summary>Remembers that a file was suggested, across restarts.</summary>
public sealed record SuggestedFile(string Fingerprint, DateTimeOffset At);

/// <param name="FileStatus">Why the file check refused, when Reason is FileNotVerifiable.</param>
public readonly record struct ApprovalResult(
    bool Accepted, CandidateState State, ReasonCode Reason, FileStatus FileStatus = FileStatus.NotChecked)
{
    public static ApprovalResult NotPending => default;
}

/// <summary>
/// Owns the bounded prompt queue and the only path to the recycle gateway, for every kind of
/// candidate. At most one card is visible, each token works once, and every failed check keeps
/// the file.
/// </summary>
public sealed class SuggestionCoordinator(
    TimeProvider clock,
    IFileInspector inspector,
    IReadOnlyDictionary<CandidateKind, ICompletionProbe> probes,
    IRecycleGateway recycler,
    TimeSpan? approvalTimeout = null)
{
    public const int MaxPending = 20;
    public const int MaxRemembered = 500;
    public static readonly TimeSpan PromptLifetime = TimeSpan.FromMinutes(30);

    /// <summary>
    /// Against a second card for the same operation, whose events can arrive late. After that a
    /// new extraction or installation by the user asks again, even about a file that was kept.
    /// </summary>
    public static readonly TimeSpan RememberFor = TimeSpan.FromSeconds(10);

    /// <summary>Limit from the click to the moment the shell is called.</summary>
    public static readonly TimeSpan DefaultApprovalTimeout = TimeSpan.FromMinutes(2);

    private sealed record Card(Candidate Candidate, Guid Token, long ShownAt);

    private readonly TimeSpan _approvalTimeout = approvalTimeout ?? DefaultApprovalTimeout;
    private readonly Lock _gate = new();
    private readonly List<Candidate> _pending = [];
    private readonly Dictionary<string, DateTimeOffset> _suggested = [];
    private readonly HashSet<CandidateKind> _disabled = [];

    /// <summary>Where the archive had been extracted when it was suggested. Not kept across restarts.</summary>
    private readonly Dictionary<string, string?> _destinations = [];
    private Card? _visible;
    private bool _approving;

    /// <summary>Call before the first offer.</summary>
    public void Restore(IEnumerable<SuggestedFile> files)
    {
        lock (_gate)
        {
            foreach (var file in files)
            {
                // A time in the future would never expire.
                Remember(file.At > clock.GetUtcNow() ? file with { At = clock.GetUtcNow() } : file);
            }
        }
    }

    public IReadOnlyList<SuggestedFile> GetSuggested()
    {
        lock (_gate)
        {
            return [.. _suggested.Select(s => new SuggestedFile(s.Key, s.Value))];
        }
    }

    /// <summary>
    /// Turns one kind of notification on or off. Turning it off also withdraws its queued and
    /// visible cards; an approval the user already clicked still completes.
    /// </summary>
    public void SetEnabled(CandidateKind kind, bool enabled)
    {
        lock (_gate)
        {
            if (enabled)
            {
                _disabled.Remove(kind);
                return;
            }

            _disabled.Add(kind);
            foreach (var candidate in _pending.Where(c => c.Kind == kind))
            {
                candidate.TryFinish(CandidateState.Eligible, CandidateState.Kept, ReasonCode.NotificationsDisabled);
            }

            if (_visible is { } card && card.Candidate.Kind == kind)
            {
                card.Candidate.TryFinish(
                    CandidateState.Prompted, CandidateState.Kept, ReasonCode.NotificationsDisabled);
            }

            DropEnded();
        }
    }

    /// <summary>Queues an eligible candidate. A refused one is ended and its file kept.</summary>
    public bool Offer(Candidate candidate)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        lock (_gate)
        {
            DropEnded();
            if (candidate.State != CandidateState.Eligible
                || candidate.Identity is not { } identity
                || _pending.Contains(candidate))
            {
                return false;
            }

            var refusal = ReasonCode.None;
            if (_disabled.Contains(candidate.Kind))
            {
                refusal = ReasonCode.NotificationsDisabled;
            }
            else if (WasSuggested(identity, candidate.Destination) || _pending.Any(p => p.Identity == identity))
            {
                refusal = ReasonCode.AlreadySuggested;
            }
            else if (_pending.Count >= MaxPending)
            {
                refusal = ReasonCode.PromptQueueFull;
            }

            if (refusal != ReasonCode.None)
            {
                candidate.TryFinish(CandidateState.Eligible, CandidateState.Kept, refusal);
                return false;
            }

            _pending.Add(candidate);
            return true;
        }
    }

    /// <summary>Returns the next card, or null while one is visible or being processed.</summary>
    public Suggestion? ShowNext()
    {
        lock (_gate)
        {
            DropEnded();
            if (_visible is not null || _approving)
            {
                return null;
            }

            while (_pending.Count > 0)
            {
                var candidate = _pending[0];
                _pending.RemoveAt(0);
                if (!candidate.TryPrompt())
                {
                    continue;
                }

                var identity = candidate.Identity!;
                Remember(new(identity.Fingerprint, clock.GetUtcNow()));
                _destinations[identity.Fingerprint] = candidate.Destination;
                _visible = new(candidate, Guid.NewGuid(), clock.GetTimestamp());
                return new(
                    _visible.Token,
                    candidate.Kind,
                    candidate.Path,
                    identity.Size,
                    candidate.ProductName,
                    candidate.Destination,
                    candidate.Reason == ReasonCode.ProbableInstall);
            }

            return null;
        }
    }

    /// <summary>
    /// False once the card has expired or was withdrawn. There is no push notification, so the
    /// UI must check about once a second while a card is open and close it when this is false.
    /// </summary>
    public bool IsCurrent(Guid token)
    {
        lock (_gate)
        {
            DropEnded();
            return _visible?.Token == token;
        }
    }

    /// <summary>Handles the keep button and closing the card.</summary>
    public bool Keep(Guid token)
    {
        lock (_gate)
        {
            return TakeVisible(token) is { } candidate
                && candidate.TryFinish(CandidateState.Prompted, CandidateState.Kept, ReasonCode.KeptByUser);
        }
    }

    /// <summary>Call only from an explicit click on the recycle button.</summary>
    public async Task<ApprovalResult> ApproveAsync(Guid token, CancellationToken cancellationToken)
    {
        Candidate candidate;
        long clickedAt;
        lock (_gate)
        {
            if (TakeVisible(token) is not { } taken || !taken.TryBeginApproval())
            {
                return ApprovalResult.NotPending;
            }

            candidate = taken;
            clickedAt = clock.GetTimestamp();
            _approving = true;
        }

        try
        {
            var stop = new CancellationTokenSource();

            // Task.Run keeps a blocking adapter off the caller's thread and inside the limit.
            var work = Task.Run(() => RunAsync(candidate, clickedAt, stop.Token, cancellationToken), CancellationToken.None);
            var fileStatus = FileStatus.NotChecked;
            try
            {
                fileStatus = await work.WaitAsync(_approvalTimeout, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e) when (e is TimeoutException or OperationCanceledException)
            {
                var reason = e is TimeoutException ? ReasonCode.ApprovalTimedOut : ReasonCode.ApprovalCancelled;
                candidate.TryFinish(CandidateState.Approving, CandidateState.RetainedError, reason);
                if (candidate.State == CandidateState.Recycling)
                {
                    // Already handed to the shell: only its real result may be reported.
                    fileStatus = await work.ConfigureAwait(false);
                }
            }

            StopInBackground(stop, work);

            // The user wanted this file gone, so a later extraction or installation asks again,
            // unless Windows asked and was told no, or the bin cannot take the file anyway.
            if (candidate.State is not (CandidateState.Recycled or CandidateState.RecycleOutcomeUnknown)
                && candidate.Reason is not (ReasonCode.RecycleCancelled or ReasonCode.RecycleUnavailable))
            {
                lock (_gate)
                {
                    _suggested.Remove(candidate.Identity!.Fingerprint);
                }
            }

            // Also covers a candidate that contradicting evidence ended during revalidation.
            return new(true, candidate.State, candidate.Reason, fileStatus);
        }
        finally
        {
            lock (_gate)
            {
                _approving = false;
            }
        }
    }

    /// <summary>
    /// Abandoned work must not delay or break the approval that gave up on it. It cannot commit
    /// any more, because its candidate has already ended.
    /// </summary>
    private static void StopInBackground(CancellationTokenSource stop, Task work)
    {
        if (work.IsCompleted)
        {
            stop.Dispose();
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await stop.CancelAsync().ConfigureAwait(false);
                await work.ConfigureAwait(false);
            }
            catch (Exception)
            {
                // A failing cancellation callback in an adapter has no effect on the result.
            }

            stop.Dispose();
        });
    }

    /// <summary>Runs all checks and the shell call. Always ends the candidate; never throws.</summary>
    private async Task<FileStatus> RunAsync(
        Candidate candidate, long clickedAt, CancellationToken cancellationToken, CancellationToken callerToken)
    {
        try
        {
            var (failure, fileStatus) = await RevalidateAsync(candidate, cancellationToken).ConfigureAwait(false);
            if (failure != ReasonCode.None)
            {
                candidate.TryFinish(CandidateState.Approving, CandidateState.RetainedError, failure);
                return fileStatus;
            }

            var result = await recycler.RecycleAsync(candidate.Path, candidate.Identity!, TryCommit, cancellationToken)
                .ConfigureAwait(false);
            Finish(candidate, result);
            return fileStatus;
        }
        catch (Exception)
        {
            // No retry. After the commit the shell may or may not have acted, so neither
            // outcome is claimed.
            candidate.TryFinish(
                CandidateState.Approving, CandidateState.RetainedError, ReasonCode.RevalidationError);
            candidate.TryFinish(
                CandidateState.Recycling, CandidateState.RecycleOutcomeUnknown, ReasonCode.RecycleOutcomeUnknown);
            return FileStatus.NotChecked;
        }

        // Measured on the clock as well as by the timer, which may not run while the PC sleeps.
        bool TryCommit()
        {
            if (clock.GetElapsedTime(clickedAt) >= _approvalTimeout)
            {
                candidate.TryFinish(
                    CandidateState.Approving, CandidateState.RetainedError, ReasonCode.ApprovalTimedOut);
                return false;
            }

            if (callerToken.IsCancellationRequested)
            {
                candidate.TryFinish(
                    CandidateState.Approving, CandidateState.RetainedError, ReasonCode.ApprovalCancelled);
                return false;
            }

            return candidate.TryBeginRecycle();
        }
    }

    private static void Finish(Candidate candidate, RecycleResult result)
    {
        var (state, reason) = result switch
        {
            RecycleResult.Recycled => (CandidateState.Recycled, ReasonCode.RecycleSucceeded),
            RecycleResult.Failed => (CandidateState.RetainedError, ReasonCode.RecycleFailed),
            RecycleResult.Cancelled => (CandidateState.RetainedError, ReasonCode.RecycleCancelled),
            RecycleResult.Unavailable => (CandidateState.RetainedError, ReasonCode.RecycleUnavailable),
            RecycleResult.InUse => (CandidateState.RetainedError, ReasonCode.FileInUse),
            RecycleResult.IdentityMismatch => (CandidateState.RetainedError, ReasonCode.FileChanged),
            _ => (CandidateState.RecycleOutcomeUnknown, ReasonCode.RecycleOutcomeUnknown),
        };

        if (candidate.TryFinish(CandidateState.Recycling, state, reason))
        {
            return;
        }

        // Without a commit the shell was not called, so only a reason for keeping is plausible.
        if (state != CandidateState.RetainedError)
        {
            (state, reason) = (CandidateState.RecycleOutcomeUnknown, ReasonCode.RecycleOutcomeUnknown);
        }

        candidate.TryFinish(CandidateState.Approving, state, reason);
    }

    private async Task<(ReasonCode Failure, FileStatus FileStatus)> RevalidateAsync(
        Candidate candidate, CancellationToken cancellationToken)
    {
        if (candidate.Identity is not { } expected || !probes.TryGetValue(candidate.Kind, out var probe))
        {
            return (ReasonCode.RevalidationError, FileStatus.NotChecked);
        }

        var failure = await ProbeAsync().ConfigureAwait(false);
        if (failure != ReasonCode.None)
        {
            return (failure, FileStatus.NotChecked);
        }

        var inspection = await inspector.InspectAsync(candidate.Path, cancellationToken).ConfigureAwait(false);
        if (inspection.Identity is not { } current)
        {
            return (ReasonCode.FileNotVerifiable, inspection.Status);
        }

        if (current != expected)
        {
            return (ReasonCode.FileChanged, FileStatus.NotChecked);
        }

        // Hashing a large file takes time, so something may have started meanwhile.
        return (await ProbeAsync().ConfigureAwait(false), FileStatus.NotChecked);

        async Task<ReasonCode> ProbeAsync() =>
            await probe.GetStatusAsync(candidate, cancellationToken).ConfigureAwait(false) switch
            {
                CompletionStatus.Finished => ReasonCode.None,
                CompletionStatus.ResultMissing => ReasonCode.ResultMissing,
                _ => ReasonCode.OperationStillActive,
            };
    }

    private Candidate? TakeVisible(Guid token)
    {
        DropEnded();
        if (_visible is not { } card || card.Token != token)
        {
            return null;
        }

        _visible = null;
        return card.Candidate;
    }

    private void DropEnded()
    {
        _pending.RemoveAll(c => c.State != CandidateState.Eligible);

        if (_visible is not { } card)
        {
            return;
        }

        if (clock.GetElapsedTime(card.ShownAt) >= PromptLifetime)
        {
            card.Candidate.TryFinish(CandidateState.Prompted, CandidateState.Expired, ReasonCode.PromptExpired);
        }

        if (card.Candidate.State != CandidateState.Prompted)
        {
            _visible = null;
        }
    }

    /// <summary>
    /// Late events of one extraction have its destination. The archive module itself recognizes
    /// results that were only moved.
    /// </summary>
    private bool WasSuggested(FileIdentity identity, string? destination) =>
        _suggested.TryGetValue(identity.Fingerprint, out var at)
        && clock.GetUtcNow() - at < RememberFor
        && (!_destinations.TryGetValue(identity.Fingerprint, out var before)
            || string.Equals(before, destination, StringComparison.OrdinalIgnoreCase));

    private void Remember(SuggestedFile file)
    {
        var now = clock.GetUtcNow();
        foreach (var old in _suggested.Where(e => now - e.Value >= RememberFor).Select(e => e.Key).ToList())
        {
            _suggested.Remove(old);
        }

        if (_suggested.Count >= MaxRemembered)
        {
            _suggested.Remove(_suggested.MinBy(e => e.Value).Key);
        }

        foreach (var forgotten in _destinations.Keys.Where(f => !_suggested.ContainsKey(f)).ToList())
        {
            _destinations.Remove(forgotten);
        }

        _suggested[file.Fingerprint] = file.At;
    }
}

using AfterClean.Core.Approval;
using AfterClean.Core.Candidates;
using AfterClean.Core.Evidence;
using AfterClean.Core.Observation;

namespace AfterClean.Core.Installers;

/// <summary>
/// Links a downloaded MSI to one Windows Installer transaction (1040..1042 with the same path
/// and client) and to the results logged inside it. Windows Installer runs one transaction at a
/// time, so anything overlapping, out of order or unexpected keeps the file.
/// </summary>
/// <param name="onEnded">The product of each transaction, whatever its result.</param>
/// <remarks>
/// One worker calls <see cref="HandleAsync"/> for each event, then <see cref="CompleteDueAsync"/>
/// only when its queue is empty (otherwise a contradiction could still be waiting in it), and
/// <see cref="ResetAsync"/> after events were lost.
/// </remarks>
public sealed class MsiInstallDetector(
    TimeProvider clock,
    DownloadTracker downloads,
    IMsiPackageReader packages,
    IMsiSystem system,
    Action<Candidate> onEligible,
    Action<string?>? onEnded = null) : ICompletionProbe
{
    /// <summary>Waits for results that contradict success shortly after the transaction.</summary>
    public static readonly TimeSpan GracePeriod = TimeSpan.FromSeconds(5);

    /// <summary>File times can be slightly later than process and event times.</summary>
    private static readonly TimeSpan ClockMargin = TimeSpan.FromSeconds(1);

    private sealed class Transaction(MsiEvent begin)
    {
        public MsiEvent Begin { get; } = begin;
        public Guid OperationId { get; } = Guid.NewGuid();
        public MsiClient? Client { get; set; }
        public Candidate? Candidate { get; set; }
        public MsiPackage? Package { get; set; }
        public List<MsiEvent> Results { get; } = [];
        public bool Conflict { get; set; }
        public long EndedAt { get; set; }
    }

    private sealed record Installed(Candidate Candidate, MsiClient Client, Guid ProductCode);

    private readonly SemaphoreSlim _worker = new(1, 1);
    private long _lastRecord = -1;

    // Also read by GetStatusAsync on other threads.
    private readonly Lock _gate = new();
    private Transaction? _open;
    private readonly List<Transaction> _ended = [];
    private readonly Dictionary<Guid, Installed> _installed = [];

    public async Task HandleAsync(MsiEvent e, CancellationToken cancellationToken)
    {
        await _worker.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var inOrder = e.RecordId > _lastRecord;
            _lastRecord = e.RecordId;
            switch (e.Id)
            {
                case MsiEvent.TransactionBegin:
                    await BeginAsync(e, inOrder, cancellationToken).ConfigureAwait(false);
                    break;
                case MsiEvent.TransactionEnd:
                    End(e, inOrder);
                    break;
                default:
                    AddResult(e, inOrder);
                    break;
            }
        }
        finally
        {
            _worker.Release();
        }
    }

    /// <summary>
    /// Call about once a second. Judges transactions after their grace period and after the
    /// installer window has been closed.
    /// </summary>
    public async Task CompleteDueAsync(CancellationToken cancellationToken)
    {
        await _worker.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            List<Transaction> due;
            lock (_gate)
            {
                foreach (var gone in _installed.Where(i => i.Value.Candidate.State >= CandidateState.Kept).ToList())
                {
                    _installed.Remove(gone.Key);
                }

                due =
                [
                    .. _ended.Where(t => clock.GetElapsedTime(t.EndedAt) >= GracePeriod
                        && (t.Candidate is not { State: < CandidateState.Kept }
                            || t.Client is not { } client
                            || !system.IsRunning(client))),
                ];
            }

            foreach (var transaction in due)
            {
                Judge(transaction);
                lock (_gate)
                {
                    _ended.Remove(transaction);
                }
            }
        }
        finally
        {
            _worker.Release();
        }
    }

    /// <summary>Forgets unfinished transactions, whose missing events would confuse the next one.</summary>
    public async Task ResetAsync(CancellationToken cancellationToken)
    {
        await _worker.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            lock (_gate)
            {
                foreach (var transaction in _ended.Append(_open))
                {
                    transaction?.Candidate?.TryRetain(new(VerdictKind.Unknown, ReasonCode.ObservationLost));
                }

                _open = null;
                _ended.Clear();
            }

            _lastRecord = -1;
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

            // Any open transaction: its path may name this file in a form that is not recognized.
            if (_open is not null)
            {
                return Task.FromResult(CompletionStatus.Active);
            }
        }

        return Task.FromResult(
            system.IsRunning(installed.Client) ? CompletionStatus.Active
            : system.IsInstalled(installed.ProductCode) ? CompletionStatus.Finished
            : CompletionStatus.ResultMissing);
    }

    private async Task BeginAsync(MsiEvent e, bool inOrder, CancellationToken cancellationToken)
    {
        var transaction = new Transaction(e) { Conflict = !inOrder };
        lock (_gate)
        {
            if (_open is { } unfinished)
            {
                // Its end was not seen, so neither of the two can be trusted.
                transaction.Conflict = true;
                unfinished.Conflict = true;
                unfinished.EndedAt = clock.GetTimestamp();
                _ended.Add(unfinished);
            }

            _open = transaction;
        }

        if (e.PackagePath is not { } path
            || e.ClientProcessId is not { } processId
            || !Path.GetExtension(path).Equals(".msi", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        // The client opened the file when it started, which can be long before the transaction
        // if the user left the wizard open.
        transaction.Client = e.ByCurrentUser ? system.FindClient(processId, e.Time) : null;
        var usedAt = (transaction.Client?.StartedAt is { } start && start < e.Time ? start : e.Time) - ClockMargin;

        // Outside the watched folders only files that the user opened count. Programs also run
        // MSI files from their own folders and may need them again.
        var isUserChoice = transaction.Client?.OpenedFile is { } opened
            && string.Equals(opened, path, StringComparison.OrdinalIgnoreCase);
        if (await downloads.OpenAsync(path, usedAt, e.Stamp, cancellationToken, isUserChoice).ConfigureAwait(false)
                is not { } candidate
            || candidate.Identity is not { } identity)
        {
            return;
        }

        // Linking happens even for an untrusted client, so that a live candidate sees the conflict.
        if (candidate.TryLinkExecution(transaction.OperationId, identity) && candidate.TryAwaitEvidence())
        {
            transaction.Candidate = candidate;
            transaction.Package = await packages.TryReadAsync(path, cancellationToken).ConfigureAwait(false);
        }
    }

    private void End(MsiEvent e, bool inOrder)
    {
        string? productName;
        lock (_gate)
        {
            if (_open is not { } transaction)
            {
                // An end without a begin may belong to anything that just ended.
                _ended.ForEach(t => t.Conflict = true);
                return;
            }

            transaction.Conflict |= !inOrder
                || e.ClientProcessId != transaction.Begin.ClientProcessId
                || !string.Equals(e.PackagePath, transaction.Begin.PackagePath, StringComparison.OrdinalIgnoreCase);
            transaction.EndedAt = clock.GetTimestamp();
            _ended.Add(transaction);
            _open = null;
            productName = transaction.Package?.ProductName;
        }

        onEnded?.Invoke(productName);
    }

    private void AddResult(MsiEvent e, bool inOrder)
    {
        lock (_gate)
        {
            if (_open is { } transaction)
            {
                transaction.Results.Add(e);
                transaction.Conflict |= !inOrder;
            }

            // Results belong inside their transaction. One that comes later is suspect, unless it
            // clearly belongs to another product.
            foreach (var ended in _ended.Where(t => e.ProductCode is null || e.ProductCode == t.Package?.ProductCode))
            {
                ended.Conflict = true;
            }

            foreach (var installed in _installed.Values.Where(i => i.ProductCode == e.ProductCode))
            {
                installed.Candidate.TryRetain(new(VerdictKind.Unknown, ReasonCode.ConflictingEvidence));
            }
        }
    }

    private void Judge(Transaction transaction)
    {
        if (transaction.Candidate is not { } candidate)
        {
            return;
        }

        var evidence = new InstallEvidence(
            transaction.OperationId,
            candidate.Identity,
            ExactEligibleFile: true,
            ExactInstallLinkage: IsLinked(transaction, candidate),
            GetOutcome(transaction),
            ConfirmedUnambiguous: !transaction.Conflict && transaction.Client is not null)
        {
            ProductName = transaction.Package?.ProductName,
        };
        if (!candidate.TryApplyEvidence(evidence) || candidate.State != CandidateState.Eligible)
        {
            return;
        }

        lock (_gate)
        {
            _installed[transaction.OperationId] =
                new(candidate, transaction.Client!, transaction.Package!.ProductCode);
        }

        onEligible(candidate);
    }

    private static bool IsLinked(Transaction transaction, Candidate candidate) =>
        transaction.Package is { } package
        && candidate.Identity is { } identity
        && package.File.Matches(identity)
        && transaction.Results.All(r => r.ProductCode is null || r.ProductCode == package.ProductCode);

    /// <summary>
    /// Success is exactly one 11707 and one 1033 with status 0, both for this product and user,
    /// and Windows Installer reporting the product as installed. Every other event (removal,
    /// repair, patch, reboot, files in use, unknown) rules it out.
    /// </summary>
    private InstallOutcome GetOutcome(Transaction transaction)
    {
        var results = transaction.Results;
        var completed = results.Where(r => r.Id == MsiEvent.InstallCompleted).ToList();
        if (completed.Count != 1)
        {
            return InstallOutcome.Unknown;
        }

        // 1038: reboot required, 1005 and 1029: reboot initiated or pending.
        if (results.Any(r => r.Id is 1038 or 1005 or 1029))
        {
            return InstallOutcome.RebootRequired;
        }

        return completed[0].Status switch
        {
            0 when results.Count == 2
                && results.Count(r => r.Id == MsiEvent.InstallSucceeded) == 1
                && results.All(r => r.ByCurrentUser && r.ProductCode is not null)
                && transaction.Package is { } package
                && system.IsInstalled(package.ProductCode) => InstallOutcome.VerifiedSuccess,
            0 or null => InstallOutcome.Unknown,
            1602 => InstallOutcome.Cancelled,
            1641 or 3010 => InstallOutcome.RebootRequired,
            _ => InstallOutcome.Failed,
        };
    }
}

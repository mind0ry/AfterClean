using AfterClean.Core.Evidence;
using AfterClean.Core.Files;

namespace AfterClean.Core.Candidates;

/// <summary>
/// One tracked download. Transitions only move forward. Contradicting facts can end tracking at
/// any point until the shell call begins. Safe to use from multiple threads.
/// </summary>
public sealed class Candidate(CandidateKind kind, string path, TimeProvider clock, EpochStamp observedIn)
{
    public static readonly TimeSpan MaxTracking = TimeSpan.FromHours(2);

    private readonly Lock _gate = new();

    // Monotonic, so changing the system clock cannot extend tracking.
    private readonly long _startedAt = clock.GetTimestamp();
    private CandidateState _state;
    private ReasonCode _reason;
    private FileIdentity? _identity;
    private Guid? _operationId;
    private string? _destination;
    private string? _productName;

    public Guid Id { get; } = Guid.NewGuid();
    public CandidateKind Kind { get; } = kind;
    public string Path { get; } = path;

    public CandidateState State { get { lock (_gate) { EndIfStale(); return _state; } } }
    public ReasonCode Reason { get { lock (_gate) { EndIfStale(); return _reason; } } }
    public FileIdentity? Identity { get { lock (_gate) { return _identity; } } }

    /// <summary>Correlation ID of the linked operation (never a bare PID).</summary>
    public Guid? OperationId { get { lock (_gate) { return _operationId; } } }

    /// <summary>For display only.</summary>
    public string? Destination { get { lock (_gate) { return _destination; } } }

    /// <summary>For display only.</summary>
    public string? ProductName { get { lock (_gate) { return _productName; } } }

    public bool TryMarkStable(FileIdentity identity)
    {
        ArgumentNullException.ThrowIfNull(identity);
        lock (_gate)
        {
            if (!Move(CandidateState.Observed, CandidateState.Stable))
            {
                return false;
            }

            _identity = identity;
            return true;
        }
    }

    /// <summary>
    /// Links the install or extraction that used this file. A different file, or a second
    /// operation on the same file, is ambiguous and ends tracking.
    /// </summary>
    public bool TryLinkExecution(Guid operationId, FileIdentity used)
    {
        ArgumentNullException.ThrowIfNull(used);
        lock (_gate)
        {
            EndIfStale();
            if (operationId == Guid.Empty || _state == CandidateState.Observed || !CanStillRetain)
            {
                return false;
            }

            if (used != _identity)
            {
                End(CandidateState.Unknown, ReasonCode.FileChanged);
                return false;
            }

            if (_operationId is { } linked)
            {
                if (linked != operationId)
                {
                    End(CandidateState.Unknown, ReasonCode.ConflictingEvidence);
                }

                return false;
            }

            _operationId = operationId;
            return Move(CandidateState.Stable, CandidateState.ExecutionLinked);
        }
    }

    public bool TryAwaitEvidence()
    {
        lock (_gate)
        {
            return Move(CandidateState.ExecutionLinked, CandidateState.AwaitingEvidence);
        }
    }

    /// <summary>
    /// Evaluates evidence for the linked operation; this is the only way to become eligible.
    /// Evidence about an unrelated operation and file is ignored. Returns whether it was applied.
    /// </summary>
    public bool TryApplyEvidence(ICompletionEvidence evidence)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        lock (_gate)
        {
            EndIfStale();
            if (_operationId is not { } linked || evidence.Kind != Kind || !CanStillRetain)
            {
                return false;
            }

            if (evidence.OperationId != linked)
            {
                if (evidence.File is null || evidence.File != _identity)
                {
                    return false;
                }

                // Another operation used this very file, so its own start was missed.
                End(CandidateState.Unknown, ReasonCode.ConflictingEvidence);
                return true;
            }

            if (evidence.File != _identity)
            {
                End(CandidateState.Unknown, ReasonCode.FileChanged);
                return true;
            }

            Verdict verdict;
            try
            {
                verdict = evidence.Evaluate();
            }
            catch (Exception)
            {
                // Malformed late evidence must still withdraw a prompt, not leave it open.
                verdict = new(VerdictKind.Unknown, ReasonCode.EvidenceError);
            }

            if (!verdict.MayPrompt)
            {
                End(ToTerminalState(verdict), verdict.Reason);
                return true;
            }

            if (!Move(CandidateState.AwaitingEvidence, CandidateState.Eligible))
            {
                return false;
            }

            _reason = verdict.Reason;
            _destination = evidence.Destination;
            _productName = evidence.ProductName;
            return true;
        }
    }

    /// <summary>
    /// Ends tracking and keeps the file. Returns false once the shell call has begun or when
    /// already ended, and for a verdict that would allow a prompt.
    /// </summary>
    public bool TryRetain(Verdict verdict)
    {
        lock (_gate)
        {
            EndIfStale();
            if (verdict.MayPrompt || !CanStillRetain)
            {
                return false;
            }

            End(ToTerminalState(verdict), verdict.Reason);
            return true;
        }
    }

    internal bool TryPrompt()
    {
        lock (_gate)
        {
            return Move(CandidateState.Eligible, CandidateState.Prompted);
        }
    }

    internal bool TryBeginApproval()
    {
        lock (_gate)
        {
            return Move(CandidateState.Prompted, CandidateState.Approving);
        }
    }

    /// <summary>The commit point: fails if anything ended the candidate during revalidation.</summary>
    internal bool TryBeginRecycle()
    {
        lock (_gate)
        {
            return Move(CandidateState.Approving, CandidateState.Recycling);
        }
    }

    internal bool TryFinish(CandidateState from, CandidateState to, ReasonCode reason)
    {
        lock (_gate)
        {
            if (to < CandidateState.Kept || !Move(from, to))
            {
                return false;
            }

            _reason = reason;
            return true;
        }
    }

    private bool CanStillRetain => _state < CandidateState.Recycling;

    private static CandidateState ToTerminalState(Verdict verdict) => verdict switch
    {
        { Kind: VerdictKind.Excluded } => CandidateState.Excluded,
        { Kind: VerdictKind.Failed } => CandidateState.Failed,
        { Reason: ReasonCode.RebootRequired } => CandidateState.PendingReboot,
        _ => CandidateState.Unknown,
    };

    private void EndIfStale()
    {
        if (CanStillRetain && !observedIn.IsCurrent)
        {
            End(CandidateState.Unknown, ReasonCode.ObservationLost);
        }
        else if (_state < CandidateState.Prompted && clock.GetElapsedTime(_startedAt) >= MaxTracking)
        {
            // Once prompted, the shorter prompt lifetime applies instead.
            End(CandidateState.Expired, ReasonCode.TrackingExpired);
        }
    }

    private bool Move(CandidateState from, CandidateState to)
    {
        EndIfStale();
        if (_state != from)
        {
            return false;
        }

        _state = to;
        return true;
    }

    private void End(CandidateState state, ReasonCode reason)
    {
        _state = state;
        _reason = reason;
    }
}

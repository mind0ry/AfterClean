namespace AfterClean.Core.Candidates;

public enum CandidateState
{
    Observed = 0,
    Stable,
    ExecutionLinked,
    AwaitingEvidence,
    Eligible,
    Prompted,
    Approving,
    Recycling,

    // Terminal states. The file stays in place in all of them except Recycled and
    // RecycleOutcomeUnknown; for the latter the UI must not claim that it was kept or moved.
    Kept,
    Recycled,
    RecycleOutcomeUnknown,
    RetainedError,
    Unknown,
    Excluded,
    Failed,
    PendingReboot,
    Expired,
}

namespace AfterClean.Core.Evidence;

public enum VerdictKind
{
    Unknown = 0,
    Excluded,
    Failed,
    Retained,
    Eligible,
}

public enum ReasonCode
{
    None = 0,
    FileNotEligible,
    InstallNotLinked,
    OutcomeUnknown,
    InstallFailed,
    InstallCancelled,
    RebootRequired,
    ConflictingEvidence,
    VerifiedInstall,
    TrackingExpired,
    PromptExpired,
    KeptByUser,
    AlreadySuggested,
    PromptQueueFull,
    FileChanged,
    FileNotVerifiable,
    OperationStillActive,
    ResultMissing,
    RevalidationError,
    RecycleSucceeded,
    RecycleFailed,
    RecycleCancelled,
    RecycleUnavailable,
    RecycleOutcomeUnknown,
    ObservationLost,
    ApprovalTimedOut,
    ApprovalCancelled,
    NotificationsDisabled,
    EvidenceError,
    VerifiedExtraction,
    ArchiveNotVerifiable,
    ExtractionNotLinked,
    DestinationOutOfScope,
    ExtractionNotSettled,
    ExtractionIncomplete,
    ExtractionMismatch,
    ProbableInstall,
    InstalledAppNotFound,
    FileInUse,
}

public readonly record struct Verdict(VerdictKind Kind, ReasonCode Reason)
{
    /// <summary>Only allows asking the user; it never authorizes moving a file.</summary>
    public bool MayPrompt => Kind == VerdictKind.Eligible;
}

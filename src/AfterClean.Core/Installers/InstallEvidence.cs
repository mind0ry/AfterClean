using AfterClean.Core.Evidence;
using AfterClean.Core.Files;

namespace AfterClean.Core.Installers;

public enum InstallOutcome
{
    Unknown = 0,
    VerifiedSuccess,
    Failed,
    Cancelled,
    RebootRequired,

    /// <summary>Everything observable fits, but no certain proof exists (EXE files).</summary>
    ProbableSuccess,
}

/// <summary>
/// Facts established about one installation. Every default value is the non-permissive one.
/// </summary>
/// <param name="OperationId">The install operation these facts were observed for.</param>
/// <param name="File">Identity of the file that operation installed from.</param>
/// <param name="ExactEligibleFile">The file is a verified, stable, in-scope download.</param>
/// <param name="ExactInstallLinkage">An install operation was tied to that exact file.</param>
/// <param name="Outcome">The outcome established for that same operation.</param>
/// <param name="ConfirmedUnambiguous">
/// Conflicting, overlapping and pending signals were checked for and ruled out.
/// </param>
public sealed record InstallEvidence(
    Guid OperationId,
    FileIdentity? File,
    bool ExactEligibleFile,
    bool ExactInstallLinkage,
    InstallOutcome Outcome,
    bool ConfirmedUnambiguous) : ICompletionEvidence
{
    public CandidateKind Kind => CandidateKind.Installer;
    public string? Destination => null;
    public string? ProductName { get; init; }

    public Verdict Evaluate() => InstallPolicy.Evaluate(this);
}

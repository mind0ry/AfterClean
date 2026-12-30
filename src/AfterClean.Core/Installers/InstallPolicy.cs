using AfterClean.Core.Evidence;

namespace AfterClean.Core.Installers;

/// <summary>Implements the decision table in docs/DETECTION.md. Fails closed.</summary>
public static class InstallPolicy
{
    public static Verdict Evaluate(InstallEvidence evidence)
    {
        if (!evidence.ExactEligibleFile)
        {
            return new(VerdictKind.Excluded, ReasonCode.FileNotEligible);
        }

        if (!evidence.ExactInstallLinkage)
        {
            return new(VerdictKind.Unknown, ReasonCode.InstallNotLinked);
        }

        return evidence.Outcome switch
        {
            InstallOutcome.VerifiedSuccess when evidence.ConfirmedUnambiguous =>
                new(VerdictKind.Eligible, ReasonCode.VerifiedInstall),
            InstallOutcome.ProbableSuccess when evidence.ConfirmedUnambiguous =>
                new(VerdictKind.Eligible, ReasonCode.ProbableInstall),
            InstallOutcome.VerifiedSuccess or InstallOutcome.ProbableSuccess => new(VerdictKind.Retained, ReasonCode.ConflictingEvidence),
            InstallOutcome.Failed => new(VerdictKind.Failed, ReasonCode.InstallFailed),
            InstallOutcome.Cancelled => new(VerdictKind.Failed, ReasonCode.InstallCancelled),
            InstallOutcome.RebootRequired => new(VerdictKind.Retained, ReasonCode.RebootRequired),
            _ => new(VerdictKind.Unknown, ReasonCode.OutcomeUnknown),
        };
    }
}

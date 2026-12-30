using AfterClean.Core.Evidence;
using AfterClean.Core.Installers;
using AfterClean.Core.Tests.Fakes;

namespace AfterClean.Core.Tests.Installers;

public class InstallPolicyTests
{
    private static readonly Guid Operation = Guid.NewGuid();

    [Theory]
    [InlineData(false, true, InstallOutcome.VerifiedSuccess, true, VerdictKind.Excluded, ReasonCode.FileNotEligible)]
    [InlineData(true, false, InstallOutcome.VerifiedSuccess, true, VerdictKind.Unknown, ReasonCode.InstallNotLinked)]
    [InlineData(true, true, InstallOutcome.Unknown, true, VerdictKind.Unknown, ReasonCode.OutcomeUnknown)]
    [InlineData(true, true, InstallOutcome.Failed, true, VerdictKind.Failed, ReasonCode.InstallFailed)]
    [InlineData(true, true, InstallOutcome.Cancelled, true, VerdictKind.Failed, ReasonCode.InstallCancelled)]
    [InlineData(true, true, InstallOutcome.RebootRequired, true, VerdictKind.Retained, ReasonCode.RebootRequired)]
    [InlineData(true, true, InstallOutcome.VerifiedSuccess, false, VerdictKind.Retained, ReasonCode.ConflictingEvidence)]
    [InlineData(true, true, InstallOutcome.VerifiedSuccess, true, VerdictKind.Eligible, ReasonCode.VerifiedInstall)]
    [InlineData(true, true, InstallOutcome.ProbableSuccess, true, VerdictKind.Eligible, ReasonCode.ProbableInstall)]
    [InlineData(true, true, InstallOutcome.ProbableSuccess, false, VerdictKind.Retained, ReasonCode.ConflictingEvidence)]
    [InlineData(true, false, InstallOutcome.ProbableSuccess, true, VerdictKind.Unknown, ReasonCode.InstallNotLinked)]
    public void Follows_the_documented_decision_table(
        bool file, bool linked, InstallOutcome outcome, bool unambiguous, VerdictKind kind, ReasonCode reason)
    {
        var verdict = InstallPolicy.Evaluate(
            new(Operation, Make.Identity(), file, linked, outcome, unambiguous));

        Assert.Equal(new Verdict(kind, reason), verdict);
    }

    [Fact]
    public void Only_complete_facts_with_a_verified_or_probable_success_may_prompt()
    {
        bool[] flags = [false, true];
        // Includes an undefined enum value: unrecognized outcomes must not prompt either.
        var outcomes = Enum.GetValues<InstallOutcome>().Append((InstallOutcome)999);

        var prompting =
            from file in flags
            from linked in flags
            from outcome in outcomes
            from unambiguous in flags
            let evidence = new InstallEvidence(Operation, Make.Identity(), file, linked, outcome, unambiguous)
            where InstallPolicy.Evaluate(evidence).MayPrompt
            select evidence;

        Assert.Equal(
            [
                new InstallEvidence(Operation, Make.Identity(), true, true, InstallOutcome.VerifiedSuccess, true),
                new InstallEvidence(Operation, Make.Identity(), true, true, InstallOutcome.ProbableSuccess, true),
            ],
            prompting);
    }

    [Fact]
    public void Defaults_are_not_permissive()
    {
        Assert.False(default(Verdict).MayPrompt);
        Assert.False(new InstallEvidence(default, default, default, default, default, default).Evaluate().MayPrompt);
    }
}

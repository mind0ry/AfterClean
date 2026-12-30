using AfterClean.Core.Evidence;
using AfterClean.Core.Installers;
using AfterClean.Core.Tests.Fakes;

namespace AfterClean.Core.Tests.Installers;

public class ExeInstallersTests
{
    private static readonly ExeExecution CleanRun = new(Guid.NewGuid(), Make.Identity(), 0, true, true);

    private static readonly FixtureAdapter Good = new(new(InstallOutcome.VerifiedSuccess, true));

    [Fact]
    public void A05_exit_code_zero_is_unknown_with_the_shipped_adapters() =>
        Assert.Equal(
            new Verdict(VerdictKind.Unknown, ReasonCode.InstallNotLinked),
            ExeInstallers.Supported.GetEvidence(CleanRun).Evaluate());

    [Fact]
    public void A05_unrecognized_or_ambiguous_family_is_unknown()
    {
        var other = Make.Identity(2);

        Assert.False(new ExeInstallers([Good]).GetEvidence(CleanRun with { File = other }).Evaluate().MayPrompt);
        Assert.False(new ExeInstallers([Good, Good]).GetEvidence(CleanRun).Evaluate().MayPrompt);
    }

    [Fact]
    public void A06_fixture_adapter_with_all_evidence_is_eligible() =>
        Assert.True(new ExeInstallers([Good]).GetEvidence(CleanRun).Evaluate().MayPrompt);

    [Fact]
    public void A06_every_missing_piece_of_evidence_retains()
    {
        var sut = new ExeInstallers([Good]);
        Assert.False(sut.GetEvidence(CleanRun with { ExitCode = null }).Evaluate().MayPrompt);
        Assert.False(sut.GetEvidence(CleanRun with { ExitCode = 3010 }).Evaluate().MayPrompt);
        Assert.False(sut.GetEvidence(CleanRun with { ConfirmedNoneRunning = false }).Evaluate().MayPrompt);
        Assert.False(sut.GetEvidence(CleanRun with { ConfirmedNoOverlap = false }).Evaluate().MayPrompt);

        foreach (var outcome in Enum.GetValues<InstallOutcome>())
        {
            foreach (var installed in new[] { false, true })
            {
                var adapter = new FixtureAdapter(new(outcome, installed));
                Assert.Equal(
                    outcome == InstallOutcome.VerifiedSuccess && installed,
                    new ExeInstallers([adapter]).GetEvidence(CleanRun).Evaluate().MayPrompt);
            }
        }
    }

    /// <summary>Synthetic; stands for no real installer family.</summary>
    private sealed class FixtureAdapter(ExeCompletion completion) : IExeInstallerAdapter
    {
        public bool Recognizes(ExeExecution execution) => execution.File == Make.Identity();

        public ExeCompletion GetCompletion(ExeExecution execution) => completion;
    }
}

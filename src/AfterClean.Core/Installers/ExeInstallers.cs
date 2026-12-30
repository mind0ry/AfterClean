using AfterClean.Core.Files;

namespace AfterClean.Core.Installers;

/// <summary>What was observed about one run of a downloaded EXE. None of it proves success.</summary>
/// <param name="ConfirmedNoneRunning">The process and all its children were seen to end.</param>
/// <param name="ConfirmedNoOverlap">No competing installation ran at the same time.</param>
public sealed record ExeExecution(
    Guid OperationId,
    FileIdentity File,
    int? ExitCode,
    bool ConfirmedNoneRunning,
    bool ConfirmedNoOverlap);

/// <summary>What an adapter found in its family's documented completion evidence.</summary>
public readonly record struct ExeCompletion(InstallOutcome Outcome, bool MatchingProductInstalled);

/// <summary>
/// One installer family and version range whose completion evidence is documented and was tested
/// on Windows. File names, signatures, version text and exit codes alone do not qualify.
/// </summary>
public interface IExeInstallerAdapter
{
    bool Recognizes(ExeExecution execution);

    ExeCompletion GetCompletion(ExeExecution execution);
}

/// <summary>Denies by default: without exactly one adapter the outcome is Unknown.</summary>
public sealed class ExeInstallers(IReadOnlyList<IExeInstallerAdapter> adapters)
{
    /// <summary>The shipped set. No installer family has certain proof yet; see <see cref="ExeInstallDetector"/>.</summary>
    public static ExeInstallers Supported { get; } = new([]);

    public InstallEvidence GetEvidence(ExeExecution execution)
    {
        var matching = adapters.Where(a => a.Recognizes(execution)).Take(2).ToList();
        var completion = matching.Count == 1 ? matching[0].GetCompletion(execution) : default;
        var outcome = completion.Outcome;
        if (outcome == InstallOutcome.ProbableSuccess
            || (outcome == InstallOutcome.VerifiedSuccess
                && (!completion.MatchingProductInstalled || execution.ExitCode != 0)))
        {
            outcome = InstallOutcome.Unknown;
        }

        return new(
            execution.OperationId,
            execution.File,
            ExactEligibleFile: true,
            ExactInstallLinkage: matching.Count == 1,
            outcome,
            ConfirmedUnambiguous: execution.ConfirmedNoneRunning && execution.ConfirmedNoOverlap);
    }
}

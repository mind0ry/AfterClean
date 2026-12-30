using AfterClean.Core.Approval;
using AfterClean.Core.Candidates;

namespace AfterClean.Core.Installers;

/// <summary>Asks the installer module that verified the candidate; the others do not know it.</summary>
public sealed class InstallProbe(params IReadOnlyList<ICompletionProbe> modules) : ICompletionProbe
{
    public async Task<CompletionStatus> GetStatusAsync(Candidate candidate, CancellationToken cancellationToken)
    {
        foreach (var module in modules)
        {
            var status = await module.GetStatusAsync(candidate, cancellationToken).ConfigureAwait(false);
            if (status != CompletionStatus.Unknown)
            {
                return status;
            }
        }

        return CompletionStatus.Unknown;
    }
}

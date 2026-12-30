using AfterClean.Core.Candidates;
using AfterClean.Core.Files;

namespace AfterClean.Core.Approval;

public enum CompletionStatus
{
    Unknown = 0,
    Active,
    Finished,
    ResultMissing,
}

/// <summary>
/// Supplied by each detection module and asked again after the user approves. Calls may overlap
/// (an abandoned one can still be running), and must release their handles when cancelled.
/// </summary>
public interface ICompletionProbe
{
    /// <summary>
    /// Reports Finished only when the candidate's operation and its known children have ended,
    /// no other observed operation uses the file, and the result is still in place (for an
    /// archive: every extracted file is still there). Anything undetermined is Unknown.
    /// <para>The module keeps its verified facts by operation ID and returns Unknown when they
    /// are gone; it must not rebuild them from the display-only destination.</para>
    /// <para>This is asked twice within the approval limit, so it must be quick. For extracted
    /// files compare the file ID, size and last-write time recorded when their content was
    /// verified; any difference is ResultMissing. Until the candidate ends, the module must also
    /// call <see cref="Candidate.TryRetain"/> as soon as it observes such a change.</para>
    /// </summary>
    Task<CompletionStatus> GetStatusAsync(Candidate candidate, CancellationToken cancellationToken);
}

public enum RecycleResult
{
    Unknown = 0,
    Recycled,
    Failed,
    Cancelled,
    Unavailable,
    IdentityMismatch,
    NotCommitted,

    /// <summary>Another program kept the file open in a way that prevents moving it.</summary>
    InUse,
}

public interface IRecycleGateway
{
    /// <summary>
    /// Moves the file to the Recycle Bin or leaves it in place; never deletes permanently.
    /// Implementations must, in this order:
    /// <list type="number">
    /// <item>return Unavailable when recycling is not assured;</item>
    /// <item>repeat every <see cref="IFileInspector"/> check and return IdentityMismatch unless
    /// the result matches <paramref name="expected"/>;</item>
    /// <item>return InUse if another program does not let go of the file within a few seconds;</item>
    /// <item>call <paramref name="tryCommit"/> once, with nothing slow after it, and return
    /// NotCommitted if it is false;</item>
    /// <item>call the shell, ignoring cancellation from here on, and return Recycled only when
    /// the shell confirmed this item.</item>
    /// </list>
    /// They provide their own suitable thread, because the caller's is unspecified. Calls may
    /// overlap before the commit. A path-based race between the last check and the shell remains
    /// and must be documented.
    /// </summary>
    Task<RecycleResult> RecycleAsync(
        string path, FileIdentity expected, Func<bool> tryCommit, CancellationToken cancellationToken);
}

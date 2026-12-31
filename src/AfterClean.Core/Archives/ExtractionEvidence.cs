using AfterClean.Core.Evidence;
using AfterClean.Core.Files;

namespace AfterClean.Core.Archives;

/// <summary>A file found in the destination, with its content hashed.</summary>
/// <param name="RelativePath">
/// Relative to the destination, taken from enumerating the folder rather than from opening the
/// entry's name, so that a short-name alias cannot stand in for another file.
/// </param>
/// <param name="CreatedInSession">False for a file that existed before this extraction.</param>
/// <param name="IsLink">A symbolic link; size and checksum are those of its target text.</param>
public sealed record ExtractedFile(
    string RelativePath, long Size, uint Crc32, bool CreatedInSession, bool IsLink = false);

/// <summary>
/// Facts established about one extraction session. The caller must set the flags only after
/// positively checking them; false always keeps the archive. A negative result is final, so submit
/// evidence once, after the quiet period, and not while extraction may still be running.
/// </summary>
/// <param name="OperationId">The extraction session these facts were observed for.</param>
/// <param name="File">
/// Identity of the archive. It and the listing must be read from one handle that blocks writers.
/// </param>
/// <param name="ExactEligibleFile">The archive is a verified, stable, in-scope download.</param>
/// <param name="ConfirmedSingleMatch">Exactly one archive and one destination fit the session.</param>
/// <param name="ConfirmedDestinationInScope">
/// The destination lies inside the Downloads root by path component, and no reparse point exists
/// from the root down to any extracted file.
/// </param>
/// <param name="ConfirmedSettled">
/// No output is still being written and nothing changed for the quiet period.
/// </param>
/// <param name="Listing">What the archive contains.</param>
/// <param name="Destination">The folder the archive was extracted to.</param>
/// <param name="Extracted">Listed files that were found in the destination.</param>
public sealed record ExtractionEvidence(
    Guid OperationId,
    FileIdentity? File,
    bool ExactEligibleFile,
    bool ConfirmedSingleMatch,
    bool ConfirmedDestinationInScope,
    bool ConfirmedSettled,
    ArchiveListing Listing,
    string? Destination,
    IReadOnlyCollection<ExtractedFile> Extracted) : ICompletionEvidence
{
    public CandidateKind Kind => CandidateKind.Archive;

    public Verdict Evaluate() => ExtractionPolicy.Evaluate(this);
}

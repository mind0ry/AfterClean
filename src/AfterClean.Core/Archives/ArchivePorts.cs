using AfterClean.Core.Files;

namespace AfterClean.Core.Archives;

/// <summary>A listing tied to the exact file it was read from.</summary>
public sealed record ArchiveContents(FileSnapshot File, ArchiveListing Listing);

public interface IArchiveReader
{
    /// <summary>
    /// Reads the listing through the handle that also gives the snapshot, while blocking
    /// writers. Extracts nothing. Null if the file is in use; an unreadable listing if it is refused.
    /// </summary>
    Task<ArchiveContents?> TryReadAsync(string path, CancellationToken cancellationToken);
}

public enum OutputStatus
{
    /// <summary>At least one expected file is missing or has another size.</summary>
    Incomplete = 0,
    OutOfScope,

    /// <summary>A file is still open for writing or changed very recently.</summary>
    NotSettled,
    Complete,
}

/// <param name="Snapshots">By full path, for noticing later changes cheaply.</param>
public sealed record ExtractionOutput(
    OutputStatus Status,
    IReadOnlyList<ExtractedFile> Files,
    IReadOnlyDictionary<string, FileSnapshot> Snapshots)
{
    /// <summary>True if the content of any file was read, which can be expensive.</summary>
    public bool ContentRead { get; init; }

    public static ExtractionOutput Of(OutputStatus status) =>
        new(status, [], new Dictionary<string, FileSnapshot>());
}

public interface IExtractionOutputReader
{
    /// <summary>Compares names and sizes only. Complete here is not proof.</summary>
    OutputStatus Check(string destination, IReadOnlyDictionary<string, long> expected);

    /// <summary>
    /// Expected files that are already there and were last changed before the given time, with
    /// their present state, or null if that cannot be read.
    /// </summary>
    IReadOnlyDictionary<string, FileSnapshot?> FindExisting(
        string destination, IReadOnlyDictionary<string, long> expected, DateTimeOffset before);

    /// <summary>
    /// Reads the content of every expected file. Complete requires that the destination is in
    /// the Downloads root without links, and that no file changed during the quiet period. All
    /// of that is checked for every file before any content is read.
    /// </summary>
    /// <param name="since">Files last changed before this were not created in the session.</param>
    Task<ExtractionOutput> ReadAsync(
        string destination,
        IReadOnlyDictionary<string, long> expected,
        DateTimeOffset since,
        CancellationToken cancellationToken);
}

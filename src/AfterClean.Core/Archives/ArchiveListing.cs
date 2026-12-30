namespace AfterClean.Core.Archives;

public enum ListingStatus
{
    Unreadable = 0,

    /// <summary>
    /// Every header was read to the end, and nothing except plain folders was left out.
    /// </summary>
    Complete,
    Encrypted,
    MultiVolume,
    ContainsLinks,
    TooLarge,
}

/// <summary>A file entry. The name comes from the archive and is untrusted.</summary>
/// <param name="Size">Null when the archive does not state it; never substitute zero.</param>
/// <param name="Crc32">Null when the archive does not state it; never substitute zero.</param>
public sealed record ArchiveEntry(string Path, long? Size, uint? Crc32);

/// <summary>File entries read from the archive without extracting it; folders are left out.</summary>
public sealed record ArchiveListing(ListingStatus Status, IReadOnlyList<ArchiveEntry> Files)
{
    public const int MaxFiles = 10_000;
    public const long MaxTotalBytes = 20L * 1024 * 1024 * 1024;

    public static ArchiveListing Failed(ListingStatus status) => status == ListingStatus.Complete
        ? throw new ArgumentException("A complete listing needs its files.", nameof(status))
        : new(status, []);
}

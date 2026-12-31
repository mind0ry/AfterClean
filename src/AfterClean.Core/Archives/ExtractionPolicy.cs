using AfterClean.Core.Evidence;

namespace AfterClean.Core.Archives;

/// <summary>Implements the Archives section of docs/DETECTION.md. Fails closed.</summary>
public static class ExtractionPolicy
{
    public static Verdict Evaluate(ExtractionEvidence evidence)
    {
        if (!evidence.ExactEligibleFile)
        {
            return new(VerdictKind.Excluded, ReasonCode.FileNotEligible);
        }

        if (!TryIndexListing(evidence.Listing, out var expected))
        {
            return new(VerdictKind.Unknown, ReasonCode.ArchiveNotVerifiable);
        }

        if (!evidence.ConfirmedSingleMatch || string.IsNullOrEmpty(evidence.Destination))
        {
            return new(VerdictKind.Unknown, ReasonCode.ExtractionNotLinked);
        }

        if (!evidence.ConfirmedDestinationInScope)
        {
            return new(VerdictKind.Unknown, ReasonCode.DestinationOutOfScope);
        }

        if (!evidence.ConfirmedSettled)
        {
            return new(VerdictKind.Unknown, ReasonCode.ExtractionNotSettled);
        }

        var found = new Dictionary<string, ExtractedFile>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in evidence.Extracted)
        {
            if (!ArchiveEntryPath.TryNormalize(file.RelativePath, out var path) || !found.TryAdd(path, file))
            {
                return new(VerdictKind.Unknown, ReasonCode.ConflictingEvidence);
            }
        }

        foreach (var (name, entry) in expected)
        {
            if (!found.TryGetValue(name, out var file))
            {
                return new(VerdictKind.Failed, ReasonCode.ExtractionIncomplete);
            }

            if (file.Size != entry.Size || file.Crc32 != entry.Crc32 || file.IsLink != entry.IsLink)
            {
                return new(VerdictKind.Failed, ReasonCode.ExtractionMismatch);
            }

            if (!file.CreatedInSession)
            {
                return new(VerdictKind.Unknown, ReasonCode.ExtractionNotLinked);
            }
        }

        return new(VerdictKind.Eligible, ReasonCode.VerifiedExtraction);
    }

    /// <summary>Requires a complete listing in which every file can be checked by content.</summary>
    internal static bool TryIndexListing(ArchiveListing listing, out Dictionary<string, ArchiveEntry> files)
    {
        files = new(StringComparer.OrdinalIgnoreCase);
        if (listing.Status != ListingStatus.Complete || listing.Files.Count is 0 or > ArchiveListing.MaxFiles)
        {
            return false;
        }

        long remaining = ArchiveListing.MaxTotalBytes;
        foreach (var entry in listing.Files)
        {
            if (entry.Crc32 is not { } crc
                || entry.Size is not { } size
                || size < 0
                || size > remaining
                || (size == 0 && crc != 0)
                || !ArchiveEntryPath.TryNormalize(entry.Path, out var path)
                || !files.TryAdd(path, entry))
            {
                return false;
            }

            remaining -= size;
        }

        return true;
    }
}

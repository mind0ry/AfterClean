using System.Buffers.Binary;
using AfterClean.Core.Archives;
using SharpCompress.Archives;
using SharpCompress.Archives.Rar;
using SharpCompress.Archives.SevenZip;
using SharpCompress.Common.Rar;

namespace AfterClean.Windows.Archives;

/// <summary>
/// Reads the listings of RAR and 7Z with SharpCompress. Extracts nothing. Makes no Windows calls;
/// the macOS app is built with the same source.
/// </summary>
internal static class RarAndSevenZip
{
    private const int UnixTypeMask = 0xF000;
    private const int UnixLink = 0xA000;

    // Each format is opened by its own class, so that no other parser sees the file.
    public static ArchiveListing ReadRar(Stream stream, CancellationToken cancellationToken)
    {
        var (status, entries) = RarBlocks.Check(stream);
        if (status != ListingStatus.Complete)
        {
            return ArchiveListing.Failed(status);
        }

        stream.Position = 0;
        using var archive = RarArchive.Open(stream, new() { LeaveStreamOpen = true });
        var listing = ReadEntries(archive, cancellationToken);
        return archive.IsMultipartVolume() ? ArchiveListing.Failed(ListingStatus.MultiVolume)
            : listing.Status == ListingStatus.Complete && archive.Entries.Count != entries
                ? ArchiveListing.Failed(ListingStatus.Unreadable)
            : listing;
    }

    public static ArchiveListing ReadSevenZip(Stream stream, CancellationToken cancellationToken)
    {
        using var archive = SevenZipArchive.Open(stream, new() { LeaveStreamOpen = true });
        var listing = ReadEntries(archive, cancellationToken);
        return listing.Status == ListingStatus.Complete
            && CheckSevenZipTypes(stream, [.. archive.Entries.Select(e => e.Attrib)]) is var status and not ListingStatus.Complete
                ? ArchiveListing.Failed(status) : listing;
    }

    private static ArchiveListing ReadEntries(IArchive archive, CancellationToken cancellationToken)
    {
        var files = new List<ArchiveEntry>();
        var count = 0;
        foreach (var entry in archive.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (++count > HeaderLimits.MaxEntries)
            {
                return ArchiveListing.Failed(ListingStatus.TooLarge);
            }

            // The library reports 7Z entries without data as encrypted.
            if (entry.IsEncrypted && entry.Size != 0)
            {
                return ArchiveListing.Failed(ListingStatus.Encrypted);
            }

            if (entry.IsSplitAfter || entry.VolumeIndexFirst != entry.VolumeIndexLast)
            {
                return ArchiveListing.Failed(ListingStatus.MultiVolume);
            }

            if (!string.IsNullOrEmpty(entry.LinkTarget)
                || entry is RarEntry { IsRedir: true }
                || IsLink(entry.Attrib ?? 0)
                || (entry is RarEntry && ((entry.Attrib ?? 0) & UnixTypeMask) == UnixLink)) // RAR 4 made on Unix
            {
                return ArchiveListing.Failed(ListingStatus.ContainsLinks);
            }

            if (entry.IsDirectory)
            {
                if (entry.Size != 0)
                {
                    return ArchiveListing.Failed(ListingStatus.Unreadable);
                }

                continue;
            }

            // The library reports a missing checksum as zero (7Z) or throws (RAR). A real zero is
            // rare enough to be treated as missing, except for an empty file.
            uint? crc = entry.Crc is > 0 and <= uint.MaxValue ? (uint)entry.Crc : null;
            if (entry.Size == 0 && entry.Crc == 0)
            {
                crc = 0;
            }

            if (entry.Key is not { } key || !TryAdd(files, key, entry.Size, crc))
            {
                return ArchiveListing.Failed(ListingStatus.TooLarge);
            }
        }

        return new(ListingStatus.Complete, files);
    }

    /// <summary>
    /// The library hides the Unix type of 7Z entries, so the attributes are looked up in the
    /// header itself. They are found by their size and by what the library does tell of each.
    /// The author of an archive can place bytes that look the same, for example in a name, so
    /// every match counts, and more than a few are refused.
    /// </summary>
    internal static ListingStatus CheckSevenZipTypes(Stream stream, int?[] known)
    {
        const int maxCandidates = 16;
        if (known.All(a => a is null))
        {
            return ListingStatus.Complete;
        }

        var header = HeaderLimits.ReadSevenZipHeader(stream).AsSpan();
        var size = known.Length * sizeof(uint);
        var candidates = 0;
        var found = false;
        for (var at = 0; at + 2 + size <= header.Length; at++)
        {
            // All attributes are defined, and they are not stored elsewhere.
            if (header[at] != 1 || header[at + 1] != 0 || !HasPropertyStart(header[..at], size + 2))
            {
                continue;
            }

            if (++candidates > maxCandidates)
            {
                return ListingStatus.Unreadable;
            }

            var data = header.Slice(at + 2, size);
            var matches = true;
            var links = false;
            for (var i = 0; i < known.Length && matches; i++)
            {
                var attributes = BinaryPrimitives.ReadUInt32LittleEndian(data[(i * sizeof(uint))..]);
                matches = known[i] is { } low && (attributes & 0x7FFF) == ((uint)low & 0x7FFF);
                links |= ((attributes >> 16) & UnixTypeMask) == UnixLink;
            }

            if (matches && links)
            {
                return ListingStatus.ContainsLinks;
            }

            found |= matches;
        }

        return found ? ListingStatus.Complete : ListingStatus.Unreadable;
    }

    /// <summary>The attributes follow their type, 0x15, and their size in one to five bytes.</summary>
    private static bool HasPropertyStart(ReadOnlySpan<byte> before, int size)
    {
        for (var length = 1; length <= 5 && length < before.Length; length++)
        {
            var start = before[^(length + 1)..];
            if (start[0] == 0x15 && new HeaderLimits.Reader(start[1..].ToArray()) is var reader
                && reader.TryNumber(out var value) && reader.IsAtEnd && value == (ulong)size)
            {
                return true;
            }
        }

        return false;
    }

    public static bool IsLink(int attributes) =>
        (attributes & (int)FileAttributes.ReparsePoint) != 0 || ((attributes >> 16) & UnixTypeMask) == UnixLink;

    public static bool TryAdd(List<ArchiveEntry> files, string name, long size, uint? crc)
    {
        files.Add(new(name, size, crc));
        return files.Count <= ArchiveListing.MaxFiles;
    }
}

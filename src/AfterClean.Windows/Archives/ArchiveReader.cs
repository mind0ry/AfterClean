using System.Globalization;
using System.IO.Compression;
using System.Text;
using AfterClean.Core.Archives;
using AfterClean.Core.Files;
using AfterClean.Windows.Files;
using SharpCompress.Archives;
using SharpCompress.Archives.Rar;
using SharpCompress.Archives.SevenZip;
using SharpCompress.Common.Rar;

namespace AfterClean.Windows.Archives;

/// <summary>
/// Reads names, sizes and checksums. ZIP uses .NET itself; SharpCompress is used only for the
/// listings of RAR and 7Z. Nothing is decompressed to disk.
/// </summary>
public sealed class ArchiveReader(IFileScope scope) : IArchiveReader
{
    private const int UnixTypeMask = 0xF000;
    private const int UnixLink = 0xA000;

    static ArchiveReader() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public Task<ArchiveContents?> TryReadAsync(string path, CancellationToken cancellationToken) =>
        Task.Run(() => TryRead(path, cancellationToken), cancellationToken);

    private ArchiveContents? TryRead(string path, CancellationToken cancellationToken)
    {
        using var file = VerifiedFile.TryOpen(scope, path, out var status);
        if (file is null)
        {
            // Null means try again later, which would never end for a file that is refused.
            return status == FileStatus.InUse ? null
                : new(VerifiedFile.ReadPathSnapshot(path), ArchiveListing.Failed(ListingStatus.Unreadable));
        }

        try
        {
            using var stream = new FileStream(file.Handle, FileAccess.Read);
            var listing = Path.GetExtension(path).ToLowerInvariant() switch
            {
                // Split ZIP files keep the directory in the last part, named .zip.
                ".zip" when File.Exists(Path.ChangeExtension(path, ".z01")) =>
                    ArchiveListing.Failed(ListingStatus.MultiVolume),
                ".zip" => ReadChecked(HeaderLimits.CheckZip, ReadZip),
                ".7z" => ReadChecked(HeaderLimits.CheckSevenZip, ReadSevenZip),
                ".rar" => ReadRar(stream, cancellationToken),
                _ => ArchiveListing.Failed(ListingStatus.Unreadable),
            };

            ArchiveListing ReadChecked(
                Func<Stream, ListingStatus> check, Func<Stream, CancellationToken, ArchiveListing> read)
            {
                var status = check(stream);
                stream.Position = 0;
                return status == ListingStatus.Complete
                    ? read(stream, cancellationToken) : ArchiveListing.Failed(status);
            }

            return new(file.Snapshot, listing);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Damaged or hostile input can fail in many ways inside a parser.
            return new(file.Snapshot, ArchiveListing.Failed(ListingStatus.Unreadable));
        }
    }

    private static ArchiveListing ReadZip(Stream stream, CancellationToken cancellationToken)
    {
        // Names without the UTF-8 flag use the system's legacy code page, as archivers do here.
        var legacy = Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true, legacy);
        var files = new List<ArchiveEntry>();
        foreach (var entry in zip.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entry.IsEncrypted)
            {
                return ArchiveListing.Failed(ListingStatus.Encrypted);
            }

            if (IsLink(entry.ExternalAttributes))
            {
                return ArchiveListing.Failed(ListingStatus.ContainsLinks);
            }

            if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))
            {
                if (entry.Length != 0)
                {
                    return ArchiveListing.Failed(ListingStatus.Unreadable);
                }

                continue;
            }

            if (!TryAdd(files, entry.FullName, entry.Length, entry.Crc32))
            {
                return ArchiveListing.Failed(ListingStatus.TooLarge);
            }
        }

        return new(ListingStatus.Complete, files);
    }

    // Each format is opened by its own class, so that no other parser sees the file.
    private static ArchiveListing ReadRar(Stream stream, CancellationToken cancellationToken)
    {
        using var archive = RarArchive.Open(stream, new() { LeaveStreamOpen = true });
        var listing = ReadEntries(archive, cancellationToken);
        return archive.IsMultipartVolume() ? ArchiveListing.Failed(ListingStatus.MultiVolume) : listing;
    }

    private static ArchiveListing ReadSevenZip(Stream stream, CancellationToken cancellationToken)
    {
        using var archive = SevenZipArchive.Open(stream, new() { LeaveStreamOpen = true });
        return ReadEntries(archive, cancellationToken);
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

    private static bool IsLink(int attributes) =>
        (attributes & (int)FileAttributes.ReparsePoint) != 0 || ((attributes >> 16) & UnixTypeMask) == UnixLink;

    private static bool TryAdd(List<ArchiveEntry> files, string name, long size, uint? crc)
    {
        files.Add(new(name, size, crc));
        return files.Count <= ArchiveListing.MaxFiles;
    }
}

using System.Globalization;
using System.IO.Compression;
using System.Text;
using AfterClean.Core.Archives;
using AfterClean.Core.Files;
using AfterClean.Windows.Files;

namespace AfterClean.Windows.Archives;

/// <summary>
/// Reads names, sizes and checksums. ZIP uses .NET itself; SharpCompress is used only for the
/// listings of RAR and 7Z. Nothing is decompressed to disk.
/// </summary>
public sealed class ArchiveReader(IFileScope scope) : IArchiveReader
{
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
                ".7z" => ReadChecked(HeaderLimits.CheckSevenZip, RarAndSevenZip.ReadSevenZip),
                ".rar" => RarAndSevenZip.ReadRar(stream, cancellationToken),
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

            if (RarAndSevenZip.IsLink(entry.ExternalAttributes))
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

            if (!RarAndSevenZip.TryAdd(files, entry.FullName, entry.Length, entry.Crc32))
            {
                return ArchiveListing.Failed(ListingStatus.TooLarge);
            }
        }

        return new(ListingStatus.Complete, files);
    }
}

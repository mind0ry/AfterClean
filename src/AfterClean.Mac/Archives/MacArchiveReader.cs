using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using AfterClean.Core.Archives;
using AfterClean.Core.Files;
using AfterClean.Mac.Files;
using AfterClean.Windows.Archives;

namespace AfterClean.Mac.Archives;

/// <summary>Reads names, sizes and checksums of ZIP, RAR and 7Z files. Extracts nothing.</summary>
internal sealed class MacArchiveReader(MacScope scope) : IArchiveReader
{
    private const int TypeMask = 0xF000;
    private const int LinkType = 0xA000;
    private const int FileType = 0x8000;
    private const int MaxLinkLength = 1023;

    static MacArchiveReader() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public Task<ArchiveContents?> TryReadAsync(string path, CancellationToken cancellationToken) =>
        Task.Run(() => TryRead(path, cancellationToken), cancellationToken);

    private ArchiveContents? TryRead(string path, CancellationToken cancellationToken)
    {
        using var file = VerifiedArchive.TryOpen(scope, path, out _);
        if (file is null)
        {
            // Null means try again later, which would never end for a file that is refused.
            return new(Native.Read(path).Snapshot, ArchiveListing.Failed(ListingStatus.Unreadable));
        }

        ArchiveListing listing;
        try
        {
            using var stream = new FileStream(file.Handle, FileAccess.Read);
            listing = Path.GetExtension(path).ToLowerInvariant() switch
            {
                // Split ZIP files keep the directory in the last part, named .zip.
                ".zip" when File.Exists(Path.ChangeExtension(path, ".z01")) =>
                    ArchiveListing.Failed(ListingStatus.MultiVolume),
                ".zip" => ReadChecked(HeaderLimits.CheckZip, ReadZip),
                ".7z" => WithoutFolderViews(ReadChecked(HeaderLimits.CheckSevenZip, RarAndSevenZip.ReadSevenZip)),
                ".rar" => WithoutFolderViews(RarAndSevenZip.ReadRar(stream, cancellationToken)),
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

            if (!file.IsUnchanged())
            {
                return null; // Being written, or its attributes were. Look again.
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Damaged or hostile input can fail in many ways inside a parser.
            listing = ArchiveListing.Failed(ListingStatus.Unreadable);
        }

        return new(file.Snapshot, listing);
    }

    /// <summary>
    /// Leaves out ".DS_Store", see <see cref="IsMacMetadata"/>. A "._name" file stays: if it was
    /// not extracted as a file, its content cannot be compared, and the archive is kept.
    /// </summary>
    private static ArchiveListing WithoutFolderViews(ArchiveListing listing) => listing with
    {
        Files = [.. listing.Files.Where(f => f.Path[(f.Path.LastIndexOf('/') + 1)..] != ".DS_Store")],
    };

    /// <summary>
    /// The Finder writes UTF-8 names without marking them. Names that are not valid UTF-8 come
    /// from elsewhere and use an old code page. A wrong guess only means that no file matches.
    /// </summary>
    private static ArchiveListing ReadZip(Stream stream, CancellationToken cancellationToken)
    {
        try
        {
            return ReadZip(stream, new UTF8Encoding(false, throwOnInvalidBytes: true), cancellationToken);
        }
        catch (Exception e) when (e is DecoderFallbackException or { InnerException: DecoderFallbackException })
        {
            return ReadZip(
                stream, Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage), cancellationToken);
        }
    }

    private static ArchiveListing ReadZip(Stream stream, Encoding names, CancellationToken cancellationToken)
    {
        stream.Position = 0;
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true, names);
        var files = new List<ArchiveEntry>();
        foreach (var entry in zip.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entry.IsEncrypted)
            {
                return ArchiveListing.Failed(ListingStatus.Encrypted);
            }

            var type = (entry.ExternalAttributes >> 16) & TypeMask;
            if (entry.FullName.EndsWith('/'))
            {
                if (entry.Length != 0)
                {
                    return ArchiveListing.Failed(ListingStatus.Unreadable);
                }

                continue;
            }

            // A link is stored as a file that contains its target, so size and checksum are those
            // of the target text. The extracted link is compared in the same way.
            if (type is not (0 or FileType or LinkType) || (type == LinkType && entry.Length > MaxLinkLength))
            {
                return ArchiveListing.Failed(ListingStatus.ContainsLinks);
            }

            if (IsMacMetadata(entry.FullName))
            {
                if (!entry.FullName.EndsWith("/.DS_Store", StringComparison.Ordinal)
                    && entry.FullName != ".DS_Store" && !HasOnlyAttributes(entry))
                {
                    return ArchiveListing.Failed(ListingStatus.Unreadable);
                }

                continue;
            }

            files.Add(new(entry.FullName, entry.Length, entry.Crc32, type == LinkType));
            if (files.Count > ArchiveListing.MaxFiles)
            {
                return ArchiveListing.Failed(ListingStatus.TooLarge);
            }
        }

        return new(ListingStatus.Complete, files);
    }

    /// <summary>
    /// False if the AppleDouble file holds a resource fork, or is not one. Some old fonts and
    /// clippings have all their content there, and it cannot be compared here.
    /// </summary>
    private static bool HasOnlyAttributes(ZipArchiveEntry entry)
    {
        const int headerSize = 26, itemSize = 12, maxItems = 16;
        Span<byte> data = stackalloc byte[headerSize + (maxItems * itemSize)];
        using var stream = entry.Open();
        var length = stream.ReadAtLeast(data, data.Length, throwOnEndOfStream: false);
        if (length < headerSize || BinaryPrimitives.ReadUInt32BigEndian(data) != 0x00051607)
        {
            return false;
        }

        var items = BinaryPrimitives.ReadUInt16BigEndian(data[24..]);
        if (items > maxItems || length < headerSize + (items * itemSize))
        {
            return false;
        }

        for (var i = 0; i < items; i++)
        {
            var item = data[(headerSize + (i * itemSize))..];
            if (BinaryPrimitives.ReadUInt32BigEndian(item) == 2 && BinaryPrimitives.ReadUInt32BigEndian(item[8..]) != 0)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// "__MACOSX/…/._name" holds attributes of "name"; the Finder applies them and creates no
    /// such file. ".DS_Store" holds the view of a folder, which the Finder rewrites at any time.
    /// Neither can be compared, and neither is content.
    /// </summary>
    internal static bool IsMacMetadata(string name)
    {
        var leaf = name[(name.LastIndexOf('/') + 1)..];
        return leaf == ".DS_Store"
            || (name.StartsWith("__MACOSX/", StringComparison.Ordinal) && leaf.StartsWith("._", StringComparison.Ordinal));
    }
}

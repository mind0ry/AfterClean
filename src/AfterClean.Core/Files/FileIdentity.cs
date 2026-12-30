using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace AfterClean.Core.Files;

/// <summary>Identity read from an open handle. Any difference means a different file.</summary>
public sealed record FileIdentity(
    ulong VolumeSerial,
    UInt128 FileId,
    long Size,
    DateTimeOffset LastWriteUtc,
    string Sha256)
{
    /// <summary>Always 64 uppercase hex digits, so a missing hash can never compare equal.</summary>
    public string Sha256 { get; init => field = NormalizeHash(value); } = NormalizeHash(Sha256);

    /// <summary>Stands for this identity in stored state without revealing a path or name.</summary>
    public string Fingerprint => Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(
        string.Create(CultureInfo.InvariantCulture, $"{VolumeSerial}|{FileId}|{Size}|{LastWriteUtc.UtcTicks}|{Sha256}"))));

    private static string NormalizeHash(string value) =>
        value is { Length: 64 } && value.All(char.IsAsciiHexDigit)
            ? value.ToUpperInvariant()
            : throw new ArgumentException("A SHA-256 value must be 64 hex digits.", nameof(value));
}

public enum FileStatus
{
    NotChecked = 0,
    Verified,
    Missing,
    InUse,
    AccessDenied,
    OutsideRoot,
    RootChanged,
    LinkInPath,
    HardLinked,
    UnsupportedVolume,
    UnsupportedType,
    Error,
}

/// <summary>An identity is available only when every mandatory check passed.</summary>
public readonly record struct FileInspection
{
    private FileInspection(FileStatus status, FileIdentity? identity, DateTimeOffset? changedAt) =>
        (Status, Identity, ChangedAt) = (status, identity, changedAt);

    public FileStatus Status { get; }
    public FileIdentity? Identity { get; }

    /// <summary>
    /// The file system's own change time (not the last-write time, which programs can set), read
    /// from the same handle. Null means unknown.
    /// </summary>
    public DateTimeOffset? ChangedAt { get; }

    public static FileInspection Verified(FileIdentity identity, DateTimeOffset? changedAt = null)
    {
        ArgumentNullException.ThrowIfNull(identity);
        return new(FileStatus.Verified, identity, changedAt);
    }

    public static FileInspection Rejected(FileStatus status) => status == FileStatus.Verified
        ? throw new ArgumentException("A verified file needs an identity.", nameof(status))
        : new(status, null, null);
}

/// <summary>Calls may overlap, and must release their handles when cancelled.</summary>
public interface IFileInspector
{
    /// <summary>
    /// Reports Verified only after checking all of: component-wise containment in the Downloads
    /// root, the root's own identity, no reparse point in any path component, a supported local
    /// volume, a supported file type, exactly one hard link, no active writer, and an identity
    /// and hash read from one handle.
    /// </summary>
    Task<FileInspection> InspectAsync(string path, CancellationToken cancellationToken);
}

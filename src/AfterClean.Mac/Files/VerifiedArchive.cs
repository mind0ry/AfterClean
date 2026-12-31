using System.Security.Cryptography;
using AfterClean.Core.Files;
using Microsoft.Win32.SafeHandles;

namespace AfterClean.Mac.Files;

/// <summary>
/// An archive that passed every location check, held open. macOS cannot keep other programs from
/// writing to it, so everything read is compared with the state before and after.
/// </summary>
internal sealed class VerifiedArchive : IDisposable
{
    private const int BufferSize = 1024 * 1024;

    private readonly string _path;
    private readonly MacScope _scope;
    private readonly FileFacts _facts;

    private VerifiedArchive(MacScope scope, string path, SafeFileHandle handle, FileFacts facts) =>
        (_scope, _path, Handle, _facts) = (scope, path, handle, facts);

    public SafeFileHandle Handle { get; }
    public FileSnapshot Snapshot => _facts.Snapshot;

    /// <summary>Returns null, with the reason, when any check fails.</summary>
    public static VerifiedArchive? TryOpen(MacScope scope, string path, out FileStatus status)
    {
        SafeFileHandle? handle = null;
        try
        {
            if (Path.GetExtension(path).ToLowerInvariant() is not (".zip" or ".rar" or ".7z"))
            {
                status = FileStatus.UnsupportedType;
                return null;
            }

            status = MacFolder.IsInsideApp(path) ? FileStatus.OutsideRoot : scope.CheckLocation(path);
            if (status != FileStatus.Verified)
            {
                return null;
            }

            handle = Native.Open(path);
            var facts = Native.Read(handle);

            // The folder may have been swapped between its check and the open.
            status = !facts.IsFile ? FileStatus.UnsupportedType
                : facts.IsPlaceholder ? FileStatus.LinkInPath
                : !scope.IsOnVolume(facts) ? FileStatus.UnsupportedVolume
                : facts.Links != 1 ? FileStatus.HardLinked
                : scope.CheckLocation(path);
            if (status != FileStatus.Verified)
            {
                return null;
            }

            var archive = new VerifiedArchive(scope, path, handle, facts);
            handle = null;
            return archive;
        }
        catch (Exception e)
        {
            status = Native.ToStatus(e);
            return null;
        }
        finally
        {
            handle?.Dispose();
        }
    }

    /// <summary>The change time covers writes that restore the write time.</summary>
    public bool IsUnchanged() => Native.Read(Handle) == _facts;

    /// <summary>The path still leads to the file that is held open, and that file is the same.</summary>
    public bool IsStillInPlace()
    {
        try
        {
            using var now = Native.Open(_path);
            return _scope.CheckLocation(_path) == FileStatus.Verified && Native.Read(now) == Native.Read(Handle)
                && Native.Read(now) is { Links: 1 } facts && facts.Snapshot == Snapshot;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Hashes the content, then confirms that nothing changed meanwhile.</summary>
    public async Task<FileInspection> InspectAsync(CancellationToken cancellationToken)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[BufferSize];
        long offset = 0;
        int read;
        while ((read = await RandomAccess.ReadAsync(Handle, buffer, offset, cancellationToken).ConfigureAwait(false)) > 0)
        {
            hash.AppendData(buffer, 0, read);
            offset += read;
        }

        if (offset != Snapshot.Size || !IsUnchanged())
        {
            return FileInspection.Rejected(FileStatus.InUse);
        }

        var identity = new FileIdentity(
            Snapshot.VolumeSerial, Snapshot.FileId, Snapshot.Size, Snapshot.LastWriteUtc,
            Convert.ToHexString(hash.GetHashAndReset()));

        // Not the change time: opening a file in the Finder sets it by noting the last use. The
        // time when it came into the folder also covers a file moved or copied there.
        DateTimeOffset? changedAt = Native.GetAddedTime(Handle) is { } added
            ? added > Snapshot.LastWriteUtc ? added : Snapshot.LastWriteUtc : null;
        return FileInspection.Verified(identity, changedAt);
    }

    public void Dispose() => Handle.Dispose();
}

internal sealed class MacFileInspector(MacScope scope) : IFileInspector, IFileSnapshotReader
{
    public async Task<FileInspection> InspectAsync(string path, CancellationToken cancellationToken)
    {
        using var file = VerifiedArchive.TryOpen(scope, path, out var status);
        if (file is null)
        {
            return FileInspection.Rejected(status);
        }

        try
        {
            return await file.InspectAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return FileInspection.Rejected(Native.ToStatus(e));
        }
    }

    /// <summary>
    /// A link gives its own identity, because archives can contain links; it is never followed.
    /// </summary>
    public FileSnapshot? TryRead(string path)
    {
        try
        {
            return scope.Contains(path) && Native.Read(path) is { IsPlaceholder: false } facts && (facts.IsFile || facts.IsLink) && scope.IsOnVolume(facts)
                ? facts.Snapshot : null;
        }
        catch (Exception)
        {
            return null;
        }
    }
}

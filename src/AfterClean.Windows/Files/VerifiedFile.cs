using System.Security.Cryptography;
using AfterClean.Core.Files;
using AfterClean.Core.Observation;
using AfterClean.Core.Evidence;
using Microsoft.Win32.SafeHandles;

namespace AfterClean.Windows.Files;

/// <summary>
/// A download that passed every location check, held open so that it cannot be written, renamed
/// or deleted until this is disposed.
/// </summary>
internal sealed class VerifiedFile : IDisposable
{
    private const int BufferSize = 1024 * 1024;

    private VerifiedFile(SafeFileHandle handle, FileSnapshot snapshot) => (Handle, Snapshot) = (handle, snapshot);

    public SafeFileHandle Handle { get; }
    public FileSnapshot Snapshot { get; }

    /// <summary>Returns null, with the reason, when any check fails.</summary>
    /// <param name="allowMove">Lets others move or delete the file while it is open, but never write.</param>
    public static VerifiedFile? TryOpen(
        IFileScope scope, string path, out FileStatus status, bool allowMove = false)
    {
        SafeFileHandle? handle = null;
        try
        {
            if (DownloadTracker.KindOf(path) == CandidateKind.Unknown)
            {
                status = FileStatus.UnsupportedType;
                return null;
            }

            status = scope.CheckLocation(path);
            if (status != FileStatus.Verified)
            {
                return null;
            }

            // Sharing only reads fails if a writer exists, and blocks new ones while open.
            var share = allowMove ? FileShare.Read | FileShare.Delete : FileShare.Read;
            handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, share, FileOptions.SequentialScan);

            // The path may have been swapped after the check, so check what was really opened.
            if (!string.Equals(NativeMethods.GetFinalPath(handle), path, StringComparison.OrdinalIgnoreCase)
                || PathChecks.IsLinkOrPlaceholder(File.GetAttributes(handle)))
            {
                status = FileStatus.LinkInPath;
                return null;
            }

            // The root may have been swapped between its check and the open.
            status = scope.CheckLocation(path);
            if (status != FileStatus.Verified)
            {
                return null;
            }

            if (NativeMethods.GetLinkCount(handle) != 1)
            {
                status = FileStatus.HardLinked;
                return null;
            }

            var file = new VerifiedFile(handle, ReadSnapshot(handle));
            handle = null;
            return file;
        }
        catch (Exception e)
        {
            status = PathChecks.ToStatus(e);
            return null;
        }
        finally
        {
            handle?.Dispose();
        }
    }

    /// <summary>What the path leads to now. Throws if there is nothing.</summary>
    public static FileSnapshot ReadPathSnapshot(string path)
    {
        using var handle = NativeMethods.OpenForMetadata(path);
        return ReadSnapshot(handle);
    }

    public static FileSnapshot ReadSnapshot(SafeFileHandle handle)
    {
        var (volume, id) = NativeMethods.GetFileId(handle);
        return new(volume, id, RandomAccess.GetLength(handle), new(File.GetLastWriteTimeUtc(handle)));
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

        if (NativeMethods.GetLinkCount(Handle) != 1)
        {
            return FileInspection.Rejected(FileStatus.HardLinked);
        }

        if (offset != Snapshot.Size || ReadSnapshot(Handle) != Snapshot)
        {
            return FileInspection.Rejected(FileStatus.InUse);
        }

        var identity = new FileIdentity(
            Snapshot.VolumeSerial,
            Snapshot.FileId,
            Snapshot.Size,
            Snapshot.LastWriteUtc,
            Convert.ToHexString(hash.GetHashAndReset()));
        return FileInspection.Verified(identity, NativeMethods.GetChangeTime(Handle));
    }

    public void Dispose() => Handle.Dispose();
}

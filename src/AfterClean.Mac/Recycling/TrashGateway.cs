using AfterClean.Core.Approval;
using AfterClean.Core.Files;
using AfterClean.Mac.Files;

namespace AfterClean.Mac.Recycling;

internal interface ITrash
{
    /// <summary>Moves the file with NSFileManager's trashItem, which never deletes. False if it reports an error.</summary>
    bool TryMove(string path);
}

/// <summary>
/// Rechecks the archive, holds it open, and asks macOS to move it to the Trash. The open file
/// then shows where it ended up.
/// </summary>
/// <remarks>
/// Remaining race: macOS works by path. Between the last check and its own access another program
/// could put a different file there, which would then go to the Trash. That is reported as an
/// unknown outcome instead of success.
/// </remarks>
internal sealed class TrashGateway(MacScope scope, ITrash trash, Func<string, bool> isInTrash) : IRecycleGateway
{
    public TrashGateway(MacScope scope, ITrash trash)
        : this(scope, trash, IsInTrash)
    {
    }

    public Task<RecycleResult> RecycleAsync(
        string path, FileIdentity expected, Func<bool> tryCommit, CancellationToken cancellationToken) =>
        Task.Run(() => MoveAsync(path, expected, tryCommit, cancellationToken), CancellationToken.None);

    /// <summary>The Trash of the home folder, or the one that iCloud Drive keeps for its files.</summary>
    internal static bool IsInTrash(string path) =>
        path.StartsWith(MacFolder.Home + "/.Trash/", StringComparison.OrdinalIgnoreCase)
        || (path.StartsWith(MacFolder.Home + "/Library/Mobile Documents/", StringComparison.OrdinalIgnoreCase)
            && path.Contains("/.Trash/", StringComparison.OrdinalIgnoreCase));

    private async Task<RecycleResult> MoveAsync(
        string path, FileIdentity expected, Func<bool> tryCommit, CancellationToken cancellationToken)
    {
        using var file = VerifiedArchive.TryOpen(scope, path, out _);
        if (file is null
            || (await file.InspectAsync(cancellationToken).ConfigureAwait(false)).Identity is not { } current
            || current != expected
            || !file.IsStillInPlace())
        {
            return RecycleResult.IdentityMismatch;
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (!tryCommit())
        {
            return RecycleResult.NotCommitted;
        }

        var moved = trash.TryMove(path);
        return moved && isInTrash(Native.GetPath(file.Handle)) && Native.Read(file.Handle).Snapshot == file.Snapshot
                ? RecycleResult.Recycled
            : !moved && file.IsStillInPlace() ? RecycleResult.Failed
            : RecycleResult.Unknown;
    }
}

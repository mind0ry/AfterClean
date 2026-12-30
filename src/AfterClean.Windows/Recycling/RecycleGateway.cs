using AfterClean.Core.Approval;
using AfterClean.Core.Files;
using AfterClean.Windows.Files;

namespace AfterClean.Windows.Recycling;

/// <summary>
/// Rechecks the file, holds it open without allowing writes, and asks the shell to recycle it.
/// The open handle then shows where that very file ended up.
/// </summary>
/// <remarks>
/// Remaining race: the shell works by path. Between the last identity check in its callback and
/// its own open, another program could rename the file and put a different one in its place.
/// That would recycle the other file, and the handle check reports it as an unknown outcome
/// instead of success. If the bin is turned off in that same moment, Windows asks the user
/// before deleting permanently; the app never answers that question itself.
/// </remarks>
public sealed class RecycleGateway : IRecycleGateway
{
    /// <summary>Extraction programs, previews and virus scanners often let go shortly after.</summary>
    internal static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(5);

    private readonly IFileScope _scope;
    private readonly IRecycleBinSettings _settings;
    private readonly IShellRecycler _shell;
    private readonly Func<string, bool> _isInBin;

    /// <param name="log">Gets the error codes of the shell, without names or paths.</param>
    public RecycleGateway(IFileScope scope, Action<string>? log = null)
        : this(scope, new RecycleBinSettings(), new ShellRecycler(log), IsInRecycleBin)
    {
    }

    internal RecycleGateway(
        IFileScope scope, IRecycleBinSettings settings, IShellRecycler shell, Func<string, bool> isInBin) =>
        (_scope, _settings, _shell, _isInBin) = (scope, settings, shell, isInBin);

    public Task<RecycleResult> RecycleAsync(
        string path, FileIdentity expected, Func<bool> tryCommit, CancellationToken cancellationToken)
    {
        // The shell needs an STA thread, and may keep it busy with a dialog.
        var completion = new TaskCompletionSource<RecycleResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                completion.SetResult(Recycle(path, expected, tryCommit, cancellationToken));
            }
            catch (Exception e)
            {
                completion.SetException(e);
            }
        })
        {
            IsBackground = true,
            Name = "Recycle",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }

    internal static bool IsInRecycleBin(string path) =>
        path.StartsWith(Path.GetPathRoot(path) + @"$Recycle.Bin\", StringComparison.OrdinalIgnoreCase);

    private RecycleResult Recycle(
        string path, FileIdentity expected, Func<bool> tryCommit, CancellationToken cancellationToken)
    {
        if (!_settings.CanHold(path, expected.Size))
        {
            return RecycleResult.Unavailable;
        }

        using var file = VerifiedFile.TryOpen(_scope, path, out _, allowMove: true);
        if (file is null
            || file.InspectAsync(cancellationToken).GetAwaiter().GetResult().Identity is not { } current
            || current != expected
            || !IsStillAt(file, path))
        {
            return RecycleResult.IdentityMismatch;
        }

        // Before the commit, so that the shell is still called only once.
        for (var since = Environment.TickCount64; NativeMethods.IsMoveBlocked(path);)
        {
            if (Environment.TickCount64 - since >= MaxWait.TotalMilliseconds)
            {
                return RecycleResult.InUse;
            }

            cancellationToken.WaitHandle.WaitOne(200);
            cancellationToken.ThrowIfCancellationRequested();
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (!tryCommit())
        {
            return RecycleResult.NotCommitted;
        }

        var outcome = _shell.Recycle(
            path, () => _settings.CanHold(path, expected.Size) && IsStillAt(file, path));
        var place = NativeMethods.GetFinalPath(file.Handle);
        var untouched = string.Equals(place, path, StringComparison.OrdinalIgnoreCase)
            && VerifiedFile.ReadPathSnapshot(path) == file.Snapshot;
        return outcome switch
        {
            ShellOutcome.Recycled when _isInBin(place) => RecycleResult.Recycled,
            ShellOutcome.Cancelled when untouched => RecycleResult.Cancelled,
            ShellOutcome.Refused when untouched => RecycleResult.Unavailable,
            ShellOutcome.Failed when untouched => RecycleResult.Failed,
            _ => RecycleResult.Unknown,
        };
    }

    /// <summary>The path still leads to the file that is held open.</summary>
    private bool IsStillAt(VerifiedFile file, string path) =>
        _scope.CheckLocation(path) == FileStatus.Verified && VerifiedFile.ReadPathSnapshot(path) == file.Snapshot;
}

using System.Runtime.InteropServices;

namespace AfterClean.Windows.Recycling;

internal enum ShellOutcome
{
    Unknown = 0,

    /// <summary>The shell reported this item as deleted and gave its new place in the bin.</summary>
    Recycled,
    Failed,
    Cancelled,

    /// <summary>The shell was about to delete without recycling, or the last check refused.</summary>
    Refused,
}

internal interface IShellRecycler
{
    /// <summary>Must be called on an STA thread.</summary>
    /// <param name="mayDelete">Asked by the shell's own callback right before the item is processed.</param>
    ShellOutcome Recycle(string path, Func<bool> mayDelete);
}

/// <summary>The only place that asks Windows to move a file. Recycles or does nothing.</summary>
internal sealed class ShellRecycler(Action<string>? log = null) : IShellRecycler
{
    // FOF_NOCONFIRMATION is deliberately absent: it would answer yes to a permanent deletion.
    internal const uint Flags =
        0x00080000 // FOFX_RECYCLEONDELETE
        | 0x20000000 // FOFX_ADDUNDORECORD
        | 0x00100000 // FOFX_EARLYFAILURE
        | 0x4000 // FOF_WANTNUKEWARNING
        | 0x0400 // FOF_NOERRORUI
        | 0x0004; // FOF_SILENT

    private static readonly Guid FileOperationClass = new("3ad05575-8857-4850-9277-11b85bdb8e09");

    public ShellOutcome Recycle(string path, Func<bool> mayDelete)
    {
        var sink = new Sink(mayDelete);
        var operation = Prepare(path, sink);
        try
        {
            var result = operation.PerformOperations();
            var outcome = sink.GetOutcome(result, operation.GetAnyOperationsAborted());
            if (outcome != ShellOutcome.Recycled)
            {
                log?.Invoke($"Shell: {outcome}, 0x{result:X8}, item 0x{sink.ItemResult ?? 0:X8}");
            }

            return outcome;
        }
        finally
        {
            Marshal.FinalReleaseComObject(operation);
        }
    }

    /// <summary>Queues the request. Nothing happens to the file until PerformOperations.</summary>
    internal static IFileOperation Prepare(string path, IFileOperationProgressSink sink)
    {
        var operation = (IFileOperation)Activator.CreateInstance(Type.GetTypeFromCLSID(FileOperationClass, true)!)!;
        try
        {
            operation.SetOperationFlags(Flags);
            operation.Advise(sink);
            SHCreateItemFromParsingName(path, 0, typeof(IShellItem).GUID, out var item);
            operation.DeleteItem(item, 0);
            Marshal.ReleaseComObject(item);
            return operation;
        }
        catch
        {
            Marshal.FinalReleaseComObject(operation);
            throw;
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, PreserveSig = false)]
    private static extern void SHCreateItemFromParsingName(string path, nint context, in Guid iid, out IShellItem item);

    internal sealed class Sink(Func<bool> mayDelete) : IFileOperationProgressSink
    {
        private const uint RecycleIfPossible = 0x80; // TSF_DELETE_RECYCLE_IF_POSSIBLE
        private const int Ok = 0;
        private const int Abort = unchecked((int)0x80004004); // E_ABORT; cancels before anything is deleted

        private bool _refused;
        private int _deleted;
        private int? _result;
        private bool _inBin;

        public int? ItemResult => _result;

        public int PreDeleteItem(uint flags, nint item)
        {
            try
            {
                _refused = (flags & RecycleIfPossible) == 0 || !mayDelete();
            }
            catch (Exception)
            {
                _refused = true;
            }

            return _refused ? Abort : Ok;
        }

        public int PostDeleteItem(uint flags, nint item, int result, nint created)
        {
            _deleted++;
            _result = result;
            _inBin = created != 0; // Null means that the item was deleted permanently.
            return Ok;
        }

        public ShellOutcome GetOutcome(int performed, bool aborted) => this switch
        {
            { _refused: true, _result: null or < 0 } => ShellOutcome.Refused,
            { _deleted: 1, _result: >= 0, _inBin: true } when performed >= 0 && !aborted && !_refused =>
                ShellOutcome.Recycled,
            { _deleted: 0 } when aborted => ShellOutcome.Cancelled,
            { _deleted: 0 } when performed < 0 => ShellOutcome.Failed,
            { _deleted: 1, _result: < 0 } => ShellOutcome.Failed,
            _ => ShellOutcome.Unknown,
        };

        public int StartOperations() => Ok;

        public int FinishOperations(int result) => Ok;

        // Only one deletion is ever requested; anything else is refused.
        public int PreRenameItem(uint flags, nint item, nint name) => Abort;

        public int PostRenameItem(uint flags, nint item, nint name, int result, nint created) => Ok;

        public int PreMoveItem(uint flags, nint item, nint folder, nint name) => Abort;

        public int PostMoveItem(uint flags, nint item, nint folder, nint name, int result, nint created) => Ok;

        public int PreCopyItem(uint flags, nint item, nint folder, nint name) => Abort;

        public int PostCopyItem(uint flags, nint item, nint folder, nint name, int result, nint created) => Ok;

        public int PreNewItem(uint flags, nint folder, nint name) => Abort;

        public int PostNewItem(
            uint flags, nint folder, nint name, nint template, uint attributes, int result, nint item) => Ok;

        public int UpdateProgress(uint total, uint done) => Ok;

        public int ResetTimer() => Ok;

        public int PauseTimer() => Ok;

        public int ResumeTimer() => Ok;
    }
}

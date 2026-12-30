using AfterClean.Core.Candidates;
using AfterClean.Core.Files;

namespace AfterClean.Core.Installers;

/// <summary>Structured fields of one MsiInstaller event. Message text is never used.</summary>
/// <param name="PackagePath">1040 and 1042 only.</param>
/// <param name="ClientProcessId">1040 and 1042 only.</param>
/// <param name="Status">1033 only: the Windows Installer result code.</param>
/// <param name="ProductCode">1033 and 11707, from the event's binary data.</param>
public sealed record MsiEvent(
    int Id,
    long RecordId,
    DateTimeOffset Time,
    bool ByCurrentUser,
    EpochStamp Stamp,
    string? PackagePath = null,
    int? ClientProcessId = null,
    int? Status = null,
    Guid? ProductCode = null)
{
    public const int TransactionBegin = 1040;
    public const int TransactionEnd = 1042;
    public const int InstallCompleted = 1033;
    public const int InstallSucceeded = 11707;
}

/// <summary>ProductCode read from an MSI, tied to the exact file it was read from.</summary>
/// <param name="ProductName">For display only.</param>
public sealed record MsiPackage(FileSnapshot File, Guid ProductCode, string? ProductName = null);

public interface IMsiPackageReader
{
    /// <summary>
    /// Reads metadata only, while blocking writers; runs nothing. Null if anything fails.
    /// </summary>
    Task<MsiPackage?> TryReadAsync(string path, CancellationToken cancellationToken);
}

/// <summary>The process that asked for an installation. The start time guards against PID reuse.</summary>
/// <param name="OpenedFile">The file that the user opened in Windows Explorer to start it, if so.</param>
public sealed record MsiClient(int ProcessId, DateTimeOffset StartedAt, string? OpenedFile = null);

/// <summary>Read-only questions to Windows. Nothing here changes an installation.</summary>
public interface IMsiSystem
{
    /// <summary>
    /// The process, only if it is Windows' own msiexec in the current user's session and was
    /// already running at the given time. Null when any of that cannot be confirmed.
    /// </summary>
    MsiClient? FindClient(int processId, DateTimeOffset runningAt);

    /// <summary>False only when the process is known to have ended.</summary>
    bool IsRunning(MsiClient client);

    /// <summary>True if Windows Installer reports the product as installed for this user.</summary>
    bool IsInstalled(Guid productCode);
}

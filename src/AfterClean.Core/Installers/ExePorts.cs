namespace AfterClean.Core.Installers;

/// <summary>One process of the current session. The start time tells apart reused numbers.</summary>
public readonly record struct ProcessKey(int Id, DateTimeOffset StartedAt);

public readonly record struct ProcessEntry(ProcessKey Key, int ParentId);

/// <summary>A process that is held open, so that its exit code can be read after it ended.</summary>
public interface IExeProcess : IDisposable
{
    string Path { get; }

    /// <summary>Runs from a folder of installed programs, so it is not the installer's own part.</summary>
    bool IsInstalledProgram { get; }

    /// <summary>
    /// Its name points to an installer or updater, wherever it is. Some installers continue from
    /// a program folder. This is only a reason to wait for it.
    /// </summary>
    bool IsNamedInstaller { get; }

    /// <summary>Null while it runs or when it is not known.</summary>
    int? ExitCode { get; }
}

/// <summary>What the file says about itself. Never proof on its own.</summary>
public sealed record ExeInfo(string? ProductName, string? Description, string? Company);

/// <summary>One visible entry of the Windows list of installed apps.</summary>
/// <param name="Id">Registry location, unique in the list.</param>
/// <param name="Folder">Where it says it is installed.</param>
/// <param name="OtherFolders">Of its icon and uninstaller. Only a reason to keep files there.</param>
public sealed record InstalledApp(
    string Id, string Name, string? Version, string? Publisher, string? Folder, IReadOnlyList<string>? OtherFolders = null);

/// <summary>Read-only questions to Windows. Needs no elevation.</summary>
public interface IExeSystem
{
    /// <summary>May be called from several threads.</summary>
    IReadOnlyList<ProcessEntry> GetProcesses();

    /// <summary>Null when it is gone or not accessible.</summary>
    IExeProcess? TryOpen(ProcessKey process);

    ExeInfo? TryReadInfo(string path);

    /// <summary>Null when the list could not be read completely.</summary>
    IReadOnlyList<InstalledApp>? GetInstalledApps();

    /// <summary>Files that Windows will replace at the next restart. Null when not known.</summary>
    IReadOnlySet<string>? GetPendingReplacements();
}

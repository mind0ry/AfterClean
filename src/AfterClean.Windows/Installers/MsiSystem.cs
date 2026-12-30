using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using AfterClean.Core.Installers;
using Microsoft.Win32.SafeHandles;

namespace AfterClean.Windows.Installers;

/// <summary>Read-only questions about processes and installed products. Needs no elevation.</summary>
public sealed partial class MsiSystem : IMsiSystem
{
    private const uint QueryLimitedInformation = 0x1000;
    private const int InstalledForUser = 5; // INSTALLSTATE_DEFAULT

    public MsiClient? FindClient(int processId, DateTimeOffset runningAt)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            using var self = Process.GetCurrentProcess();
            var startedAt = new DateTimeOffset(process.StartTime);
            return IsPlausible(process.SessionId, self.SessionId, startedAt, runningAt) && IsWindowsInstaller(processId)
                ? new(processId, startedAt, FindOpenedFile(processId, startedAt)) : null;
        }
        catch (Exception)
        {
            // Already gone, or not accessible without elevation: not verifiable.
            return null;
        }
    }

    public bool IsRunning(MsiClient client)
    {
        try
        {
            using var process = Process.GetProcessById(client.ProcessId);
            return !process.HasExited && new DateTimeOffset(process.StartTime) == client.StartedAt;
        }
        catch (ArgumentException)
        {
            return false; // No such process.
        }
        catch (Exception)
        {
            return true; // Not known to have ended.
        }
    }

    public bool IsInstalled(Guid productCode) =>
        MsiQueryProductStateW(productCode.ToString("B").ToUpperInvariant()) == InstalledForUser;

    /// <summary>A process that started after the event only reuses the number of the real one.</summary>
    internal static bool IsPlausible(int session, int ownSession, DateTimeOffset startedAt, DateTimeOffset runningAt) =>
        session == ownSession && startedAt <= runningAt;

    internal static bool IsWindowsInstallerPath(string path) =>
        string.Equals(path, Path.Combine(Environment.SystemDirectory, "msiexec.exe"), StringComparison.OrdinalIgnoreCase)
        || string.Equals(
            path,
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.SystemX86), "msiexec.exe"),
            StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The file that Explorer opened with this process, or null on any doubt. Asks about this one process only,
    /// and does not keep its command line.
    /// </summary>
    internal static string? FindOpenedFile(int processId, DateTimeOffset startedAt) =>
        IsStartedFromExplorer(processId, startedAt) ? ParsePlainOpen(GetCommandLine(processId)) : null;

    /// <summary>
    /// The form in which Explorer opens an MSI: install, one file, nothing else. Explorer also
    /// starts programs at logon, and those usually add options such as /qn.
    /// </summary>
    internal static string? ParsePlainOpen(string? commandLine) =>
        commandLine is not null && PlainOpen().Match(commandLine) is { Success: true } match
            ? match.Groups[1].Value : null;

    [GeneratedRegex(@"^\s*""[^""]+""\s+/i\s+""([^""]+\.msi)""\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PlainOpen();

    internal static unsafe string? GetCommandLine(int processId)
    {
        using var handle = OpenProcess(QueryLimitedInformation, false, processId);

        // UNICODE_STRING followed by its text. It contains its own address, so it must not move.
        var buffer = GC.AllocateArray<nint>(8192 + 2, pinned: true);
        if (handle.IsInvalid
            || NtQueryInformationProcess(handle, 60, buffer, buffer.Length * nint.Size, out _) != 0)
        {
            return null;
        }

        fixed (nint* start = buffer)
        {
            // Length in bytes, then the address of the text.
            var length = *(ushort*)start;
            var text = (byte*)buffer[1];
            return text >= (byte*)start && text + length <= (byte*)(start + buffer.Length)
                ? new((char*)text, 0, length / sizeof(char)) : null;
        }
    }

    /// <summary>
    /// True if Explorer started the process. Any doubt gives false.
    /// </summary>
    internal static bool IsStartedFromExplorer(int processId, DateTimeOffset startedAt)
    {
        try
        {
            if (GetParentId(processId) is not { } parentId)
            {
                return false;
            }

            // A parent that started later only reuses the number of the real one.
            using var parent = Process.GetProcessById(parentId);
            return new DateTimeOffset(parent.StartTime) <= startedAt
                && string.Equals(
                    GetImagePath(parentId),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
                    StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception)
        {
            return false;
        }
    }

    internal static int? GetParentId(int processId)
    {
        using var handle = OpenProcess(QueryLimitedInformation, false, processId);
        var information = new nint[6]; // PROCESS_BASIC_INFORMATION; the last field is the parent
        return !handle.IsInvalid
            && NtQueryInformationProcess(handle, 0, information, information.Length * nint.Size, out _) == 0
            ? (int)information[5] : null;
    }

    private static bool IsWindowsInstaller(int processId) =>
        GetImagePath(processId) is { } path && IsWindowsInstallerPath(path);

    private static string? GetImagePath(int processId)
    {
        using var handle = OpenProcess(QueryLimitedInformation, false, processId);
        var buffer = new char[32768];
        var length = (uint)buffer.Length;
        return !handle.IsInvalid && QueryFullProcessImageNameW(handle, 0, buffer, ref length)
            ? new(buffer, 0, (int)length) : null;
    }

    [DllImport("ntdll.dll", ExactSpelling = true)]
    private static extern int NtQueryInformationProcess(
        SafeProcessHandle process, int kind, [Out] nint[] information, int size, out int returned);

    [DllImport("msi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int MsiQueryProductStateW(string product);

    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    private static extern SafeProcessHandle OpenProcess(
        uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int processId);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageNameW(
        SafeProcessHandle process, uint flags, [Out] char[] name, ref uint length);
}

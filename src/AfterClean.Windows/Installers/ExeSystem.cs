using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;
using AfterClean.Core.Installers;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace AfterClean.Windows.Installers;

/// <summary>Read-only. Asks for processes of the current session only, and never for command lines.</summary>
public sealed class ExeSystem : IExeSystem
{
    private const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
    private const uint QueryLimitedInformation = 0x1000;
    private const int LengthMismatch = unchecked((int)0xC0000004);
    private const int StillActive = 259;

    private readonly Lock _gate = new();
    private readonly int _session = GetOwnSession();
    private byte[] _buffer = GC.AllocateUninitializedArray<byte>(1024 * 1024);

    /// <summary>One call that opens no process.</summary>
    public IReadOnlyList<ProcessEntry> GetProcesses()
    {
        lock (_gate)
        {
            return ReadProcesses();
        }
    }

    private List<ProcessEntry> ReadProcesses()
    {
        int status;
        while ((status = NtQuerySystemInformation(5 /* processes */, _buffer, _buffer.Length, out var needed)) == LengthMismatch)
        {
            _buffer = GC.AllocateUninitializedArray<byte>(needed + (256 * 1024));
        }

        if (status != 0)
        {
            throw new InvalidOperationException($"Processes could not be listed: 0x{status:X8}");
        }

        // SYSTEM_PROCESS_INFORMATION (x64): next entry 0, create time 32, ID 80, parent 88, session 100.
        var processes = new List<ProcessEntry>();
        for (var at = 0; ;)
        {
            var entry = _buffer.AsSpan(at);
            var id = (int)BinaryPrimitives.ReadInt64LittleEndian(entry[80..]);
            if (id != 0 && BinaryPrimitives.ReadInt32LittleEndian(entry[100..]) == _session)
            {
                processes.Add(new(
                    new(id, ToTime(BinaryPrimitives.ReadInt64LittleEndian(entry[32..]))),
                    (int)BinaryPrimitives.ReadInt64LittleEndian(entry[88..])));
            }

            var next = BinaryPrimitives.ReadInt32LittleEndian(entry);
            if (next == 0)
            {
                return processes;
            }

            at += next;
        }
    }

    public IExeProcess? TryOpen(ProcessKey process)
    {
        var handle = OpenProcess(QueryLimitedInformation, false, process.Id);
        var buffer = new char[32768];
        var length = (uint)buffer.Length;
        if (!handle.IsInvalid
            && GetProcessTimes(handle, out var created, out _, out _, out _)
            && ToTime(created) == process.StartedAt // The number was not reused.
            && QueryFullProcessImageNameW(handle, 0, buffer, ref length))
        {
            return new OpenedProcess(handle, new(buffer, 0, (int)length));
        }

        handle.Dispose();
        return null;
    }

    public ExeInfo? TryReadInfo(string path)
    {
        try
        {
            var info = FileVersionInfo.GetVersionInfo(path);
            return new(info.ProductName, info.FileDescription, info.CompanyName);
        }
        catch (Exception)
        {
            return null;
        }
    }

    public IReadOnlyList<InstalledApp>? GetInstalledApps()
    {
        try
        {
            var apps = new List<InstalledApp>();
            AddApps(apps, RegistryHive.LocalMachine, RegistryView.Registry64);
            AddApps(apps, RegistryHive.LocalMachine, RegistryView.Registry32);
            AddApps(apps, RegistryHive.CurrentUser, RegistryView.Registry64);
            return apps;
        }
        catch (Exception)
        {
            return null;
        }
    }

    public IReadOnlySet<string>? GetPendingReplacements()
    {
        try
        {
            using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var key = root.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager");
            return key is null ? null : ParsePendingRenames(key.GetValue("PendingFileRenameOperations") as string[] ?? []);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Pairs of source and target. Without a target the source is only deleted, usually a
    /// temporary file, and the installation does not depend on it.
    /// </summary>
    internal static IReadOnlySet<string> ParsePendingRenames(IReadOnlyList<string> values) =>
        values.Chunk(2).Where(p => p.Length == 2 && p[1].Length > 0).Select(p => $"{p[0]}|{p[1]}")
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Below Program Files or the user's local application data, but not in a folder that
    /// installers unpack to.
    /// </summary>
    internal static bool IsInstalledProgramPath(string path)
    {
        Environment.SpecialFolder[] folders =
        [
            Environment.SpecialFolder.ProgramFiles,
            Environment.SpecialFolder.ProgramFilesX86,
            Environment.SpecialFolder.LocalApplicationData,
        ];
        string[] unpacked = ["Temp", "SquirrelTemp", "Package Cache"];
        return folders.Select(Environment.GetFolderPath)
            .Any(f => f.Length > 0 && path.StartsWith(f + '\\', StringComparison.OrdinalIgnoreCase)
                && !path[(f.Length + 1)..].Split('\\').SkipLast(1).Any(
                    p => unpacked.Contains(p, StringComparer.OrdinalIgnoreCase)
                        || p.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)));
    }

    internal static bool IsInstallerName(string path)
    {
        string[] words = ["setup", "install", "update", "bootstrap", "clicktorun"];
        return words.Any(w => Path.GetFileName(path).Contains(w, StringComparison.OrdinalIgnoreCase));
    }

    private static void AddApps(List<InstalledApp> apps, RegistryHive hive, RegistryView view)
    {
        using var root = RegistryKey.OpenBaseKey(hive, view);
        using var list = root.OpenSubKey(UninstallKey);
        foreach (var name in list?.GetSubKeyNames() ?? [])
        {
            apps.Add(ReadApp(list!, name, $"{hive}|{view}|{name}"));
        }
    }

    /// <summary>
    /// A hidden or unreadable entry stays in the list without a name. It can then never fit, and
    /// does not look new if it becomes readable later.
    /// </summary>
    private static InstalledApp ReadApp(RegistryKey list, string name, string id)
    {
        try
        {
            using var key = list.OpenSubKey(name);
            return key is null || key.GetValue("SystemComponent") is 1 || key.GetValue("ParentKeyName") is not null
                ? new(id, "", null, null, null, ReadOtherFolders())
                : new(id, Read("DisplayName") ?? "", Read("DisplayVersion"), Read("Publisher"), ReadFolder(), ReadOtherFolders());

            string? Read(string value) => key!.GetValue(value) as string;

            IReadOnlyList<string> ReadOtherFolders() => key is null ? [] :
                [.. new[] { Read("DisplayIcon"), Read("UninstallString") }.Select(GetProgramFolder).OfType<string>()];

            string? ReadFolder() =>
                Read("InstallLocation")?.Trim().Trim('"') is { Length: > 3 } folder && Path.IsPathFullyQualified(folder)
                    ? Path.TrimEndingDirectorySeparator(folder) : null;
        }
        catch (Exception)
        {
            return new(id, "", null, null, null);
        }
    }

    /// <summary>Folder of the program in values such as "C:\a\b.exe" /x or C:\a\b.ico,0.</summary>
    internal static string? GetProgramFolder(string? command)
    {
        command = command?.Trim() ?? "";
        var end = command.StartsWith('"') ? command.IndexOf('"', 1)
            : command.IndexOf(".exe", StringComparison.OrdinalIgnoreCase) is >= 0 and var exe ? exe + 4
            : command.LastIndexOf(',') is > 0 and var comma ? comma : command.Length;
        var path = end < 0 ? "" : command[..end].TrimStart('"');
        return Path.IsPathFullyQualified(path) ? Path.GetDirectoryName(path) : null;
    }

    private static DateTimeOffset ToTime(long fileTime) => DateTimeOffset.FromFileTime(fileTime).ToUniversalTime();

    private static int GetOwnSession()
    {
        using var self = Process.GetCurrentProcess();
        return self.SessionId;
    }

    private sealed class OpenedProcess(SafeProcessHandle handle, string path) : IExeProcess
    {
        public string Path { get; } = path;

        public bool IsInstalledProgram { get; } = IsInstalledProgramPath(path);

        public bool IsNamedInstaller { get; } = IsInstallerName(path);

        public int? ExitCode => GetExitCodeProcess(handle, out var code) && code != StillActive ? code : null;

        public void Dispose() => handle.Dispose();
    }

    [DllImport("ntdll.dll", ExactSpelling = true)]
    private static extern int NtQuerySystemInformation(int kind, [Out] byte[] information, int size, out int needed);

    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    private static extern SafeProcessHandle OpenProcess(
        uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int processId);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageNameW(
        SafeProcessHandle process, uint flags, [Out] char[] name, ref uint length);

    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessTimes(
        SafeProcessHandle process, out long created, out long exited, out long kernel, out long user);

    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetExitCodeProcess(SafeProcessHandle process, out int code);
}

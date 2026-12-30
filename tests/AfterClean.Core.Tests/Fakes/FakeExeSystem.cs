using AfterClean.Core.Installers;

namespace AfterClean.Core.Tests.Fakes;

/// <summary>Processes and installed apps that exist only in the test.</summary>
internal sealed class FakeExeSystem : IExeSystem
{
    private readonly Lock _gate = new();
    private readonly Dictionary<int, FakeProcess> _running = [];
    private readonly Dictionary<ProcessKey, FakeProcess> _all = [];

    public List<InstalledApp> Apps { get; set; } = [new("old", "Other", "1.0", "Other Maker", null)];
    public Dictionary<string, ExeInfo> Info { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string>? Pending { get; set; } = [];
    public bool AppsReadable { get; set; } = true;
    public int Open => _all.Values.Sum(p => p.Handles);

    public void Start(
        string? path, int id, int parent = 1, bool isProgram = false, DateTimeOffset? startedAt = null)
    {
        lock (_gate)
        {
            var process = new FakeProcess(path ?? "", new(id, startedAt ?? DateTimeOffset.UnixEpoch.AddDays(30000)), parent, isProgram, path is not null);
            _running[id] = process;
            _all[process.Key] = process;
        }
    }

    public void Exit(int id, int? code = 0)
    {
        lock (_gate)
        {
            _running[id].ExitCode = code;
            _running.Remove(id);
        }
    }

    public void Install(string name, string? version = "2.0", string? publisher = "Tool Maker", string? folder = null) =>
        Apps = [.. Apps.Where(a => a.Id != name), new(name, name, version, publisher, folder)];

    public IReadOnlyList<ProcessEntry> GetProcesses()
    {
        lock (_gate)
        {
            return [.. _running.Values.Select(p => new ProcessEntry(p.Key, p.Parent))];
        }
    }

    public IExeProcess? TryOpen(ProcessKey process)
    {
        lock (_gate)
        {
            if (!_all.TryGetValue(process, out var found) || !found.CanOpen)
            {
                return null;
            }

            found.Handles++;
            return found;
        }
    }

    public ExeInfo? TryReadInfo(string path) =>
        Info.TryGetValue(path, out var info) ? info : new("Tool", "Tool Setup", "Tool Maker Inc.");

    public IReadOnlyList<InstalledApp>? GetInstalledApps() => AppsReadable ? Apps : null;

    public IReadOnlySet<string>? GetPendingReplacements() => Pending;

    private sealed class FakeProcess(string path, ProcessKey key, int parent, bool isProgram, bool canOpen) : IExeProcess
    {
        public ProcessKey Key { get; } = key;
        public int Parent { get; } = parent;
        public bool CanOpen { get; } = canOpen;
        public int Handles { get; set; }
        public string Path { get; } = path;
        public bool IsInstalledProgram { get; } = isProgram;
        public bool IsNamedInstaller { get; } = path.EndsWith(@"\setup.exe", StringComparison.OrdinalIgnoreCase);
        public int? ExitCode { get; set; }

        public void Dispose() => Handles--;
    }
}

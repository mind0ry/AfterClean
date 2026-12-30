using System.Runtime.CompilerServices;
using AfterClean.App;
using AfterClean.Core.Approval;
using AfterClean.Core.Archives;
using AfterClean.Core.Candidates;
using AfterClean.Core.Evidence;
using AfterClean.Core.Files;
using AfterClean.Core.Installers;
using AfterClean.Core.Monitoring;
using AfterClean.Core.Observation;
using AfterClean.Core.Storage;
using AfterClean.Core.Tests.Fakes;
using AfterClean.Core.Tests.Windows;
using AfterClean.Windows.Archives;
using AfterClean.Windows.Files;
using AfterClean.Windows.Recycling;

namespace AfterClean.Core.Tests.Integration;

/// <summary>
/// The real loops, watcher, archive reader, identity checks and approval over temporary files.
/// Only Windows Installer and the shell are fake. The tests are spread over several classes so
/// that they run at the same time.
/// </summary>
public abstract class IntegrationFixture : IAsyncLifetime
{
    private protected static readonly Guid Product = Guid.NewGuid();

    private protected readonly TempDownloads _temp = new();
    private protected readonly OffsetClock _clock = new();
    private readonly ObservationEpoch _epoch = new();
    private protected readonly ObservationQueue<MsiEvent> _msiEvents;
    private readonly FakeMsi _msi;
    private protected readonly FakeShell _shell;
    private readonly DownloadWatcher _watcher;
    private protected readonly SuggestionCoordinator _coordinator;
    private protected readonly DownloadMonitor _monitor;
    private readonly List<Candidate> _ended = [];
    private readonly List<Exception> _errors = [];
    private long _record;

    protected IntegrationFixture()
    {
        _msiEvents = new(_epoch);
        _msi = new(_temp.Root);
        _shell = new(_temp.Outside);
        var downloadEvents = new ObservationQueue<DownloadEvent>(_epoch);
        _watcher = new(_temp.Root, _epoch, downloadEvents);
        var inspector = new WindowsFileInspector(_temp.Root);
        var downloads = new DownloadTracker(_clock, inspector, inspector);
        var installs = new MsiInstallDetector(_clock, downloads, _msi, _msi, c => _coordinator!.Offer(c));
        var extractions = new ArchiveExtractionDetector(
            _clock,
            downloads,
            inspector,
            new ArchiveReader(_temp.Root),
            new ExtractionOutputReader(_temp.Root, _clock),
            c => _coordinator!.Offer(c));
        _coordinator = new(
            _clock,
            inspector,
            new Dictionary<CandidateKind, ICompletionProbe>
            {
                [CandidateKind.Installer] = installs,
                [CandidateKind.Archive] = extractions,
            },
            new RecycleGateway(
                _temp.Root, _shell, _shell, p => p.StartsWith(_temp.Outside, StringComparison.OrdinalIgnoreCase)));
        _monitor = new(
            _epoch,
            _watcher,
            downloadEvents,
            _msi,
            _msiEvents,
            downloads,
            installs,
            extractions,
            c => { lock (_ended) { _ended.Add(c); } },
            e => { lock (_errors) { _errors.Add(e); } });
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        _watcher.Dispose();
        await _monitor.DisposeAsync();
        _temp.Dispose();
        Assert.Empty(_errors);
    }

    /// <summary>A file that was there before the app started.</summary>
    private protected string Download(string name, Action<string> create)
    {
        var path = _temp.PathOf(name);
        create(path);
        TempDownloads.SetChangeTime(path, DateTimeOffset.UtcNow.AddHours(-1));
        return path;
    }

    private protected string DownloadMsi() => Download("app.msi", p => File.WriteAllText(p, "msi"));

    private protected MsiEvent Event(int id) => new(id, ++_record, _clock.GetUtcNow(), true, _epoch.Stamp());

    private protected void Install(string path, int status = 0)
    {
        _msi.StartedAt = _clock.GetUtcNow();
        _msiEvents.TryPublish(Event(1040) with { PackagePath = path, ClientProcessId = 1 });
        if (status == 0)
        {
            _msiEvents.TryPublish(Event(11707) with { ProductCode = Product });
        }

        _msiEvents.TryPublish(Event(1033) with { ProductCode = Product, Status = status });
        _msiEvents.TryPublish(Event(1042) with { PackagePath = path, ClientProcessId = 1 });
    }

    private protected void Extract(string folder, string? skip = null)
    {
        foreach (var (name, content) in ArchiveFixtures.Files.Where(f => f.Name != skip))
        {
            _temp.Write($"{folder}/{name}", content);
        }
    }

    /// <summary>Lets the loops run while the clock goes about ten times faster.</summary>
    private protected async Task<Suggestion?> WaitForCard(int seconds = 8)
    {
        for (var i = 0; i < seconds * 10; i++)
        {
            if (_coordinator.ShowNext() is { } suggestion)
            {
                return suggestion;
            }

            await Task.Delay(100);
            _clock.Offset += TimeSpan.FromSeconds(1);
        }

        return null;
    }

    /// <summary>The one result recorded for the file; waits for the loop that reports it.</summary>
    private protected async Task<Candidate> Ended(string path)
    {
        for (var i = 0; i < 100; i++)
        {
            lock (_ended)
            {
                if (_ended.SingleOrDefault(c => c.Path == path) is { } candidate)
                {
                    return candidate;
                }
            }

            await Task.Delay(100);
        }

        throw new TimeoutException();
    }

    private sealed class FakeMsi(WatchedFolder root) : IMsiEventSource, IMsiPackageReader, IMsiSystem
    {
        public DateTimeOffset StartedAt { get; set; }

        public bool IsDown => false;

        public bool TryStart() => true;

        public Task<MsiPackage?> TryReadAsync(string path, CancellationToken cancellationToken) =>
            Task.FromResult(new WindowsFileInspector(root).TryRead(path) is { } file
                ? new MsiPackage(file, Product, "제품") : null);

        public MsiClient? FindClient(int processId, DateTimeOffset runningAt) => new(processId, StartedAt);

        public bool IsRunning(MsiClient client) => false;

        public bool IsInstalled(Guid productCode) => productCode == Product;
    }

    /// <summary>Moves the file to a temporary folder that stands in for the bin.</summary>
    private protected sealed class FakeShell(string bin) : IShellRecycler, IRecycleBinSettings
    {
        public int Calls { get; private set; }

        public bool CanHold(string path, long size) => true;

        public ShellOutcome Recycle(string path, Func<bool> mayDelete)
        {
            Calls++;
            if (!mayDelete())
            {
                return ShellOutcome.Refused;
            }

            File.Move(path, Path.Combine(bin, "$R1"));
            return ShellOutcome.Recycled;
        }
    }
}

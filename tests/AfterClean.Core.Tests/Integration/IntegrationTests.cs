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

public sealed class InstallerFlowTests : IntegrationFixture
{
    [Fact]
    public async Task A02_A09_installer_goes_from_download_to_the_bin_after_one_click()
    {
        var path = DownloadMsi();
        _monitor.Start();
        _clock.Offset += TimeSpan.FromSeconds(3);
        Install(path);

        var card = await WaitForCard();

        Assert.Equal((CandidateKind.Installer, path, "제품"), (card!.Kind, card.Path, card.ProductName));
        Assert.Equal(0, _shell.Calls);
        Assert.True(File.Exists(path));

        var result = await _coordinator.ApproveAsync(card.Token, default);
        Assert.Equal(CandidateState.Recycled, result.State);
        Assert.False((await _coordinator.ApproveAsync(card.Token, default)).Accepted);
        Assert.Equal(1, _shell.Calls);
        Assert.False(File.Exists(path));
        Assert.Equal(CandidateState.Recycled, (await Ended(path)).State);
    }

    [Fact]
    public async Task A10_file_replaced_while_the_card_is_open_is_kept()
    {
        var path = DownloadMsi();
        _monitor.Start();
        _clock.Offset += TimeSpan.FromSeconds(3);
        Install(path);
        var card = await WaitForCard();

        File.Delete(path);
        File.WriteAllText(path, "msi");
        var result = await _coordinator.ApproveAsync(card!.Token, default);

        Assert.NotEqual(CandidateState.Recycled, result.State);
        Assert.Equal(0, _shell.Calls);
        Assert.True(File.Exists(path));
    }
}

public sealed class ArchiveFlowTests : IntegrationFixture
{
    [Theory]
    [InlineData("zip")]
    [InlineData("7z")]
    public async Task Z01_Z06_archive_is_offered_once_and_rechecked_after_the_click(string type)
    {
        var path = Download("sample." + type, p =>
        {
            if (type == "zip")
            {
                ArchiveFixtures.CreateZip(p);
            }
            else
            {
                ArchiveFixtures.CreateSevenZip(p, Directory.CreateDirectory(Path.Combine(_temp.Outside, "w")).FullName);
            }
        });
        _monitor.Start();
        Extract("sample");

        var card = await WaitForCard();
        Assert.Equal((path, _temp.PathOf("sample")), (card!.Path, card.Destination));

        File.AppendAllText(_temp.PathOf("sample/b.txt"), "edited");
        var result = await _coordinator.ApproveAsync(card.Token, default);

        Assert.Equal((CandidateState.RetainedError, ReasonCode.ResultMissing), (result.State, result.Reason));
        Assert.Equal(0, _shell.Calls);
        Assert.True(File.Exists(path));
    }
}

public sealed class SwitchFlowTests : IntegrationFixture
{
    [Fact]
    public async Task Z07_Z08_archive_switch_does_not_affect_installers()
    {
        var zip = Download("sample.zip", ArchiveFixtures.CreateZip);
        var msi = DownloadMsi();
        _coordinator.SetEnabled(CandidateKind.Archive, false);
        _monitor.Start();
        Extract("sample");
        _clock.Offset += TimeSpan.FromSeconds(3);
        Install(msi);

        var card = await WaitForCard();
        Assert.Equal(msi, card!.Path);
        _coordinator.Keep(card.Token);
        Assert.Null(await WaitForCard(3));

        Assert.Equal(ReasonCode.NotificationsDisabled, (await Ended(zip)).Reason);
        Assert.True(File.Exists(zip) && File.Exists(msi));
    }

    [Fact]
    public void Z08_detection_modules_do_not_know_each_other()
    {
        var core = Path.Combine(FindSource(), "AfterClean.Core");
        var windows = Path.Combine(FindSource(), "AfterClean.Windows");
        foreach (var (folder, other) in new[] { ("Installers", "Archives"), ("Archives", "Installers") })
        {
            var files = new[] { core, windows }.SelectMany(p => Directory.GetFiles(Path.Combine(p, folder), "*.cs")).ToList();
            Assert.NotEmpty(files);
            Assert.All(files, f => Assert.DoesNotContain("." + other, File.ReadAllText(f)));
        }
    }

    private static string FindSource([CallerFilePath] string file = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, "..", "..", "..", "src"));
}

public sealed class SilentFlowTests : IntegrationFixture
{
    [Fact]
    public async Task A03_Z02_cancelled_install_and_partial_extraction_stay_silent()
    {
        var zip = Download("sample.zip", ArchiveFixtures.CreateZip);
        var msi = DownloadMsi();
        _monitor.Start();
        Extract("sample", skip: "empty.txt");
        _clock.Offset += TimeSpan.FromSeconds(3);
        Install(msi, status: 1602);

        Assert.Null(await WaitForCard(4));

        Assert.Equal(ReasonCode.InstallCancelled, (await Ended(msi)).Reason);
        Assert.True(File.Exists(zip) && File.Exists(msi));
        Assert.Equal(0, _shell.Calls);

        // Shows that the silence above was a decision and not a stalled loop.
        _temp.Write("sample/empty.txt", "");
        Assert.Equal(zip, (await WaitForCard(15))!.Path);
    }
}

public sealed class PauseFlowTests : IntegrationFixture
{
    [Fact]
    public async Task A12_installs_during_a_pause_or_a_loss_are_never_suggested()
    {
        var path = DownloadMsi();
        _monitor.Start();
        _clock.Offset += TimeSpan.FromSeconds(3);

        _monitor.Pause();
        Install(path);
        Assert.Null(await WaitForCard(2));
        _monitor.Resume();
        Assert.Null(await WaitForCard(2));

        Install(path);
        _msiEvents.ReportLoss();
        Assert.Null(await WaitForCard(2));

        // Both are over, so a new install is noticed again.
        Install(path);
        Assert.Equal(path, (await WaitForCard())!.Path);

        Assert.True(File.Exists(path));
    }
}

public sealed class LateEventFlowTests : IntegrationFixture
{
    [Fact]
    public async Task A04_contradiction_that_arrives_during_the_grace_period_retains()
    {
        var path = DownloadMsi();
        _monitor.Start();
        _clock.Offset += TimeSpan.FromSeconds(3);
        Install(path);
        await Task.Delay(500);
        _msiEvents.TryPublish(Event(1038) with { ProductCode = Product });

        Assert.Null(await WaitForCard(2));

        Assert.Equal(ReasonCode.ConflictingEvidence, (await Ended(path)).Reason);
    }

    [Fact]
    public async Task Result_right_before_the_exit_is_still_recorded_once()
    {
        var path = DownloadMsi();
        _monitor.Start();
        _clock.Offset += TimeSpan.FromSeconds(3);
        Install(path);
        var card = await WaitForCard();

        await _coordinator.ApproveAsync(card!.Token, default);
        await _monitor.DisposeAsync();

        Assert.Equal(CandidateState.Recycled, (await Ended(path)).State);
    }
}

/// <summary>The app's own wiring. Installer events come from the real log, but nothing is installed.</summary>
public sealed class AppHostTests : IAsyncLifetime
{
    private readonly TempDownloads _temp = new();
    private readonly OffsetClock _clock = new();
    private readonly FakeRecycler _recycler = new();
    private readonly FakeExeSystem _exe = new();
    private readonly string _zip;
    private AppHost? _host;

    public AppHostTests()
    {
        _zip = _temp.PathOf("sample.zip");
        ArchiveFixtures.CreateZip(_zip);
        TempDownloads.SetChangeTime(_zip, DateTimeOffset.UtcNow.AddHours(-1));
    }

    private string StatePath => Path.Combine(_temp.Outside, "state.json");

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await _host!.DisposeAsync();
        _temp.Dispose();
    }

    private AppState Saved() => new JsonFile<AppState>(StatePath, AppState.Empty).Load();

    private async Task Start(AppSettings settings)
    {
        if (_host is not null)
        {
            await _host.DisposeAsync();
        }

        _host = new(
            [_temp.Root, _temp.OpenOutside()],
            settings,
            new(new(StatePath, AppState.Empty)),
            new(_temp.Outside, _clock),
            _clock,
            () => { },
            _recycler,
            _exe);
        _host.Monitor.Start();
    }

    private async Task<bool> ExtractAndWait(string folder, Func<bool> condition)
    {
        foreach (var (name, content) in ArchiveFixtures.Files)
        {
            _temp.Write($"{folder}/{name}", content);
        }

        for (var i = 0; i < 100; i++)
        {
            if (condition())
            {
                return true;
            }

            await Task.Delay(100);
            _clock.Offset += TimeSpan.FromSeconds(1);
        }

        return false;
    }

    [Fact]
    public async Task A12_card_is_not_repeated_after_a_restart_but_a_new_extraction_asks_again()
    {
        await Start(new());
        Suggestion? card = null;
        Assert.True(await ExtractAndWait("one", () => (card ??= _host!.ShowNext()) is not null));
        Assert.Equal(_zip, card!.Path);
        Assert.Single(Saved().Suggested);

        Assert.True(_host!.Coordinator.Keep(card.Token));
        await _host.DisposeAsync();

        // The retention time passes. Later the clock has to agree with the real file times again.
        _clock.Offset = -SuggestionCoordinator.RememberFor;
        await Start(new());
        _clock.Offset = TimeSpan.Zero;
        await Task.Delay(2500);
        Assert.Null(_host!.ShowNext()); // The restart alone asks nothing.

        // Over the same files. Like Explorer, this replaces them instead of writing into them.
        foreach (var name in ArchiveFixtures.Files.Select(f => f.Item1))
        {
            File.Delete(Path.Combine(_temp.Root.Path, "one", name.Replace('/', '\\')));
        }

        card = null;
        Assert.True(await ExtractAndWait("one", () => (card ??= _host!.ShowNext()) is not null));
        Assert.Equal(_zip, card!.Path);
        Assert.Equal("sample.zip", Saved().History[0].FileName);
        var log = File.ReadAllText(Path.Combine(_temp.Outside, "log.txt"));
        Assert.Contains("sample.zip", log);
        Assert.DoesNotContain(_temp.Root.Path, log + File.ReadAllText(StatePath));
        Assert.Equal(0, _recycler.Calls);
    }

    [Fact]
    public async Task Z01_archive_extracted_to_another_watched_folder_is_offered()
    {
        await Start(new());

        Suggestion? card = null;
        Assert.True(await ExtractAndWait(@"../Outside/data", () => (card ??= _host!.ShowNext()) is not null));

        Assert.Equal((_zip, Path.Combine(_temp.Outside, "data")), (card!.Path, card.Destination));
    }

    [Fact]
    public async Task A02_exe_that_installed_a_new_app_is_offered_as_probable()
    {
        var path = _temp.Write("tool-setup.exe");
        TempDownloads.SetChangeTime(path, DateTimeOffset.UtcNow.AddHours(-1));
        await Start(new());
        await Task.Delay(2500); // the first look only learns what is already running
        _exe.Start(path, 10, startedAt: DateTimeOffset.UtcNow);
        await Task.Delay(1500);
        _exe.Install("Tool");
        _exe.Exit(10);

        Suggestion? card = null;
        for (var i = 0; i < 100 && (card = _host!.ShowNext()) is null; i++)
        {
            await Task.Delay(100);
            _clock.Offset += TimeSpan.FromSeconds(1);
        }

        Assert.Equal((path, "Tool", true), (card!.Path, card.ProductName, card.IsProbable));
        var result = await _host!.Coordinator.ApproveAsync(card.Token, default);
        Assert.Equal((CandidateState.Recycled, ReasonCode.RecycleSucceeded), (result.State, result.Reason));
        Assert.Equal(1, _recycler.Calls);
    }

    [Fact]
    public async Task Z07_archive_setting_reaches_the_archives()
    {
        await Start(new(NotifyArchives: false));

        Assert.True(await ExtractAndWait(
            "one", () => Saved().History.Any(h => h.Reason == ReasonCode.NotificationsDisabled)));

        Assert.Null(_host!.ShowNext());
    }

    [Fact]
    public async Task Z07_installer_setting_does_not_reach_the_archives()
    {
        await Start(new(NotifyInstallers: false));

        Assert.True(await ExtractAndWait("one", () => _host!.ShowNext() is not null));
    }
}

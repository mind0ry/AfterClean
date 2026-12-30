using AfterClean.Core.Approval;
using AfterClean.Core.Candidates;
using AfterClean.Core.Evidence;
using AfterClean.Core.Files;
using AfterClean.Core.Installers;
using AfterClean.Core.Observation;
using AfterClean.Core.Tests.Fakes;

namespace AfterClean.Core.Tests.Installers;

public sealed class ExeInstallDetectorTests : IAsyncLifetime
{
    private const string Folder = @"C:\fake\Downloads\";
    private const string Exe = Folder + "tool-setup.exe";

    private readonly FakeClock _clock = new();
    private readonly ObservationEpoch _epoch = new();
    private readonly FakeInspector _inspector = new();
    private readonly FakeExeSystem _system = new();
    private readonly DownloadTracker _downloads;
    private readonly ExeInstallDetector _sut;
    private readonly List<Candidate> _eligible = [];
    private readonly List<(string, ReasonCode)> _undecided = [];
    private DateTimeOffset _changedAt = new(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public ExeInstallDetectorTests()
    {
        _inspector.Result = _ => Task.FromResult(FileInspection.Verified(Make.Identity(), _changedAt));
        _downloads = new(
            _clock,
            _inspector,
            new NoSnapshots());
        _sut = new(
            _clock, _downloads, _system, _epoch, p => p.StartsWith(Folder, StringComparison.OrdinalIgnoreCase),
            _eligible.Add, (p, r) => _undecided.Add((p, r)));
        _sut.RunDueAsync(default).GetAwaiter().GetResult();
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await _sut.DisposeAsync();
        Assert.Equal(0, _system.Open);
    }

    private void Start(string? path, int id, int parent = 1, bool isProgram = false) =>
        _system.Start(path, id, parent, isProgram, _clock.Now);

    private async Task Tick(int seconds = 1)
    {
        for (var i = 0; i < seconds; i++)
        {
            _clock.Advance(TimeSpan.FromSeconds(1));
            await _sut.RunDueAsync(default);
        }
    }

    private async Task RunInstaller(int? exitCode = 0, Action? during = null)
    {
        Start(Exe, 10);
        await Tick(2);
        (during ?? (() => _system.Install("Tool 2.0")))();
        _system.Exit(10, exitCode);
        await Tick(15);
    }

    [Fact]
    public async Task A02_new_fitting_app_makes_the_exe_a_probable_install_once()
    {
        await RunInstaller();

        var candidate = Assert.Single(_eligible);
        Assert.Equal((Exe, "Tool 2.0", ReasonCode.ProbableInstall), (candidate.Path, candidate.ProductName, candidate.Reason));
        Assert.Equal(CompletionStatus.Finished, await _sut.GetStatusAsync(candidate, default));
        Assert.Empty(_undecided);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // the entry appears after the setup has ended
    public async Task A02_card_comes_soon_after_the_setup_has_ended(bool isLate)
    {
        Start(Exe, 10);
        await Tick(2);
        if (!isLate)
        {
            _system.Install("Tool 2.0");
        }

        _system.Exit(10);
        await Tick(5);
        Assert.Equal(isLate ? 0 : 1, _eligible.Count);
        if (isLate)
        {
            _system.Install("Tool 2.0");
            await Tick(2);
        }

        Assert.Single(_eligible);
    }

    [Fact]
    public async Task A03_restart_requested_after_the_card_blocks_the_approval()
    {
        await RunInstaller();
        var candidate = Assert.Single(_eligible);
        _system.Pending = ["late"];

        Assert.Equal(CompletionStatus.Unknown, await _sut.GetStatusAsync(candidate, default));
    }

    [Fact]
    public async Task A02_changed_version_of_the_same_app_counts_as_an_update()
    {
        _system.Install("Tool", "1.0");
        await RunInstaller(during: () => _system.Install("Tool", "1.1"));

        Assert.Single(_eligible);
    }

    [Fact]
    public async Task A05_portable_app_reinstall_or_foreign_app_is_not_suggested()
    {
        _system.Install("Tool", "1.0");
        await RunInstaller(during: () => { }); // portable
        await RunInstaller(during: () => _system.Install("Tool", "1.0")); // same version again
        await RunInstaller(during: () => _system.Install("Something", "1.0", "Someone"));
        await RunInstaller(during: () => _system.Apps = [.. _system.Apps.Where(a => a.Name != "Tool")]); // removed

        Assert.Empty(_eligible);
        Assert.Equal([(Exe, ReasonCode.InstalledAppNotFound)], _undecided); // listed once
    }

    [Theory]
    [InlineData(1602, ReasonCode.InstallCancelled)]
    [InlineData(1223, ReasonCode.InstallCancelled)]
    [InlineData(3010, ReasonCode.RebootRequired)]
    [InlineData(1641, ReasonCode.RebootRequired)]
    [InlineData(1, ReasonCode.OutcomeUnknown)]
    [InlineData(null, ReasonCode.OutcomeUnknown)]
    public async Task A03_exit_code_that_contradicts_success_retains(int? exitCode, ReasonCode reason)
    {
        await RunInstaller(exitCode);

        Assert.Empty(_eligible);
        Assert.Equal(reason, Assert.Single(_downloads.TakeEnded()).Reason);
    }

    [Theory]
    [InlineData(true, ReasonCode.RebootRequired)]
    [InlineData(false, ReasonCode.OutcomeUnknown)]
    public async Task A03_pending_or_unknown_replacements_retain(bool known, ReasonCode reason)
    {
        await RunInstaller(during: () =>
        {
            _system.Install("Tool 2.0");
            _system.Pending = known ? ["a|b"] : null;
        });

        Assert.Empty(_eligible);
        Assert.Equal(reason, Assert.Single(_downloads.TakeEnded()).Reason);
    }

    [Fact]
    public async Task A03_entry_that_is_rolled_back_is_not_suggested()
    {
        Start(Exe, 10);
        await Tick();
        _system.Install("Tool 2.0");
        await Tick();
        _system.Exit(10);
        await Tick(3);
        _system.Apps = [];
        await Tick(15);

        Assert.Empty(_eligible);
    }

    [Fact]
    public async Task A04_second_installer_at_the_same_time_makes_it_ambiguous()
    {
        const string other = Folder + "other.exe";
        _system.Info[other] = new("Gadget", null, "Gadget Maker");
        Start(Exe, 10);
        Start(other, 20);
        await Tick(2);
        _system.Install("Tool 2.0");
        _system.Install("Gadget", publisher: "Gadget Maker");
        _system.Exit(10);
        _system.Exit(20);
        await Tick(15);

        Assert.Empty(_eligible);
        Assert.All(_downloads.TakeEnded(), c => Assert.Equal(ReasonCode.ConflictingEvidence, c.Reason));
    }

    [Fact]
    public async Task A04_portable_app_that_runs_all_the_time_does_not_matter()
    {
        const string other = Folder + "notes.exe";
        _system.Info[other] = new("Notes", null, "Someone");
        Start(other, 20);
        await Tick(2);
        await RunInstaller();

        Assert.Single(_eligible);
    }

    [Fact]
    public async Task A06_child_processes_of_the_installer_must_end_first()
    {
        Start(Exe, 10);
        await Tick();
        Start(@"C:\Temp\is-1.tmp\setup.tmp", 11, parent: 10);
        await Tick();
        Start(Exe, 12, parent: 11); // starts itself again with more rights
        _system.Exit(10);
        await Tick();
        _system.Exit(11);
        Start(null, 13, parent: 12); // cannot be opened
        await Tick();
        _system.Install("Tool 2.0");
        _system.Exit(12);
        await Tick(30);
        Assert.Empty(_eligible);

        _system.Exit(13);
        await Tick(15);
        Assert.Single(_eligible);
    }

    [Theory]
    [InlineData(@"C:\Program Files\Tool\tool.exe", true)]
    [InlineData(@"D:\my apps\Tool\tool.exe", false)]
    public async Task A06_started_program_does_not_hold_up_the_decision(string program, bool isKnownFolder)
    {
        Start(Exe, 10);
        await Tick(2);
        _system.Install("Tool 2.0", folder: @"D:\my apps\Tool");
        Start(program, 11, parent: 10, isProgram: isKnownFolder);
        _system.Exit(10);
        await Tick(15);

        Assert.Single(_eligible);
    }

    [Fact]
    public async Task A04_watched_exe_started_by_another_one_makes_both_ambiguous()
    {
        const string setup = Folder + "real-setup.exe";
        Start(Exe, 10); // a portable program with a fitting name
        await Tick(2);
        Start(setup, 11, parent: 10);
        await Tick();
        _system.Install("Tool 2.0");
        _system.Exit(11);
        _system.Exit(10);
        await Tick(15);

        Assert.Empty(_eligible);
        Assert.All(_downloads.TakeEnded(), c => Assert.Equal(ReasonCode.ConflictingEvidence, c.Reason));
    }

    [Fact]
    public async Task A04_msi_of_the_same_product_at_the_same_time_makes_it_ambiguous()
    {
        await RunInstaller(during: () =>
        {
            _system.Install("Tool 2.0");
            _sut.NoteOtherInstall("Tool");
        });

        Assert.Empty(_eligible);
    }

    [Theory]
    [InlineData(1603, ReasonCode.OutcomeUnknown)]
    [InlineData(1602, ReasonCode.OutcomeUnknown)]
    [InlineData(3010, ReasonCode.RebootRequired)]
    public async Task A03_failed_part_behind_a_successful_setup_retains(int exitCode, ReasonCode reason)
    {
        await RunInstaller(during: () =>
        {
            Start(@"C:\Windows\System32\msiexec.exe", 11, parent: 10);
            Tick().GetAwaiter().GetResult();
            _system.Install("Tool 2.0");
            _system.Exit(11, exitCode);
        });

        Assert.Empty(_eligible);
        Assert.Equal(reason, Assert.Single(_downloads.TakeEnded()).Reason);
    }

    [Theory]
    [InlineData(Folder + "Tool", false)]
    [InlineData(Folder + @"Tool\bin", false)] // the updater is one folder above
    [InlineData(@"C:\fake\Downloads", true)] // a watched folder itself does not count
    public async Task A07_updater_of_an_installed_program_is_not_suggested(string folder, bool expected)
    {
        const string updater = Folder + @"Tool\updater.exe";
        _system.Apps = [new("Tool", "Tool", "1.0", null, null, [folder])];
        Start(updater, 10);
        await Tick(2);
        _system.Apps = [new("Tool", "Tool", "1.1", null, null, [folder])];
        _system.Exit(10);
        await Tick(15);

        Assert.Equal(expected ? 1 : 0, _eligible.Count);
    }

    [Fact]
    public async Task A02_app_that_fits_by_name_is_preferred()
    {
        _system.Info[Exe] = new("Tool Maker Suite", null, "Tool Maker");
        await RunInstaller(during: () =>
        {
            _system.Install("Runtime");
            _system.Install("Tool Maker Suite");
        });

        Assert.Equal("Tool Maker Suite", Assert.Single(_eligible).ProductName);
    }

    [Fact]
    public async Task A12_slow_reading_does_not_stop_the_loop_and_a_new_run_meanwhile_retains()
    {
        var reading = new TaskCompletionSource<FileInspection>();
        _inspector.Result = _ => reading.Task;
        await RunInstaller();
        await Tick(60);
        Assert.Empty(_eligible);
        Start(Exe, 11);
        await Tick();
        reading.SetResult(FileInspection.Verified(Make.Identity(), _changedAt));
        await Task.Delay(100);
        await Tick();

        Assert.Empty(_eligible);
        Assert.Equal(ReasonCode.ConflictingEvidence, Assert.Single(_downloads.TakeEnded()).Reason);
        _system.Exit(11);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A11_run_that_cannot_be_tracked_still_withdraws(bool gap)
    {
        await RunInstaller();
        var candidate = Assert.Single(_eligible);
        Start(Exe, 11);
        Assert.Equal(CompletionStatus.Active, await _sut.GetStatusAsync(candidate, default)); // before the loop sees it
        _system.AppsReadable = false;
        if (gap)
        {
            _clock.Advance(ExeInstallDetector.MaxGap + TimeSpan.FromSeconds(1));
        }

        await Tick();
        Assert.Equal(CandidateState.Unknown, candidate.State);
    }

    [Theory]
    [InlineData(10)] // started by the EXE
    [InlineData(11)] // started by an installed program
    public async Task A06_installer_that_continues_from_a_program_folder_must_end_first(int parent)
    {
        const string folder = @"C:\Program Files\Vendor\Installer";
        Start(Exe, 10);
        await Tick(2);
        _system.Install("Tool 2.0", folder: folder);
        Start(folder + @"\tool.exe", 11, parent: 10, isProgram: true);
        await Tick();
        Start(folder + @"\setup.exe", 12, parent, isProgram: true);
        await Tick();
        _system.Exit(10);
        await Tick(60);
        Assert.Empty(_eligible);

        _system.Exit(12);
        await Tick(15);
        Assert.Single(_eligible);
    }

    [Fact]
    public async Task A04_msi_that_ends_after_the_exe_was_judged_withdraws_it()
    {
        await RunInstaller();
        _sut.NoteOtherInstall(null);
        _sut.NoteOtherInstall("Something");
        Assert.Equal(CandidateState.Eligible, Assert.Single(_eligible).State);

        _sut.NoteOtherInstall("Tool");
        Assert.Equal(ReasonCode.ConflictingEvidence, _eligible[0].Reason);
    }

    [Fact]
    public async Task A12_gap_while_the_file_is_read_retains()
    {
        var reading = new TaskCompletionSource<FileInspection>();
        _inspector.Result = _ => reading.Task;
        await RunInstaller();
        _clock.Advance(ExeInstallDetector.MaxGap + TimeSpan.FromSeconds(1));
        await Tick();
        reading.SetResult(FileInspection.Verified(Make.Identity(), _changedAt));
        await _sut.DisposeAsync(); // waits for the judgement

        Assert.Empty(_eligible);
        Assert.Equal(ReasonCode.ConflictingEvidence, Assert.Single(_downloads.TakeEnded()).Reason);
    }

    [Fact]
    public async Task A12_disposal_waits_for_a_cancelled_judgement()
    {
        var reading = new TaskCompletionSource<FileInspection>();
        _inspector.Result = _ => reading.Task;
        await RunInstaller();
        var disposal = _sut.DisposeAsync().AsTask();
        Assert.False(disposal.IsCompleted);

        reading.SetCanceled();
        await disposal;
        Assert.Empty(_eligible);
        Assert.Empty(_undecided);
    }

    [Fact]
    public async Task A07_exe_elsewhere_or_running_since_before_is_ignored()
    {
        Start(@"C:\other\tool-setup.exe", 10);
        await Tick();
        _system.Install("Tool 2.0");
        _system.Exit(10);
        await Tick(15);
        Assert.Empty(_eligible);

        Start(Exe, 11);
        _clock.Advance(ExeInstallDetector.MaxGap + TimeSpan.FromSeconds(1)); // as after sleep
        await Tick();
        _system.Install("Tool 3.0");
        _system.Exit(11);
        await Tick(15);
        Assert.Empty(_eligible);
    }

    [Fact]
    public async Task A07_reused_parent_number_does_not_join_the_installer()
    {
        Start(Exe, 10);
        await Tick();
        _system.Exit(10);
        await Tick();
        Start(@"C:\other\shell.exe", 10, parent: 5); // same number, another process
        await Tick();
        Start(@"C:\other\work.exe", 30, parent: 10);
        _system.Install("Tool 2.0");
        await Tick(15);

        Assert.Single(_eligible); // work.exe still runs, but is not part of it
    }

    [Fact]
    public async Task A10_file_changed_after_the_start_is_not_suggested()
    {
        Start(Exe, 10);
        _changedAt = _clock.Now;
        await Tick(2);
        _system.Install("Tool 2.0");
        _system.Exit(10);
        await Tick(15);

        Assert.Empty(_eligible);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A12_loss_or_pause_ends_the_run(bool pause)
    {
        if (pause)
        {
            _epoch.Suspend(this);
        }

        Start(Exe, 10);
        await Tick(2);
        if (pause)
        {
            _epoch.Resume(this);
        }
        else
        {
            _epoch.Invalidate();
        }

        _system.Install("Tool 2.0");
        _system.Exit(10);
        await Tick(15);

        Assert.Empty(_eligible);
    }

    [Fact]
    public async Task A15_unreadable_app_list_gives_nothing()
    {
        _system.AppsReadable = false;
        Start(Exe, 10);
        await Tick(2);
        _system.AppsReadable = true;
        _system.Install("Tool 2.0");
        _system.Exit(10);
        await Tick(15);

        Assert.Empty(_eligible);
    }

    [Fact]
    public async Task A11_removed_app_or_new_run_withdraws_the_suggestion()
    {
        await RunInstaller();
        var candidate = Assert.Single(_eligible);
        var apps = _system.Apps;
        _system.Apps = [];
        Assert.Equal(CompletionStatus.ResultMissing, await _sut.GetStatusAsync(candidate, default));
        _system.AppsReadable = false;
        Assert.Equal(CompletionStatus.Unknown, await _sut.GetStatusAsync(candidate, default));
        (_system.Apps, _system.AppsReadable) = (apps, true);
        Assert.Equal(CompletionStatus.Unknown, await _sut.GetStatusAsync(Make.EligibleCandidate(_clock), default));

        Start(Exe, 11);
        await Tick();
        Assert.Equal(ReasonCode.ConflictingEvidence, candidate.Reason);
        _system.Exit(11);
    }

    private sealed class NoSnapshots : IFileSnapshotReader
    {
        public FileSnapshot? TryRead(string path) => null;
    }
}

public class AppMatchTests
{
    [Theory]
    // By name
    [InlineData("VLC media player", null, "VideoLAN", "VLC media player", "VideoLAN", false, true)]
    [InlineData("7-Zip", "7-Zip Installer", "Igor Pavlov", "7-Zip 24.09 (x64)", "Igor Pavlov", false, true)]
    [InlineData(null, "Notepad++ : a free (GPL) editor", "Don HO", "Notepad++ (64-bit x64)", "Notepad++ Team", false, false)]
    [InlineData("Notepad++", null, "Don HO", "Notepad++ (64-bit x64)", "Notepad++ Team", false, true)]
    [InlineData("Discord", "Discord - https://discord.com/", "Discord Inc.", "Discord", "Discord Inc.", false, true)]
    [InlineData("카카오톡 설치 프로그램", null, "Kakao", "카카오톡", "Kakao Corp.", false, true)]
    [InlineData("PyCharm", "PyCharm Windows Installer", "JetBrains s.r.o.", "PyCharm 2026.2.3", "JetBrains s.r.o.", false, true)]
    [InlineData("FortiClient VPN Online Installation", null, "Fortinet Inc.", "FortiClient VPN", "Fortinet Technologies Inc", false, true)]
    // By publisher, only if new
    [InlineData("Google Installer", "Google Installer", "Google LLC", "Google Chrome", "Google LLC", true, true)]
    [InlineData("Google Installer", "Google Installer", "Google LLC", "Google Chrome", "Google LLC", false, false)]
    [InlineData("Process Explorer", null, "Microsoft Corporation", "Microsoft Edge", "Microsoft Corporation", false, false)]
    [InlineData("Process Explorer", null, "Microsoft Corporation", "Microsoft Visual C++ 2022", "Microsoft Corporation", true, false)]
    [InlineData("Docker Desktop Installer", "Docker Desktop Installer", "Docker Inc.", "Docker Desktop", "Docker Inc.", false, true)]
    // Says too little, or something else
    [InlineData(null, null, null, "Tool", null, true, false)]
    [InlineData("Setup", "Installer", "", "Setup Tool", "", true, false)]
    [InlineData("Tool", null, null, "Toolbox", null, true, false)]
    [InlineData(null, "Desktop App", "Someone", "GitHub Desktop", "GitHub, Inc.", true, false)]
    [InlineData(null, "Media", "Someone", "VLC media player", "VideoLAN", true, false)]
    [InlineData("Tool Pro", null, null, "Tool", null, true, false)]
    [InlineData("Tool", null, "Maker", "", "Maker", true, false)]
    [InlineData("2.0", null, "Inc.", "App 2.0", "Ltd.", true, false)]
    public void A06_exe_fits_an_app_only_by_a_telling_name_or_publisher(
        string? product, string? description, string? company, string app, string? publisher, bool isNew, bool expected) =>
        Assert.Equal(
            expected,
            AppMatch.Fits(new(product, description, company), new("id", app, "1", publisher, null), isNew));
}

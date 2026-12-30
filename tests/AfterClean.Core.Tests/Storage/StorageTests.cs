using AfterClean.Core.Approval;
using AfterClean.Core.Candidates;
using AfterClean.Core.Evidence;
using AfterClean.Core.Storage;
using AfterClean.Core.Tests.Fakes;
using AfterClean.Windows.Files;
using AfterClean.Windows.Startup;

namespace AfterClean.Core.Tests.Storage;

public sealed class StorageTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("AfterCleanTests-").FullName;

    private string PathOf(string name) => Path.Combine(_folder, name);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static HistoryItem Item(string name = "a.msi") =>
        new(DateTimeOffset.UnixEpoch, CandidateKind.Installer, name, CandidateState.Kept, ReasonCode.KeptByUser);

    [Fact]
    public void Settings_round_trip()
    {
        var file = new JsonFile<AppSettings>(PathOf("settings.json"), new());
        var settings = new AppSettings([@"D:\받은 파일", @"C:\b"], false, true, true, Language: "en");

        Assert.True(file.TrySave(settings));

        var loaded = file.Load();
        Assert.Equal(settings.Folders, loaded.Folders);
        Assert.Equal(settings, loaded with { Folders = settings.Folders }); // a list is compared by reference
        Assert.Equal(["settings.json"], Directory.GetFiles(_folder).Select(Path.GetFileName));
    }

    [Fact]
    public void Settings_of_the_first_version_keep_their_folder()
    {
        File.WriteAllText(PathOf("settings.json"), """{"DownloadsPath":"D:\\a","SetupDone":true}""");

        var loaded = new JsonFile<AppSettings>(PathOf("settings.json"), new()).Load();

        Assert.Equal((null, @"D:\a", true), (loaded.Folders, loaded.DownloadsPath, loaded.SetupDone));
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("{ broken")]
    [InlineData("[1, 2]")]
    [InlineData("{\"NotifyInstallers\": \"maybe\"}")]
    public void A13_malformed_settings_give_the_defaults(string text)
    {
        File.WriteAllText(PathOf("settings.json"), text);

        Assert.Equal(new AppSettings(), new JsonFile<AppSettings>(PathOf("settings.json"), new()).Load());
    }

    [Fact]
    public void A13_missing_values_missing_file_and_oversized_file_give_the_defaults()
    {
        var file = new JsonFile<AppSettings>(PathOf("settings.json"), new());
        Assert.Equal(new AppSettings(), file.Load());

        File.WriteAllText(PathOf("settings.json"), "{\"NotifyArchives\": false}");
        Assert.Equal(new AppSettings(NotifyArchives: false), file.Load());

        File.WriteAllText(PathOf("settings.json"), "{}" + new string(' ', JsonFile<AppSettings>.MaxBytes));
        Assert.Equal(new AppSettings(), file.Load());
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"Suggested\": [null, {\"Fingerprint\": \"x\"}], \"History\": [null, {\"FileName\": null}, {\"FileName\": \"a\", \"State\": 99}]}")]
    public void A13_state_with_bad_items_is_cleaned(string text)
    {
        File.WriteAllText(PathOf("state.json"), text);

        var state = new StateStore(new(PathOf("state.json"), AppState.Empty)).Current;

        Assert.Empty(state.Suggested);
        Assert.Empty(state.History);
    }

    [Fact]
    public void Failed_save_keeps_the_old_file()
    {
        var file = new JsonFile<AppSettings>(PathOf("settings.json"), new());
        file.TrySave(new(SetupDone: true));
        using (File.Open(PathOf("settings.json"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.False(file.TrySave(new()));
        }

        Assert.True(file.Load().SetupDone);
    }

    [Fact]
    public void A12_suggested_files_are_not_suggested_again_after_a_restart()
    {
        var clock = new FakeClock();
        SuggestionCoordinator Create() => new(
            clock, new FakeInspector(), new Dictionary<CandidateKind, ICompletionProbe>(), new FakeRecycler());
        var first = Create();
        first.Offer(Make.EligibleCandidate(clock));
        Assert.NotNull(first.ShowNext());
        new StateStore(new(PathOf("state.json"), AppState.Empty)).SetSuggested(first.GetSuggested());

        var second = Create();
        second.Restore(new StateStore(new(PathOf("state.json"), AppState.Empty)).Current.Suggested);

        Assert.Null(second.ShowNext()); // No stale card.
        Assert.False(second.Offer(Make.EligibleCandidate(clock)));
        Assert.True(second.Offer(Make.EligibleCandidate(clock, id: 2)));
        clock.Advance(SuggestionCoordinator.RememberFor);
        Assert.True(second.Offer(Make.EligibleCandidate(clock)));
    }

    [Fact]
    public void Restored_time_in_the_future_still_expires()
    {
        var clock = new FakeClock();
        var sut = new SuggestionCoordinator(
            clock, new FakeInspector(), new Dictionary<CandidateKind, ICompletionProbe>(), new FakeRecycler());
        sut.Restore([new(Make.Identity().Fingerprint, clock.Now.AddYears(5))]);
        Assert.False(sut.Offer(Make.EligibleCandidate(clock)));

        clock.Advance(SuggestionCoordinator.RememberFor);

        Assert.True(sut.Offer(Make.EligibleCandidate(clock)));
    }

    [Fact]
    public void History_is_limited_newest_first_and_stored()
    {
        var store = new StateStore(new(PathOf("state.json"), AppState.Empty));
        for (var i = 0; i < AppState.MaxHistory + 5; i++)
        {
            store.AddHistory(Item($"{i}.msi"));
        }

        var loaded = new StateStore(new(PathOf("state.json"), AppState.Empty)).Current.History;
        Assert.Equal(AppState.MaxHistory, loaded.Count);
        Assert.Equal(Item($"{AppState.MaxHistory + 4}.msi"), loaded[0]);
    }

    [Fact]
    public void Log_is_limited_and_has_no_paths_from_errors()
    {
        var log = new DiagnosticLog(_folder, new FakeClock(), maxBytes: 200);
        for (var i = 0; i < 50; i++)
        {
            log.Write($"line {i}\r\nnext");
        }

        Assert.Equal(DiagnosticLog.Files, Directory.GetFiles(_folder).Length);
        Assert.All(Directory.GetFiles(_folder), f => Assert.InRange(new FileInfo(f).Length, 1, 300));

        try
        {
            File.ReadAllText(PathOf("secret-name.txt"));
        }
        catch (IOException e)
        {
            log.Write(e);
        }

        var text = File.ReadAllText(PathOf("log.txt"));
        Assert.Contains(nameof(FileNotFoundException), text);
        Assert.DoesNotContain("secret-name", text);
    }

    [Fact]
    public void Log_that_cannot_be_written_is_ignored()
    {
        File.WriteAllText(PathOf("file"), "");
        new DiagnosticLog(PathOf("file"), new FakeClock()).Write("x");
    }

    private sealed class FakeRunValue : IRunValue
    {
        public string? Value { get; set; }
        public int Changes { get; private set; }
        public bool Fails { get; set; }

        public string? Get() => Value;

        public void Set(string command) => Change(command);

        public void Delete() => Change(null);

        private void Change(string? value)
        {
            Changes++;
            Value = Fails ? throw new UnauthorizedAccessException() : value;
        }
    }

    [Fact]
    public void A14_startup_changes_only_when_the_user_changes_it()
    {
        var value = new FakeRunValue();
        var sut = new StartupRegistration(@"C:\my apps\AfterClean.App.exe", value);
        Assert.False(sut.IsEnabled());

        Assert.True(StartupOption.Apply(sut, false));
        Assert.Equal(0, value.Changes);

        Assert.True(StartupOption.Apply(sut, true));
        Assert.True(StartupOption.Apply(sut, true));
        Assert.Equal((1, "\"C:\\my apps\\AfterClean.App.exe\""), (value.Changes, value.Value));

        Assert.True(StartupOption.Apply(sut, false));
        Assert.Null(value.Value);
    }

    [Fact]
    public void A14_entry_of_another_program_is_never_removed()
    {
        var value = new FakeRunValue { Value = @"C:\other\AfterClean.App.exe" };
        var sut = new StartupRegistration(@"C:\app\AfterClean.App.exe", value);

        Assert.True(sut.IsUsedByOther());
        Assert.True(sut.TrySet(false));

        Assert.Equal((0, @"C:\other\AfterClean.App.exe"), (value.Changes, value.Value));
    }

    [Fact]
    public void A14_failure_is_reported() =>
        Assert.False(StartupOption.Apply(new StartupRegistration("a.exe", new FakeRunValue { Fails = true }), true));

    [Fact]
    public void A10_system_and_profile_folders_cannot_be_the_downloads_folder()
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Assert.True(WatchedFolder.IsSuitable(Path.Combine(profile, "Downloads")));
        Assert.False(WatchedFolder.IsSuitable(profile));
        Assert.False(WatchedFolder.IsSuitable(Path.Combine(Path.GetDirectoryName(profile)!, "Public", "Downloads")));
        Assert.False(WatchedFolder.IsSuitable(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Installer")));
        Assert.False(WatchedFolder.IsSuitable(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)));
        Assert.False(WatchedFolder.IsSuitable(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)));
    }
}

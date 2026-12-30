using System.Runtime.InteropServices;
using AfterClean.Core.Approval;
using AfterClean.Core.Files;
using AfterClean.Windows.Files;
using AfterClean.Windows.Recycling;

namespace AfterClean.Core.Tests.Windows;

/// <summary>
/// Uses temporary files and a fake shell. The real shell operation is never performed here; that
/// is manual test M04.
/// </summary>
public sealed class RecycleGatewayTests : IDisposable
{
    private readonly TempDownloads _temp = new();
    private readonly FakeShell _shell;
    private readonly FakeSettings _settings = new();
    private readonly RecycleGateway _sut;
    private readonly string _path;
    private readonly FileIdentity _identity;
    private int _commits;

    public RecycleGatewayTests()
    {
        _shell = new(_temp.Outside);
        _sut = new(_temp.Root, _settings, _shell, p => p.StartsWith(_temp.Outside, StringComparison.OrdinalIgnoreCase));
        _path = _temp.Write("app.msi");
        _identity = new WindowsFileInspector(_temp.Root).InspectAsync(_path, default).Result.Identity!;
    }

    public void Dispose() => _temp.Dispose();

    private Task<RecycleResult> Recycle(bool commit = true, FileIdentity? expected = null, string? path = null) =>
        _sut.RecycleAsync(
            path ?? _path,
            expected ?? _identity,
            () =>
            {
                _commits++;
                return commit;
            },
            default);

    private void AssertUntouched(int shellCalls)
    {
        Assert.Equal("content", File.ReadAllText(_path));
        Assert.Equal(shellCalls, _shell.Calls);
    }

    [Fact]
    public async Task A09_verified_file_is_recycled_once_on_an_sta_thread()
    {
        Assert.Equal(RecycleResult.Recycled, await Recycle());

        Assert.False(File.Exists(_path));
        Assert.Equal((1, 1), (_commits, _shell.Calls));
        Assert.Equal(ApartmentState.STA, _shell.Apartment);
    }

    [Fact]
    public async Task A09_msi_outside_the_watched_folders_is_recycled_and_an_archive_there_is_not()
    {
        var bin = Directory.CreateDirectory(Path.Combine(_temp.Outside, "bin")).FullName;
        var shell = new FakeShell(bin);
        var scope = new FileScope([_temp.Root], _ => true);
        var sut = new RecycleGateway(scope, _settings, shell, p => p.StartsWith(bin, StringComparison.OrdinalIgnoreCase));
        var msi = Path.Combine(_temp.Outside, "b.msi");
        var zip = Path.Combine(_temp.Outside, "b.zip");
        File.WriteAllText(msi, "b");
        File.WriteAllText(zip, "b");
        var identity = (await new WindowsFileInspector(scope).InspectAsync(msi, default)).Identity!;
        var zipIdentity = (await new WindowsFileInspector(_temp.OpenOutside()).InspectAsync(zip, default)).Identity!;

        Assert.Equal(RecycleResult.IdentityMismatch, await sut.RecycleAsync(zip, zipIdentity, () => true, default));
        Assert.Equal(0, shell.Calls);
        Assert.Equal(RecycleResult.Recycled, await sut.RecycleAsync(msi, identity, () => true, default));
        Assert.Equal((false, true), (File.Exists(msi), File.Exists(zip)));
    }

    [Fact]
    public async Task A11_unavailable_bin_never_reaches_the_shell()
    {
        _settings.Available = false;

        Assert.Equal(RecycleResult.Unavailable, await Recycle());

        Assert.Equal(0, _commits);
        AssertUntouched(shellCalls: 0);
    }

    [Fact]
    public async Task A10_changed_or_unverifiable_file_never_reaches_the_shell()
    {
        Assert.Equal(RecycleResult.IdentityMismatch, await Recycle(expected: _identity with { FileId = 1 }));
        Assert.Equal(
            RecycleResult.IdentityMismatch, await Recycle(expected: _identity with { Sha256 = new('0', 64) }));
        Assert.Equal(RecycleResult.IdentityMismatch, await Recycle(path: _temp.PathOf("none.msi")));
        var outside = Path.Combine(_temp.Outside, "app.msi");
        File.Copy(_path, outside);
        Assert.Equal(RecycleResult.IdentityMismatch, await Recycle(path: outside));
        TempDownloads.CreateHardLink(_temp.PathOf("alias.msi"), _path);
        Assert.Equal(RecycleResult.IdentityMismatch, await Recycle());

        Assert.Equal(0, _commits);
        AssertUntouched(shellCalls: 0);
    }

    [Fact]
    public async Task A11_file_held_by_another_program_is_not_given_to_the_shell()
    {
        using (new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.Equal(RecycleResult.InUse, await Recycle());
        }

        Assert.Equal(0, _commits);
        AssertUntouched(shellCalls: 0);
    }

    [Fact]
    public async Task A09_file_that_is_released_soon_is_recycled()
    {
        var other = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var result = Recycle();
        await Task.Delay(600);
        Assert.False(result.IsCompleted);
        await other.DisposeAsync();

        Assert.Equal(RecycleResult.Recycled, await result);
        Assert.Equal((1, 1), (_commits, _shell.Calls));
    }

    [Fact]
    public async Task Refused_commit_never_reaches_the_shell()
    {
        Assert.Equal(RecycleResult.NotCommitted, await Recycle(commit: false));

        AssertUntouched(shellCalls: 0);
    }

    [Theory]
    [InlineData(ShellOutcome.Failed, RecycleResult.Failed)]
    [InlineData(ShellOutcome.Cancelled, RecycleResult.Cancelled)]
    [InlineData(ShellOutcome.Refused, RecycleResult.Unavailable)]
    [InlineData(ShellOutcome.Unknown, RecycleResult.Unknown)]
    [InlineData(ShellOutcome.Recycled, RecycleResult.Unknown)]
    public async Task A11_shell_result_without_a_move_is_reported_truthfully(object outcome, RecycleResult expected)
    {
        _shell.Action = (_, _) => (ShellOutcome)outcome;

        Assert.Equal(expected, await Recycle());

        AssertUntouched(shellCalls: 1);
    }

    [Theory]
    [InlineData(ShellOutcome.Recycled)]
    [InlineData(ShellOutcome.Failed)]
    public async Task A11_file_that_left_for_somewhere_else_is_an_unknown_outcome(object outcome)
    {
        _shell.Action = (path, _) =>
        {
            File.Move(path, _temp.PathOf("elsewhere.msi"));
            return (ShellOutcome)outcome;
        };

        Assert.Equal(RecycleResult.Unknown, await Recycle());
    }

    [Fact]
    public async Task A10_file_cannot_be_written_during_the_operation_and_a_swap_is_refused()
    {
        _shell.Action = (path, mayDelete) =>
        {
            Assert.Throws<IOException>(() => File.OpenWrite(path));
            Assert.True(mayDelete());
            File.Move(path, _temp.PathOf("original.msi"));
            File.WriteAllText(path, "another file");
            return mayDelete() ? ShellOutcome.Recycled : ShellOutcome.Refused;
        };

        Assert.Equal(RecycleResult.Unknown, await Recycle());

        Assert.Equal("another file", File.ReadAllText(_path));
    }

    [Fact]
    public async Task A11_bin_turned_off_at_the_last_moment_refuses()
    {
        _shell.Action = (_, mayDelete) =>
        {
            _settings.Available = false;
            return mayDelete() ? ShellOutcome.Recycled : ShellOutcome.Refused;
        };

        Assert.Equal(RecycleResult.Unavailable, await Recycle());

        AssertUntouched(shellCalls: 1);
    }

    [Fact]
    public async Task Exception_in_the_shell_is_passed_on()
    {
        _shell.Action = (_, _) => throw new COMException();

        await Assert.ThrowsAsync<COMException>(() => Recycle());
    }

    [Theory]
    [InlineData(0, 100, null, false, true)]
    [InlineData(0, 100, 0, false, true)]
    [InlineData(1, 100, null, false, false)]
    [InlineData(null, 100, null, false, false)]
    [InlineData(0, null, null, false, false)]
    [InlineData(0, 100, 1, false, false)]
    [InlineData(0, 100, null, true, false)]
    [InlineData(0, 10, null, false, false)]
    public void A11_bin_settings_must_all_be_known_and_allow_it(
        object? nuke, object? capacity, object? globalNuke, bool policy, bool expected) =>
        Assert.Equal(expected, RecycleBinSettings.Allows(nuke, capacity, globalNuke, policy, 10 * 1024 * 1024));

    [Fact]
    public void Bin_settings_of_an_unknown_volume_do_not_allow_it() =>
        Assert.False(new RecycleBinSettings().CanHold(@"\\server\share\a.msi", 1));

    [Theory]
    [InlineData(@"C:\$Recycle.Bin\S-1-5-21\$R1.msi", true)]
    [InlineData(@"C:\Downloads\$Recycle.Bin\a.msi", false)]
    [InlineData(@"C:\Downloads\a.msi", false)]
    public void Bin_location_is_recognized(string path, bool expected) =>
        Assert.Equal(expected, RecycleGateway.IsInRecycleBin(path));

    [Fact]
    public void A11_sink_refuses_a_permanent_deletion_before_it_happens()
    {
        var asked = 0;
        var sink = new ShellRecycler.Sink(() => ++asked > 0);

        Assert.True(sink.PreDeleteItem(0, 0) < 0);
        Assert.Equal(0, asked);
        Assert.Equal(ShellOutcome.Refused, sink.GetOutcome(0, true));

        Assert.True(new ShellRecycler.Sink(() => false).PreDeleteItem(0x80, 0) < 0);
        Assert.True(new ShellRecycler.Sink(() => throw new IOException()).PreDeleteItem(0x80, 0) < 0);
    }

    [Theory]
    [InlineData(0, 1, 0, false, ShellOutcome.Recycled)]
    [InlineData(0, 0, 0, false, ShellOutcome.Unknown)]
    [InlineData(-1, 0, 0, false, ShellOutcome.Failed)]
    [InlineData(-1, 1, 0, false, ShellOutcome.Failed)]
    [InlineData(0, 1, 0, true, ShellOutcome.Unknown)]
    [InlineData(0, 1, -1, false, ShellOutcome.Unknown)]
    public void A11_success_needs_every_signal_from_the_shell(
        int deleteResult, int created, int performed, bool aborted, object expected)
    {
        var sink = new ShellRecycler.Sink(() => true);
        Assert.Equal(0, sink.PreDeleteItem(0x80, 0));
        sink.PostDeleteItem(0x80, 0, deleteResult, created);

        Assert.Equal((ShellOutcome)expected, sink.GetOutcome(performed, aborted));
    }

    [Fact]
    public void A11_nothing_done_by_the_shell_is_not_success()
    {
        var sink = new ShellRecycler.Sink(() => true);

        Assert.Equal(ShellOutcome.Unknown, sink.GetOutcome(0, false));
        Assert.Equal(ShellOutcome.Cancelled, sink.GetOutcome(0, true));
        Assert.Equal(ShellOutcome.Failed, sink.GetOutcome(-1, false));
    }

    [Fact]
    public void A11_flags_ask_for_recycling_and_never_confirm_automatically()
    {
        Assert.Equal(0u, ShellRecycler.Flags & 0x10); // FOF_NOCONFIRMATION
        Assert.NotEqual(0u, ShellRecycler.Flags & 0x80000); // FOFX_RECYCLEONDELETE
        Assert.NotEqual(0u, ShellRecycler.Flags & 0x4000); // FOF_WANTNUKEWARNING
    }

    [Fact]
    public void Shell_request_can_be_prepared_and_dropped_without_touching_the_file()
    {
        var thread = new Thread(() =>
        {
            var operation = ShellRecycler.Prepare(_path, new ShellRecycler.Sink(() => false));
            Assert.False(operation.GetAnyOperationsAborted());
            Marshal.FinalReleaseComObject(operation);
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        AssertUntouched(shellCalls: 0);
    }

    private sealed class FakeSettings : IRecycleBinSettings
    {
        public bool Available { get; set; } = true;

        public bool CanHold(string path, long size) => Available;
    }

    /// <summary>Moves the file to a temporary folder that stands in for the bin.</summary>
    private sealed class FakeShell : IShellRecycler
    {
        public FakeShell(string bin) => Action = (path, mayDelete) =>
        {
            Assert.True(mayDelete());
            File.Move(path, Path.Combine(bin, "$R1.msi"));
            return ShellOutcome.Recycled;
        };

        public int Calls { get; private set; }
        public ApartmentState Apartment { get; private set; }
        public Func<string, Func<bool>, ShellOutcome> Action { get; set; }

        public ShellOutcome Recycle(string path, Func<bool> mayDelete)
        {
            Calls++;
            Apartment = Thread.CurrentThread.GetApartmentState();
            return Action(path, mayDelete);
        }
    }
}

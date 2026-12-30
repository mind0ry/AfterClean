using System.Runtime.InteropServices;
using System.Text;
using AfterClean.Core.Candidates;
using AfterClean.Core.Installers;
using AfterClean.Windows.Files;
using AfterClean.Windows.Installers;

namespace AfterClean.Core.Tests.Windows;

public sealed class MsiAdapterTests : IDisposable
{
    private readonly TempDownloads _temp = new();

    public void Dispose() => _temp.Dispose();

    private static MsiEvent Parse(int id, params object?[] fields) =>
        MsiEventParser.Parse(id, 1, DateTimeOffset.UnixEpoch, true, new ObservationEpoch().Stamp(), fields);

    [Fact]
    public void Expected_event_layouts_are_read()
    {
        var product = Guid.NewGuid();
        var data = Encoding.ASCII.GetBytes(product.ToString("B").ToUpperInvariant());

        var begin = Parse(1040, @"C:\a.msi", "123", "(NULL)", "(NULL)", "(NULL)", "(NULL)");
        var completed = Parse(1033, "Name", "1.0", "1033", "1603", "Maker", "(NULL)", (byte[])[.. data, .. new byte[44]]);
        var succeeded = Parse(11707, "text", "(NULL)", "(NULL)", "(NULL)", "(NULL)", "(NULL)", data);

        Assert.Equal((@"C:\a.msi", 123), (begin.PackagePath, begin.ClientProcessId));
        Assert.Equal((1603, product), (completed.Status, completed.ProductCode));
        Assert.Equal(product, succeeded.ProductCode);
    }

    [Fact]
    public void Unexpected_event_layouts_leave_fields_empty()
    {
        Assert.Null(Parse(1040).PackagePath);
        Assert.Null(Parse(1040, @"C:\a.msi", "-1").ClientProcessId);
        Assert.Null(Parse(1033, "Name", "1.0", "1033", "ok", "Maker").Status);
        Assert.Null(Parse(1033, "Name").Status);
        Assert.Null(Parse(11707, "text", new byte[38]).ProductCode);
        Assert.Null(Parse(11707, "text", new byte[3]).ProductCode);
    }

    [Fact]
    public async Task Product_code_is_read_from_the_package_without_changing_it()
    {
        var product = Guid.NewGuid();
        var path = _temp.PathOf("app.msi");
        MsiFixture.Create(path, product);
        var inspector = new WindowsFileInspector(_temp.Root);
        var before = (await inspector.InspectAsync(path, default)).Identity!;

        var package = await new MsiPackageReader(_temp.Root).TryReadAsync(path, default);

        Assert.Equal(product, package!.ProductCode);
        Assert.True(package.File.Matches(before));
        Assert.Equal(before, (await inspector.InspectAsync(path, default)).Identity);
    }

    [Fact]
    public async Task Invalid_package_gives_nothing() =>
        Assert.Null(await new MsiPackageReader(_temp.Root).TryReadAsync(_temp.Write("bad.msi"), default));

    [Fact]
    public void A07_process_that_is_not_the_installer_is_refused()
    {
        var sut = new MsiSystem();

        Assert.Null(sut.FindClient(Environment.ProcessId, DateTimeOffset.Now));
        Assert.Null(sut.FindClient(int.MaxValue, DateTimeOffset.Now));
        Assert.True(MsiSystem.IsWindowsInstallerPath(Path.Combine(Environment.SystemDirectory, "MSIEXEC.EXE")));
        Assert.False(MsiSystem.IsWindowsInstallerPath(_temp.PathOf("msiexec.exe")));
    }

    [Fact]
    public void A07_process_that_started_later_or_in_another_session_is_not_the_client()
    {
        var time = DateTimeOffset.UnixEpoch;
        Assert.True(MsiSystem.IsPlausible(1, 1, time, time));
        Assert.False(MsiSystem.IsPlausible(1, 1, time.AddTicks(1), time));
        Assert.False(MsiSystem.IsPlausible(2, 1, time, time));
    }

    [Fact]
    public void A07_only_a_process_started_from_explorer_counts_as_opened_by_the_user()
    {
        using var child = System.Diagnostics.Process.Start(
            new System.Diagnostics.ProcessStartInfo("cmd.exe", "/c pause") { CreateNoWindow = true, RedirectStandardInput = true })!;
        try
        {
            Assert.Equal(Environment.ProcessId, MsiSystem.GetParentId(child.Id));
            Assert.Contains("/c pause", MsiSystem.GetCommandLine(child.Id));
            Assert.False(MsiSystem.IsStartedFromExplorer(child.Id, child.StartTime));
            Assert.Null(MsiSystem.FindOpenedFile(child.Id, child.StartTime));
            Assert.Null(MsiSystem.GetCommandLine(int.MaxValue));
            Assert.False(MsiSystem.IsStartedFromExplorer(int.MaxValue, DateTimeOffset.Now));
        }
        finally
        {
            child.Kill();
        }
    }

    [Theory]
    [InlineData(@"""C:\Windows\System32\msiexec.exe"" /i ""D:\my data\a.msi"" ", true)] // as Explorer does it
    [InlineData(@"""C:\Windows\System32\msiexec.exe"" /i ""D:\a.msi"" /qn", false)]
    [InlineData(@"""C:\Windows\System32\msiexec.exe"" /qn /i ""D:\a.msi""", false)]
    [InlineData(@"""C:\Windows\System32\msiexec.exe"" /i ""D:\a.msi"" PROPERTY=""x""", false)]
    [InlineData(@"""C:\Windows\System32\msiexec.exe"" /f ""D:\a.msi""", false)]
    [InlineData("msiexec /i D:\\a.msi", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void A07_only_the_plain_open_command_counts_as_opened_by_the_user(string? commandLine, bool expected) =>
        Assert.Equal(expected ? @"D:\my data\a.msi" : null, MsiSystem.ParsePlainOpen(commandLine));

    [Fact]
    public void A07_reused_process_id_is_not_the_same_client()
    {
        var sut = new MsiSystem();
        using var self = System.Diagnostics.Process.GetCurrentProcess();
        var client = new MsiClient(self.Id, self.StartTime);

        Assert.True(sut.IsRunning(client));
        Assert.False(sut.IsRunning(client with { StartedAt = client.StartedAt.AddSeconds(-1) }));
        Assert.False(sut.IsRunning(client with { ProcessId = int.MaxValue }));
    }

    [Fact]
    public void Unknown_product_is_not_installed() => Assert.False(new MsiSystem().IsInstalled(Guid.NewGuid()));

    [Fact]
    public void Event_subscription_can_be_restarted()
    {
        var epoch = new ObservationEpoch();
        using var watcher = new MsiEventWatcher(epoch, new(epoch));
        Assert.True(watcher.TryStart());
        Assert.True(watcher.TryStart());
        Assert.False(watcher.IsDown);
    }

    [Fact]
    public void Event_subscription_starts_and_stops_without_elevation()
    {
        var epoch = new ObservationEpoch();
        using var watcher = new MsiEventWatcher(epoch, new(epoch));
        Assert.True(watcher.TryStart());
    }

    /// <summary>Creates an empty database with a Property table. It cannot install anything.</summary>
    private static class MsiFixture
    {
        public static void Create(string path, Guid product)
        {
            Check(MsiOpenDatabaseW(path, 3 /* MSIDBOPEN_CREATE */, out var database));
            Execute(database, "CREATE TABLE `Property` (`Property` CHAR(72) NOT NULL, `Value` CHAR(0) NOT NULL "
                + "LOCALIZABLE PRIMARY KEY `Property`)");
            Execute(database, "INSERT INTO `Property` (`Property`, `Value`) VALUES ('ProductCode', '"
                + product.ToString("B").ToUpperInvariant() + "')");
            Check(MsiDatabaseCommit(database));
            Check(MsiCloseHandle(database));
        }

        private static void Execute(uint database, string sql)
        {
            Check(MsiDatabaseOpenViewW(database, sql, out var view));
            Check(MsiViewExecute(view, 0));
            Check(MsiCloseHandle(view));
        }

        private static void Check(uint result) => Assert.Equal(0u, result);

        [DllImport("msi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern uint MsiOpenDatabaseW(string path, nint persist, out uint database);

        [DllImport("msi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern uint MsiDatabaseOpenViewW(uint database, string query, out uint view);

        [DllImport("msi.dll", ExactSpelling = true)]
        private static extern uint MsiViewExecute(uint view, uint record);

        [DllImport("msi.dll", ExactSpelling = true)]
        private static extern uint MsiDatabaseCommit(uint database);

        [DllImport("msi.dll", ExactSpelling = true)]
        private static extern uint MsiCloseHandle(uint handle);
    }
}

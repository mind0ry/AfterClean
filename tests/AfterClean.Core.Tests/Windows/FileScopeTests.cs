using AfterClean.Core.Candidates;
using AfterClean.Core.Files;
using AfterClean.Core.Observation;
using AfterClean.Windows.Files;

namespace AfterClean.Core.Tests.Windows;

public sealed class FileScopeTests : IDisposable
{
    private readonly TempDownloads _temp = new();
    private readonly FileScope _sut;

    // The temporary folder is inside the application data, which is otherwise excluded.
    public FileScopeTests() => _sut = new([_temp.Root], _ => true);

    public void Dispose() => _temp.Dispose();

    private string WriteOutside(string name)
    {
        var path = Path.Combine(_temp.Outside, name);
        File.WriteAllText(path, "x");
        return path;
    }

    [Fact]
    public void A07_only_msi_files_count_outside_the_watched_folders()
    {
        Assert.Equal(FileStatus.Verified, _sut.CheckLocation(WriteOutside("a.msi")));
        Assert.Equal(FileStatus.OutsideRoot, _sut.CheckLocation(WriteOutside("a.zip")));
        Assert.Equal(FileStatus.OutsideRoot, _sut.CheckLocation(WriteOutside("a.exe")));
        Assert.Equal(FileStatus.Verified, _sut.CheckLocation(_temp.Write("a.zip")));
        Assert.False(_sut.IsFolderInScope(_temp.Outside));
        Assert.True(_sut.IsFolderInScope(_temp.Root.Path));
        Assert.True(new FileScope([_temp.Root, _temp.OpenOutside()]).IsFolderInScope(_temp.Outside));
    }

    [Theory]
    [InlineData(@"C:\Windows\Installer\1a2b.msi")]
    [InlineData(@"C:\ProgramData\Package Cache\x\a.msi")]
    [InlineData(@"C:\Program Files\App\a.msi")]
    [InlineData(@"D:\Program Files (x86)\App\a.msi")]
    [InlineData(@"D:\$Recycle.Bin\S-1\$R1.msi")]
    [InlineData(@"C:\$WINDOWS.~BT\a.msi")]
    [InlineData(@"D:\System Volume Information\a.msi")]
    [InlineData(@"C:\Users\someone-else\Downloads\a.msi")]
    [InlineData(@"\\server\share\a.msi")]
    [InlineData(@"\\?\D:\data\a.msi")]
    [InlineData(@"D:\data\..\Windows\a.msi")]
    [InlineData(@"D:\data\a.txt:b.msi")]
    [InlineData(@"data\a.msi")]
    public void A07_system_program_and_foreign_folders_stay_excluded(string path)
    {
        var sut = new FileScope([_temp.Root]);
        Assert.False(sut.Contains(path));
        Assert.Equal(FileStatus.OutsideRoot, sut.CheckLocation(path));
    }

    [Fact]
    public void A07_application_data_is_excluded_and_plain_folders_are_not()
    {
        var sut = new FileScope([_temp.Root]);
        Assert.False(sut.Contains(Path.Combine(_temp.Outside, "a.msi")));
        Assert.False(sut.Contains(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + @"\AppData\LocalLow\x\a.msi"));
        Assert.True(sut.Contains(@"D:\data\a.msi"));
        Assert.True(sut.Contains(@"D:\a.msi"));
    }

    [Fact]
    public void A07_msi_behind_a_link_is_refused()
    {
        WriteOutside("a.msi");
        var link = Path.Combine(Path.GetDirectoryName(_temp.Outside)!, "link");
        TempDownloads.CreateJunction(link, _temp.Outside);

        Assert.Equal(FileStatus.LinkInPath, _sut.CheckLocation(link + @"\a.msi"));
    }

    [Theory]
    [InlineData(0, false)] // unknown
    [InlineData(7, false)] // USB
    [InlineData(9, false)] // iSCSI
    [InlineData(14, false)] // virtual
    [InlineData(15, false)] // virtual disk file
    [InlineData(20, false)] // NVMe over a network
    [InlineData(11, true)] // SATA
    [InlineData(17, true)] // NVMe
    public void A07_external_drives_are_not_supported(uint busType, bool expected) =>
        Assert.Equal(expected, LocalDrive.IsInternal(busType));

    [Fact]
    public void A01_folder_inside_another_one_is_watched_once()
    {
        // OpenAll refuses the application data, so nothing is left of the temporary folders.
        Assert.Empty(WatchedFolder.OpenAll([_temp.Root.Path]));
        Directory.CreateDirectory(_temp.PathOf("sub"));
        var opened = WatchedFolder.OpenAll(
            [_temp.PathOf("sub"), _temp.Root.Path, _temp.Root.Path + '\\', _temp.Outside, _temp.PathOf("none")], _ => true);
        Assert.Equal([_temp.Root.Path, _temp.Outside], opened.Select(f => f.Path));
    }

    [Fact]
    public void A12_missing_folder_does_not_stop_the_others_and_comes_back()
    {
        var epoch = new ObservationEpoch();
        var other = _temp.OpenOutside();
        using var watchers = new DownloadWatchers([_temp.Root, other], epoch, new(epoch));
        watchers.Start();
        var before = epoch.Stamp();
        var moved = _temp.Outside + "-moved";
        Directory.Move(_temp.Outside, moved);

        watchers.CheckFolder();
        Assert.True(watchers.IsDown);
        Assert.False(before.IsCurrent);
        Assert.False(epoch.Stamp().IsCurrent);

        Assert.True(watchers.TryRestart());
        Assert.Equal((false, 1), (watchers.IsDown, watchers.AsideCount));
        var between = epoch.Stamp();
        Assert.True(between.IsCurrent);

        Directory.Move(moved, _temp.Outside);
        watchers.CheckFolder();
        Assert.Equal((false, 0), (watchers.IsDown, watchers.AsideCount));
        Assert.False(between.IsCurrent); // makes the worker scan again
        Assert.True(epoch.Stamp().IsCurrent);
    }

    [Fact]
    public void A12_last_missing_folder_keeps_the_app_down()
    {
        var epoch = new ObservationEpoch();
        using var watchers = new DownloadWatchers([_temp.OpenOutside()], epoch, new(epoch));
        watchers.Start();
        Directory.Move(_temp.Outside, _temp.Outside + "-moved");

        watchers.CheckFolder();
        Assert.False(watchers.TryRestart());
        Assert.True(watchers.IsDown);
        Assert.False(epoch.Stamp().IsCurrent);
    }
}

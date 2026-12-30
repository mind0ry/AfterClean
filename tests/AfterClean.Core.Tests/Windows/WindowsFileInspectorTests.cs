using System.Security.Cryptography;
using System.Text;
using AfterClean.Core.Files;
using AfterClean.Windows.Files;

namespace AfterClean.Core.Tests.Windows;

public sealed class WindowsFileInspectorTests : IDisposable
{
    private readonly TempDownloads _temp = new();
    private readonly WindowsFileInspector _sut;

    public WindowsFileInspectorTests() => _sut = new(_temp.Root);

    public void Dispose() => _temp.Dispose();

    private async Task AssertStatus(FileStatus expected, string path)
    {
        var result = await _sut.InspectAsync(path, default);
        Assert.Equal(expected, result.Status);
        Assert.Equal(expected == FileStatus.Verified, result.Identity is not null);
    }

    [Fact]
    public async Task Normal_file_is_verified_with_its_hash()
    {
        var path = _temp.Write("sub/app.msi", "hello");

        var identity = (await _sut.InspectAsync(path, default)).Identity!;

        Assert.Equal(5, identity.Size);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("hello"))), identity.Sha256);
        Assert.Equal(identity, (await _sut.InspectAsync(path, default)).Identity);
        Assert.True(_sut.TryRead(path)!.Matches(identity));
    }

    [Fact]
    public async Task A10_replacement_with_the_same_content_has_another_identity()
    {
        var path = _temp.Write("app.msi");
        var time = File.GetLastWriteTimeUtc(path);
        var before = (await _sut.InspectAsync(path, default)).Identity;
        var replacement = _temp.Write("other.msi");
        File.SetLastWriteTimeUtc(replacement, time);
        File.Move(replacement, path, overwrite: true);

        var after = (await _sut.InspectAsync(path, default)).Identity;

        Assert.NotNull(after);
        Assert.NotEqual(before, after);
        Assert.Equal(before, before! with { Sha256 = after.Sha256 });
    }

    [Fact]
    public async Task A10_paths_outside_the_root_are_rejected()
    {
        var outside = Path.Combine(_temp.Outside, "app.msi");
        File.WriteAllText(outside, "x");
        var sibling = Directory.CreateDirectory(_temp.Root.Path + "2").FullName;
        File.WriteAllText(Path.Combine(sibling, "app.msi"), "x");

        await AssertStatus(FileStatus.OutsideRoot, outside);
        await AssertStatus(FileStatus.OutsideRoot, Path.Combine(sibling, "app.msi"));
        await AssertStatus(FileStatus.OutsideRoot, _temp.PathOf(@"..\Outside\app.msi"));
        await AssertStatus(FileStatus.OutsideRoot, @"\\server\share\app.msi");
        await AssertStatus(FileStatus.OutsideRoot, "app.msi");
        await AssertStatus(FileStatus.OutsideRoot, _temp.Write("a.msi") + ":s.msi");
    }

    [Fact]
    public async Task A10_junction_in_the_path_is_rejected()
    {
        File.WriteAllText(Path.Combine(_temp.Outside, "app.msi"), "x");
        TempDownloads.CreateJunction(_temp.PathOf("link"), _temp.Outside);

        await AssertStatus(FileStatus.LinkInPath, _temp.PathOf(@"link\app.msi"));
    }

    [Fact]
    public async Task A10_hard_linked_file_is_rejected()
    {
        var path = _temp.Write("app.msi");
        TempDownloads.CreateHardLink(Path.Combine(_temp.Outside, "alias.msi"), path);

        await AssertStatus(FileStatus.HardLinked, path);
    }

    [Fact]
    public async Task A10_replaced_root_is_rejected()
    {
        var path = _temp.Write("app.msi");
        Directory.Move(_temp.Root.Path, _temp.Root.Path + "-old");
        _temp.Write("app.msi");

        await AssertStatus(FileStatus.RootChanged, path);
    }

    [Fact]
    public async Task A01_file_with_an_active_writer_is_rejected()
    {
        var path = _temp.Write("app.msi");
        using (new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite))
        {
            await AssertStatus(FileStatus.InUse, path);
        }

        await AssertStatus(FileStatus.Verified, path);
    }

    [Fact]
    public async Task File_open_for_reading_by_an_installer_is_accepted()
    {
        var path = _temp.Write("app.msi");
        using var installer = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);

        await AssertStatus(FileStatus.Verified, path);
        Assert.NotNull(_sut.TryRead(path));
    }

    [Fact]
    public async Task Missing_folders_and_other_types_are_rejected()
    {
        await AssertStatus(FileStatus.Missing, _temp.PathOf("none.msi"));
        await AssertStatus(FileStatus.UnsupportedType, _temp.Write("notes.txt"));
        Directory.CreateDirectory(_temp.PathOf("folder.msi"));
        Assert.Null((await _sut.InspectAsync(_temp.PathOf("folder.msi"), default)).Identity);
        Assert.Null(_sut.TryRead(_temp.PathOf("folder.msi")));
    }

    [Fact]
    public async Task Cancelled_inspection_throws_and_releases_the_file()
    {
        var path = _temp.Write("app.msi");

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => _sut.InspectAsync(path, new CancellationToken(canceled: true)));

        File.Delete(path);
    }

    [Fact]
    public void Unsupported_roots_are_refused()
    {
        TempDownloads.CreateJunction(_temp.PathOf("link"), _temp.Outside);

        Assert.Null(WatchedFolder.TryOpen(_temp.PathOf("link"), out var link));
        Assert.Equal(FileStatus.LinkInPath, link);
        Assert.Null(WatchedFolder.TryOpen(@"\\server\share", out var network));
        Assert.Equal(FileStatus.UnsupportedVolume, network);
        Assert.Null(WatchedFolder.TryOpen(_temp.PathOf("none"), out var missing));
        Assert.Equal(FileStatus.Missing, missing);
        Assert.Null(WatchedFolder.TryOpen(Path.GetPathRoot(_temp.Root.Path)!, out _));
    }

    [Fact]
    public async Task A10_change_time_reveals_a_rewrite_that_restores_the_last_write_time()
    {
        var path = _temp.Write("app.msi", "aaaa");
        var written = File.GetLastWriteTimeUtc(path);
        var first = (await _sut.InspectAsync(path, default)).ChangedAt!.Value;
        await Task.Delay(50);
        var usedAt = DateTimeOffset.UtcNow;
        await Task.Delay(50);
        File.WriteAllText(path, "bbbb");
        File.SetLastWriteTimeUtc(path, written);

        var second = (await _sut.InspectAsync(path, default)).ChangedAt!.Value;

        Assert.True(first < usedAt);
        Assert.True(second > usedAt);
    }

    [Theory]
    [InlineData(0x20, false)]
    [InlineData(0x400, true)]
    [InlineData(0x1000, true)]
    [InlineData(0x40000, true)]
    [InlineData(0x400000, true)]
    public void Links_and_cloud_placeholders_are_recognized(int attributes, bool expected) =>
        Assert.Equal(expected, PathChecks.IsLinkOrPlaceholder((FileAttributes)attributes));

    [Fact]
    public async Task Long_paths_are_supported()
    {
        var folder = string.Join('/', Enumerable.Repeat(new string('d', 60), 5));

        await AssertStatus(FileStatus.Verified, _temp.Write(folder + "/app.msi"));
    }
}

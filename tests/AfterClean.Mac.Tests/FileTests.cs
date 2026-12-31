using System.Text;
using AfterClean.Core.Approval;
using AfterClean.Core.Archives;
using AfterClean.Core.Files;
using AfterClean.Mac.Archives;
using AfterClean.Mac.Files;
using AfterClean.Mac.Recycling;

namespace AfterClean.Mac.Tests;

public sealed class FileTests : IDisposable
{
    private readonly TempFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    private Task<FileInspection> InspectAsync(string path) => new MacFileInspector(_temp.Scope).InspectAsync(path, default);

    [Fact]
    public async Task Inspect_PlainZip_IsVerifiedWithTheTimeItCameIn()
    {
        var path = _temp.Zip("a.zip", ("a.txt", "x"));
        File.SetLastWriteTimeUtc(path, new(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));

        var result = await InspectAsync(path);

        Assert.Equal(FileStatus.Verified, result.Status);
        Assert.Equal(new FileInfo(path).Length, result.Identity!.Size);
        Assert.Equal(new(2020, 1, 1, 0, 0, 0, TimeSpan.Zero), result.Identity.LastWriteUtc);
        Assert.InRange(result.ChangedAt!.Value, DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddSeconds(1));
    }

    [Fact]
    public async Task Inspect_LinksAndOtherPlaces_AreRefused()
    {
        var real = _temp.Zip("real.zip", ("a.txt", "x"));
        File.CreateSymbolicLink(_temp.Root + "/link.zip", real);
        Directory.CreateSymbolicLink(_temp.Root + "/folder", _temp.Outside);
        File.Copy(real, _temp.Outside + "/b.zip");
        Directory.CreateDirectory(_temp.Root + "/folder.zip");

        Assert.Equal(FileStatus.LinkInPath, (await InspectAsync(_temp.Root + "/link.zip")).Status);
        Assert.Equal(FileStatus.LinkInPath, (await InspectAsync(_temp.Root + "/folder/b.zip")).Status);
        Assert.Equal(FileStatus.OutsideRoot, (await InspectAsync(_temp.Outside + "/b.zip")).Status);
        Assert.Equal(FileStatus.OutsideRoot, (await InspectAsync(_temp.Root + "/../outside/b.zip")).Status);
        Assert.Equal(FileStatus.UnsupportedType, (await InspectAsync(_temp.Root + "/folder.zip")).Status);
        Assert.Equal(FileStatus.UnsupportedType, (await InspectAsync(_temp.Write("a.dmg"))).Status);
        Assert.Equal(FileStatus.Missing, (await InspectAsync(_temp.Root + "/none.zip")).Status);

        TempFolder.Run("/bin/ln", real, _temp.Outside + "/hard");
        Assert.Equal(FileStatus.HardLinked, (await InspectAsync(real)).Status);
    }

    [Fact]
    public async Task Inspect_ReplacedFolder_IsRefused()
    {
        var path = _temp.Zip("a.zip", ("a.txt", "x"));
        Directory.Move(_temp.Root, _temp.Root + "-old");
        Directory.CreateDirectory(_temp.Root);
        File.Copy(_temp.Root + "-old/a.zip", path);

        Assert.Equal(FileStatus.RootChanged, (await InspectAsync(path)).Status);
    }

    [Theory]
    [InlineData("/Downloads", true)]
    [InlineData("/Downloads/sub", true)]
    [InlineData("", false)]
    [InlineData("/Library", false)]
    [InlineData("/library/Mail", false)]
    [InlineData("/.Trash", false)]
    [InlineData("/work/.git", false)]
    [InlineData("/Applications", false)]
    [InlineData("/work/A.app/Contents", false)]
    [InlineData("other", false)]
    public void IsSuitable_OnlyVisibleFoldersBelowHome(string relative, bool expected) =>
        Assert.Equal(expected, MacFolder.IsSuitable(MacFolder.Home + relative));

    [Fact]
    public void TryOpen_OtherVolumesAndLinks_AreRefused()
    {
        Assert.Null(MacFolder.TryOpen("/dev", out var status)); // a volume of its own
        Assert.Equal(FileStatus.UnsupportedVolume, status);
        Assert.Null(MacFolder.TryOpen("/tmp", out status)); // a link
        Assert.Equal(FileStatus.LinkInPath, status);
    }

    [Theory]
    [InlineData("../a")]
    [InlineData("/a")]
    [InlineData("a//b")]
    [InlineData("a/./b")]
    [InlineData("a\\b")]
    [InlineData("a:b")]
    [InlineData("a\0b")]
    [InlineData("a/")]
    public void EntryPath_UnsafeNames_AreRefused(string name) => Assert.False(ArchiveEntryPath.TryNormalize(name, out _));

    [Fact]
    public void EntryPath_KoreanForms_AreTheSame()
    {
        Assert.True(ArchiveEntryPath.TryNormalize("폴더/정말?.txt".Normalize(NormalizationForm.FormD), out var path));
        Assert.Equal("폴더/정말?.txt", path);
    }

    [Fact]
    public async Task Listing_FinderZip_HasContentAndLinksWithoutMetadata()
    {
        var source = _temp.Outside + "/src";
        Directory.CreateDirectory(source + "/묶음");
        File.WriteAllText(source + "/묶음/나.txt", "x");
        File.WriteAllText(source + "/.DS_Store", "view");
        File.CreateSymbolicLink(source + "/link", "묶음/나.txt");
        TempFolder.Run("/usr/bin/xattr", "-w", "com.example.a", "1", source + "/묶음/나.txt");
        TempFolder.Run("/usr/bin/ditto", "-c", "-k", "--sequesterRsrc", source, _temp.Root + "/a.zip");

        var contents = await new MacArchiveReader(_temp.Scope).TryReadAsync(_temp.Root + "/a.zip", default);

        Assert.Equal(ListingStatus.Complete, contents!.Listing.Status);
        Assert.Equal(["link", "묶음/나.txt"], contents.Listing.Files.Select(f => f.Path.Normalize()).Order(StringComparer.Ordinal));
        Assert.Equal(Encoding.UTF8.GetByteCount("묶음/나.txt"), contents.Listing.Files.Single(f => f.Path == "link").Size);
    }

    [Theory]
    [InlineData("__MACOSX/._a", true)]
    [InlineData("__MACOSX/b/._a", true)]
    [InlineData("b/.DS_Store", true)]
    [InlineData("__MACOSX/a.exe", false)]
    [InlineData("._a", false)]
    [InlineData("b/__MACOSX/._a", false)]
    public void Metadata_OnlyWhatTheFinderWrites(string name, bool expected) =>
        Assert.Equal(expected, MacArchiveReader.IsMacMetadata(name));

    [Fact]
    public async Task Listing_ResourceFork_CannotBeVerified()
    {
        var file = _temp.Outside + "/font";
        File.WriteAllText(file, "");
        File.WriteAllText(file + "/..namedfork/rsrc", "all of the content");
        TempFolder.Run("/usr/bin/ditto", "-c", "-k", "--sequesterRsrc", file, _temp.Root + "/a.zip");
        _temp.Zip("b.zip", ("a.txt", "x"), ("__MACOSX/._a.txt", "something else"));
        var reader = new MacArchiveReader(_temp.Scope);

        Assert.Equal(ListingStatus.Unreadable, (await reader.TryReadAsync(_temp.Root + "/a.zip", default))!.Listing.Status);
        Assert.Equal(ListingStatus.Unreadable, (await reader.TryReadAsync(_temp.Root + "/b.zip", default))!.Listing.Status);
    }

    [Fact]
    public void OtherVolume_IsNotInScope()
    {
        // A disk mounted in a watched folder has another volume number than the folder.
        Assert.True(_temp.Scope.IsOnVolume(Native.Read(_temp.Root)));
        Assert.False(_temp.Scope.IsOnVolume(Native.Read("/dev")));
    }

    [Fact]
    public async Task Inspect_InsideAnApp_IsRefused()
    {
        _temp.Zip("a.zip", ("a.txt", "x"));
        Directory.CreateDirectory(_temp.Root + "/A.app");
        File.Move(_temp.Root + "/a.zip", _temp.Root + "/A.app/a.zip");
        Assert.Equal(FileStatus.OutsideRoot, (await InspectAsync(_temp.Root + "/A.app/a.zip")).Status);
    }

    [Fact]
    public async Task Listing_OldKoreanNames_AreNotAnError()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        _temp.Zip("a.zip", Encoding.GetEncoding(949), ("한글.txt", "x"));

        var contents = await new MacArchiveReader(_temp.Scope).TryReadAsync(_temp.Root + "/a.zip", default);

        Assert.Equal(ListingStatus.Complete, contents!.Listing.Status);
    }

    [Fact]
    public async Task Output_LinksAreComparedButNeverFollowed()
    {
        File.WriteAllText(_temp.Outside + "/secret", "12345");
        File.CreateSymbolicLink(_temp.Root + "/out", _temp.Outside + "/secret");
        Directory.CreateSymbolicLink(_temp.Root + "/dir", _temp.Outside);
        var clock = new Core.Tests.Fakes.OffsetClock { Offset = TimeSpan.FromMinutes(1) };
        var reader = new MacOutputReader(_temp.Scope, clock);
        var target = _temp.Outside + "/secret";

        // Five bytes is the size of the target file, not of the link.
        Assert.Equal(OutputStatus.Incomplete, reader.Check(_temp.Root, new Dictionary<string, long> { ["out"] = 5 }));
        Assert.Equal(OutputStatus.OutOfScope, reader.Check(_temp.Root, new Dictionary<string, long> { ["dir/secret"] = 5 }));

        var output = await reader.ReadAsync(
            _temp.Root, new Dictionary<string, long> { ["out"] = target.Length }, DateTimeOffset.UtcNow.AddMinutes(-1), default);
        Assert.Equal(OutputStatus.Complete, output.Status);
        Assert.Equal(AfterClean.Windows.Archives.Crc32.Compute(Encoding.UTF8.GetBytes(target)), output.Files.Single().Crc32);
        Assert.True(output.Files.Single().IsLink);
    }

    [Fact]
    public async Task Output_OldFileWhoseStateCouldNotBeRead_IsNotNew()
    {
        var path = _temp.Write("out/a.txt", "x");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddYears(1)); // from the archive, says nothing
        var reader = new MacOutputReader(_temp.Scope, new Core.Tests.Fakes.OffsetClock { Offset = TimeSpan.FromMinutes(1) });
        var expected = new Dictionary<string, long> { ["a.txt"] = 1 };
        var since = DateTimeOffset.UtcNow.AddSeconds(1);

        File.SetUnixFileMode(_temp.Root + "/out", UnixFileMode.UserRead);
        Assert.Empty(reader.FindExisting(_temp.Root + "/out", expected, since));
        File.SetUnixFileMode(_temp.Root + "/out", UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Assert.Single(reader.FindExisting(_temp.Root + "/out", expected, since));
        Assert.False((await reader.ReadAsync(_temp.Root + "/out", expected, since, default)).Files.Single().CreatedInSession);
    }

    private sealed class FakeTrash(Func<string, bool> move) : ITrash
    {
        public int Calls { get; private set; }

        public bool TryMove(string path)
        {
            Calls++;
            return move(path);
        }
    }

    private async Task<(RecycleResult Result, int Calls)> MoveAsync(
        string path, Func<string, bool> move, Action? beforeMove = null, bool commit = true)
    {
        var expected = (await InspectAsync(path)).Identity!;
        beforeMove?.Invoke();
        var trash = new FakeTrash(move);
        var gateway = new TrashGateway(_temp.Scope, trash, p => p.StartsWith(_temp.Trash + "/", StringComparison.Ordinal));
        return (await gateway.RecycleAsync(path, expected, () => commit, default), trash.Calls);
    }

    [Fact]
    public async Task Trash_Moved_IsReportedOnlyIfTheFileIsThere()
    {
        var path = _temp.Zip("a.zip", ("a.txt", "x"));
        Assert.Equal((RecycleResult.Failed, 1), await MoveAsync(path, _ => false));
        Assert.True(File.Exists(path));
        Assert.Equal((RecycleResult.Unknown, 1), await MoveAsync(path, _ => true)); // claimed, but still here

        Assert.Equal((RecycleResult.Recycled, 1), await MoveAsync(path, p => { File.Move(p, _temp.Trash + "/a.zip"); return true; }));
        Assert.True(File.Exists(_temp.Trash + "/a.zip"));
    }

    [Fact]
    public async Task Trash_MovedElsewhereOrDeleted_IsNotASuccess()
    {
        var path = _temp.Zip("a.zip", ("a.txt", "x"));
        Assert.Equal((RecycleResult.Unknown, 1), await MoveAsync(path, p => { File.Move(p, _temp.Outside + "/a.zip"); return true; }));
        path = _temp.Zip("b.zip", ("a.txt", "x"));
        Assert.NotEqual(RecycleResult.Recycled, (await MoveAsync(path, p => { File.Delete(p); return true; })).Result);
    }

    [Fact]
    public async Task Trash_ChangedOrNotCommitted_NeverCallsMacOS()
    {
        var path = _temp.Zip("a.zip", ("a.txt", "x"));
        Assert.Equal((RecycleResult.NotCommitted, 0), await MoveAsync(path, _ => true, commit: false));

        var time = File.GetLastWriteTimeUtc(path);
        Assert.Equal((RecycleResult.IdentityMismatch, 0), await MoveAsync(path, _ => true, () =>
        {
            // The same size and time, and the same file.
            using (var file = File.OpenWrite(path))
            {
                file.WriteByte(1);
            }

            File.SetLastWriteTimeUtc(path, time);
        }));
        Assert.True(File.Exists(path));
    }

    [Theory]
    [InlineData("/.Trash/a.zip", true)]
    [InlineData("/Library/Mobile Documents/com~apple~CloudDocs/.Trash/a.zip", true)]
    [InlineData("/Downloads/a.zip", false)]
    [InlineData("/Downloads/.Trash/a.zip", false)]
    public void Trash_RealPlaces(string path, bool expected) => Assert.Equal(expected, TrashGateway.IsInTrash(MacFolder.Home + path));
}

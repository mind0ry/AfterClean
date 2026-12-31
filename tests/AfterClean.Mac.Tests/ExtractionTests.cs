using System.Text;
using AfterClean.Core.Approval;
using AfterClean.Core.Candidates;
using AfterClean.Core.Evidence;
using AfterClean.Core.Storage;
using AfterClean.Core.Tests.Fakes;
using AfterClean.Mac.App;
using AfterClean.Mac.Files;

namespace AfterClean.Mac.Tests;

/// <summary>The whole app without windows: real file events and real programs, but a pretended Trash.</summary>
public abstract class ExtractionTestBase : IAsyncLifetime
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(20);
    private readonly SemaphoreSlim _queued = new(0);
    private StateStore _state = null!;

    private protected TempFolder Temp { get; } = new();
    private protected FakeRecycler Recycler { get; } = new();
    private protected MacHost Host { get; private set; } = null!;

    public Task InitializeAsync()
    {
        _state = new(new(Temp.Outside + "/state.json", AppState.Empty));
        Host = new(
            [Temp.Folder], _state, new(Temp.Outside, TimeProvider.System), TimeProvider.System, _ => Recycler,
            () => _queued.Release());
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        await Host.DisposeAsync();
        Temp.Dispose();
    }

    /// <summary>Starts watching a folder in which the downloads are finished.</summary>
    private protected async Task StartAsync()
    {
        await Task.Delay(1500); // file events of the preparation
        Host.Monitor.Start();
        await Task.Delay(6000); // longer than the time by which events may be late
    }

    private protected async Task<Suggestion> WaitForCardAsync()
    {
        Assert.True(await _queued.WaitAsync(Limit), "No card. " + string.Join(", ", _state.Current.History));
        return Host.ShowNext()!;
    }

    private protected async Task AssertNoCardAsync()
    {
        Assert.False(await _queued.WaitAsync(TimeSpan.FromSeconds(9)));
        Assert.Null(Host.ShowNext());
    }

    /// <summary>As the Finder does it: extracts elsewhere, then moves the result as a whole.</summary>
    private protected void ExtractLikeFinder(string zip, string folderName, Action<string>? change = null)
    {
        TempFolder.Run("/usr/bin/ditto", "-x", "-k", zip, Temp.Outside + "/work");
        TempFolder.Run("/usr/bin/xattr", "-w", "com.apple.lastuseddate#PS", "x", zip);
        change?.Invoke(Temp.Outside + "/work");
        Directory.Move(Temp.Outside + "/work", Temp.Root + "/" + folderName);
    }

    private protected string FinderZip(string name)
    {
        var source = Temp.Outside + "/src";
        Directory.CreateDirectory(source + "/묶음/App.app");
        File.WriteAllText(source + "/묶음/나.txt", "내용");
        File.WriteAllText(source + "/묶음/App.app/main", "program");
        File.CreateSymbolicLink(source + "/묶음/App.app/current", "main");
        File.WriteAllText(source + "/readme.txt", "hello");
        TempFolder.Run("/usr/bin/xattr", "-w", "com.example.a", "1", source + "/readme.txt");
        TempFolder.Run("/usr/bin/ditto", "-c", "-k", "--sequesterRsrc", source, Temp.Root + "/" + name);
        return Temp.Root + "/" + name;
    }
}

public sealed class FinderExtractionTests : ExtractionTestBase
{
    [Fact]
    public async Task Finder_FirstAndNumberedFolder_AskAndMoveAfterTheClick()
    {
        var zip = FinderZip("자료.zip");
        await StartAsync();

        ExtractLikeFinder(zip, "자료");
        var card = await WaitForCardAsync();
        Assert.Equal((zip, Temp.Root + "/자료"), (card.Path, card.Destination));
        Assert.Equal(0, Recycler.Calls);
        Assert.True(Host.Coordinator.Keep(card.Token));
        Assert.Equal(0, Recycler.Calls);

        await Task.Delay(SuggestionCoordinator.RememberFor + TimeSpan.FromSeconds(1));
        ExtractLikeFinder(zip, "자료 2");
        card = await WaitForCardAsync();
        Assert.Equal(Temp.Root + "/자료 2", card.Destination);
        var result = await Host.ApproveAsync(card.Token, default);
        Assert.Equal(CandidateState.Recycled, result.State);
        Assert.Equal((1, zip), (Recycler.Calls, Recycler.LastPath));
    }
}

public sealed class UnzipExtractionTests : ExtractionTestBase
{
    [Fact]
    public async Task Unzip_InPlace_AsksButKeepsIfAnExtractedFileIsGone()
    {
        var zip = FinderZip("a.zip");
        await StartAsync();

        TempFolder.Run("/usr/bin/unzip", "-q", zip, "-d", Temp.Root + "/out");
        var card = await WaitForCardAsync();
        Assert.Equal(Temp.Root + "/out", card.Destination);

        File.Delete(Temp.Root + "/out/readme.txt");
        var result = await Host.ApproveAsync(card.Token, default);
        Assert.NotEqual(CandidateState.Recycled, result.State);
        Assert.Equal(0, Recycler.Calls);
    }
}

public sealed class PartialExtractionTests : ExtractionTestBase
{
    [Fact]
    public async Task Partial_NoCard()
    {
        var zip = Temp.Zip("a.zip", ("a.txt", "one"), ("b.txt", "two"));
        await StartAsync();
        TempFolder.Run("/usr/bin/unzip", "-q", zip, "a.txt", "-d", Temp.Root + "/a");
        await AssertNoCardAsync();
    }
}

public sealed class DifferentContentTests : ExtractionTestBase
{
    [Fact]
    public async Task SameNamesAndSizesButOtherContent_NoCard()
    {
        Temp.Zip("a.zip", ("a.txt", "one"), ("b.txt", "two"));
        await StartAsync();
        Temp.Write("a/a.txt", "one");
        Temp.Write("a/b.txt", "TWO");
        await AssertNoCardAsync();
    }
}

public sealed class CopiedArchiveTests : ExtractionTestBase
{
    [Fact]
    public async Task TwoCopies_NoCard()
    {
        var zip = Temp.Zip("a.zip", ("a.txt", "one"), ("b.txt", "two"));
        File.Copy(zip, Temp.Root + "/copy.zip");
        await StartAsync();
        TempFolder.Run("/usr/bin/unzip", "-q", zip, "-d", Temp.Root + "/a");
        await AssertNoCardAsync();
    }
}

public sealed class ExtractedOutsideTests : ExtractionTestBase
{
    [Fact]
    public async Task OutsideTheWatchedFolder_NoCard()
    {
        var zip = Temp.Zip("a.zip", ("a.txt", "one"));
        await StartAsync();
        TempFolder.Run("/usr/bin/unzip", "-q", zip, "-d", Temp.Outside + "/a");
        await AssertNoCardAsync();
    }
}

public sealed class PausedTests : ExtractionTestBase
{
    [Fact]
    public async Task Paused_NoCardEvenAfterResume()
    {
        var zip = Temp.Zip("a.zip", ("a.txt", "one"));
        await StartAsync();
        Host.Monitor.Pause();
        TempFolder.Run("/usr/bin/unzip", "-q", zip, "-d", Temp.Root + "/a");
        await Task.Delay(1500);
        Host.Monitor.Resume();
        await AssertNoCardAsync();
    }
}

public sealed class AttributeChangeTests : ExtractionTestBase
{
    [Fact]
    public async Task ExtractedBefore_OnlyAttributesChangedNow_NoCard()
    {
        var zip = Temp.Zip("a.zip", ("a.txt", "one"));
        TempFolder.Run("/usr/bin/unzip", "-q", zip, "-d", Temp.Root + "/a");
        await StartAsync();
        TempFolder.Run("/usr/bin/xattr", "-w", "com.example.a", "1", Temp.Root + "/a/a.txt");
        TempFolder.Run("/bin/mv", Temp.Root + "/a", Temp.Root + "/a 2"); // certainly causes an event
        await AssertNoCardAsync();
    }
}

public sealed class ClosedFolderTests : ExtractionTestBase
{
    [Fact]
    public async Task FolderClosedWhileExtracting_StillAsks()
    {
        var zip = Temp.Zip("a.zip", ("a.txt", "one"), ("b.txt", "two"));
        await StartAsync();
        var folder = Directory.CreateDirectory(Temp.Root + "/a").FullName;
        File.SetUnixFileMode(folder, UnixFileMode.UserRead); // as Archive Utility does
        await Task.Delay(1500);
        File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        TempFolder.Run("/usr/bin/unzip", "-q", zip, "-d", folder);
        Assert.Equal(folder, (await WaitForCardAsync()).Destination);
    }
}

/// <summary>The Finder numbers the only top item of an archive if its name is taken.</summary>
public sealed class ExtractAgainTests : ExtractionTestBase
{
    [Fact]
    public async Task KeptThenExtractedAgainAtOnce_AsksForEachPlace()
    {
        var zip = Temp.Zip("a.zip", ("자료/a.txt", "one"), ("자료/b/c.txt", "two"));
        await StartAsync();
        TempFolder.Run("/usr/bin/ditto", "-x", "-k", zip, Temp.Root);
        var card = await WaitForCardAsync();
        Assert.Equal(Temp.Root, card.Destination);
        Assert.True(Host.Coordinator.Keep(card.Token));

        ExtractNumbered(zip, "자료 2");
        card = await WaitForCardAsync();
        Assert.Equal(Temp.Root + "/자료 2", card.Destination);
        Assert.True(Host.Coordinator.Keep(card.Token));

        TempFolder.Run("/usr/bin/ditto", "-x", "-k", zip, Temp.Root + "/다른 곳/깊은 곳");
        card = await WaitForCardAsync();
        Assert.Equal(Temp.Root + "/다른 곳/깊은 곳", card.Destination);
        Assert.Equal(CandidateState.Recycled, (await Host.ApproveAsync(card.Token, default)).State);
    }

    private void ExtractNumbered(string zip, string name)
    {
        TempFolder.Run("/usr/bin/ditto", "-x", "-k", zip, Temp.Outside + "/work");
        Directory.Move(Temp.Outside + "/work/자료", Temp.Root + "/" + name);
    }
}

public sealed class MovedResultTests : ExtractionTestBase
{
    [Fact]
    public async Task ResultMovedAfterKeep_DoesNotAskAgain()
    {
        var zip = Temp.Zip("a.zip", ("자료/a.txt", "one"));
        await StartAsync();
        TempFolder.Run("/usr/bin/ditto", "-x", "-k", zip, Temp.Root);
        Assert.True(Host.Coordinator.Keep((await WaitForCardAsync()).Token));
        Directory.CreateDirectory(Temp.Root + "/보관");
        Directory.Move(Temp.Root + "/자료", Temp.Root + "/보관/자료");
        await AssertNoCardAsync();
    }
}

public sealed class MovedFileTests : ExtractionTestBase
{
    [Fact]
    public async Task SingleFileMovedAfterKeep_DoesNotAskAgain()
    {
        var zip = Temp.Zip("a.zip", ("a.txt", "one"));
        await StartAsync();
        TempFolder.Run("/usr/bin/ditto", "-x", "-k", zip, Temp.Root);
        Assert.True(Host.Coordinator.Keep((await WaitForCardAsync()).Token));
        Directory.CreateDirectory(Temp.Root + "/보관");
        File.Move(Temp.Root + "/a.txt", Temp.Root + "/보관/a.txt");
        await AssertNoCardAsync();
    }
}

public sealed class UnrelatedFileTests : ExtractionTestBase
{
    [Fact]
    public async Task OwnFileInAnOlderNumberedFolder_DoesNotBlockTheMove()
    {
        var zip = Temp.Zip("a.zip", ("자료/a.txt", "one"));
        Temp.Write("자료 2/a.txt", "one");
        await StartAsync();
        TempFolder.Run("/usr/bin/ditto", "-x", "-k", zip, Temp.Root);
        var card = await WaitForCardAsync();
        Temp.Write("자료 2/notes.txt", "mine");
        await Task.Delay(3000);
        Assert.Equal(CandidateState.Recycled, (await Host.ApproveAsync(card.Token, default)).State);
    }
}

public sealed class NumberedRivalTests : ExtractionTestBase
{
    [Fact]
    public async Task NameThatFitsTwoArchives_NoCard()
    {
        Temp.Zip("a.zip", ("자료/a.txt", "one"));
        Temp.Zip("b.zip", ("자료 2/a.txt", "one"));
        await StartAsync();
        Temp.Write("자료 2/a.txt", "one");
        await AssertNoCardAsync();
    }
}

public sealed class NumberedSingleFileTests : ExtractionTestBase
{
    [Fact]
    public async Task NumberedFile_Asks()
    {
        Temp.Zip("a.zip", ("b.txt", "two"));
        Temp.Write("b.txt", "other");
        await StartAsync();
        Temp.Write("b 2.txt", "two");
        Assert.Equal(Temp.Root + "/b 2.txt", (await WaitForCardAsync()).Destination);
    }
}

public sealed class NumberedPartialTests : ExtractionTestBase
{
    [Fact]
    public async Task NumberedFolderWithAMissingFile_NoCard()
    {
        Temp.Zip("a.zip", ("자료/a.txt", "one"), ("자료/b.txt", "two"));
        Temp.Write("자료/b.txt", "two"); // an earlier extraction must not fill the gap
        await StartAsync();
        Temp.Write("자료 2/a.txt", "one");
        await AssertNoCardAsync();
    }
}

public sealed class NumberedCopiesTests : ExtractionTestBase
{
    [Fact]
    public async Task NumberedFolderOfTwoCopies_NoCard()
    {
        var zip = Temp.Zip("a.zip", ("자료/a.txt", "one"));
        File.Copy(zip, Temp.Root + "/copy.zip");
        await StartAsync();
        Temp.Write("자료 2/a.txt", "one");
        await AssertNoCardAsync();
    }
}

public sealed class LinkAsFileTests : ExtractionTestBase
{
    [Fact]
    public async Task LinkExtractedAsATextFile_NoCard()
    {
        var zip = FinderZip("a.zip");
        await StartAsync();
        ExtractLikeFinder(zip, "a", work =>
        {
            File.Delete(work + "/묶음/App.app/current");
            File.WriteAllText(work + "/묶음/App.app/current", "main");
        });
        await AssertNoCardAsync();
    }
}

public sealed class MissingFolderTests : ExtractionTestBase
{
    [Fact]
    public async Task ReplacedFolder_IsReportedAsDown()
    {
        Host.Monitor.Start();
        Directory.Move(Temp.Root, Temp.Root + "-moved");
        Directory.CreateDirectory(Temp.Root);
        for (var i = 0; i < 30 && !Host.Monitor.IsDown; i++)
        {
            await Task.Delay(500);
        }

        Assert.True(Host.Monitor.IsDown);
    }
}

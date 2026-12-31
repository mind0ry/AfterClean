using AfterClean.Core.Archives;
using AfterClean.Core.Candidates;
using AfterClean.Core.Tests.Windows;
using AfterClean.Mac.Archives;
using AfterClean.Windows.Archives;

namespace AfterClean.Mac.Tests;

public sealed class RarAndSevenZipListingTests : IDisposable
{
    private readonly TempFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    [Theory]
    [InlineData("rar")]
    [InlineData("7z")]
    public async Task Listing_HasEveryFileWithSizeAndChecksum(string type)
    {
        var listing = await List(Create(_temp, type));

        Assert.Equal(ListingStatus.Complete, listing.Status);
        Assert.Equal(
            ArchiveFixtures.Files.Select(f => f.Name).Order(StringComparer.Ordinal),
            listing.Files.Select(f => f.Path).Order(StringComparer.Ordinal));
        Assert.All(listing.Files, f => Assert.True(f is { Size: not null, Crc32: not null, IsLink: false }));
    }

    [Theory]
    [InlineData("rar")]
    [InlineData("7z")]
    public async Task DamagedArchive_IsRefused(string type)
    {
        var path = Create(_temp, type);
        var bytes = File.ReadAllBytes(path);
        File.WriteAllBytes(path, bytes[..(bytes.Length / 2)]);
        Assert.NotEqual(ListingStatus.Complete, (await List(path)).Status);
        Assert.Equal(ListingStatus.Unreadable, (await List(_temp.Write("bad." + type))).Status);
    }

    [Theory]
    [InlineData(false, 0, 0)] // no checksums
    [InlineData(true, 1, 0)] // one of several volumes
    [InlineData(true, 0, 0x10)] // last file goes on in the next volume
    public async Task UnsuitableRar_IsRefused(bool withChecksums, ulong archiveFlags, ulong lastFileFlags)
    {
        var path = _temp.Root + "/a.part1.rar";
        File.WriteAllBytes(path, ArchiveFixtures.CreateRar(withChecksums, archiveFlags, lastFileFlags));
        Assert.NotEqual(ListingStatus.Complete, (await List(path)).Status);
    }

    [Theory]
    [InlineData(4)]
    [InlineData(5)]
    public async Task RarCutOrDamagedAnywhere_NeverListsLess(int version)
    {
        var path = _temp.Root + "/a.rar";
        var whole = version == 4 ? ArchiveFixtures.CreateRar4() : ArchiveFixtures.CreateRar();
        File.WriteAllBytes(path, whole);
        var expected = await List(path);
        Assert.Equal(ListingStatus.Complete, expected.Status);
        Assert.Equal(ArchiveFixtures.Files.Length, expected.Files.Count);
        for (var i = 0; i < whole.Length; i++)
        {
            File.WriteAllBytes(path, whole[..i]);
            Assert.NotEqual(ListingStatus.Complete, (await List(path)).Status);

            // Damage of the content itself is found when the extracted files are compared.
            var damaged = (byte[])whole.Clone();
            damaged[i] ^= 0xFF;
            File.WriteAllBytes(path, damaged);
            var listing = await List(path);
            Assert.True(listing.Status != ListingStatus.Complete || listing.Files.SequenceEqual(expected.Files), $"byte {i}");
        }
    }

    [Theory]
    [InlineData("STM", false)]
    [InlineData("CMT", true)]
    public async Task RarWithStreams_IsRefused(string service, bool accepted)
    {
        var path = _temp.Root + "/a.rar";
        foreach (var rar in new[] { ArchiveFixtures.CreateRar4(service), ArchiveFixtures.CreateRar(service: service) })
        {
            File.WriteAllBytes(path, rar);
            Assert.Equal(accepted, (await List(path)).Status == ListingStatus.Complete);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(300)]
    public async Task SevenZipWithLink_IsRefused(int files)
    {
        for (var i = 0; i < files; i++)
        {
            _temp.Write($"in/file{i}", "a" + i);
        }

        Assert.Equal(files, (await List(Pack())).Files.Count);
        File.CreateSymbolicLink(_temp.Root + "/in/link", "file0");
        Assert.Equal(ListingStatus.ContainsLinks, (await List(Pack())).Status);
    }

    [Theory]
    [InlineData("rar")]
    [InlineData("7z")]
    public async Task EncryptedArchive_IsRecognized(string type)
    {
        var path = _temp.Root + "/secret." + type;
        File.WriteAllBytes(path, ArchiveFixtures.CreateEncrypted(type));
        Assert.Equal(ListingStatus.Encrypted, (await List(path)).Status);
    }

    [Theory]
    [InlineData(0x81A48020, ListingStatus.Complete)]
    [InlineData(0xA1FF8020, ListingStatus.ContainsLinks)]
    [InlineData(0xA1FF0020, ListingStatus.ContainsLinks)] // without the mark that says "Unix"
    public void SevenZipHeader_WithDecoyBeforeTheAttributes(uint attributes, ListingStatus expected)
    {
        byte[] header = [0x01, .. Property(0x81A48020), 0, .. Property(attributes), 0, 0];
        Assert.Equal(expected, RarAndSevenZip.CheckSevenZipTypes(SevenZip(header), [0x20]));

        static byte[] Property(uint value) => [0x15, 6, 1, 0, .. BitConverter.GetBytes(value)];
    }

    [Fact]
    public void SevenZipHeader_FullOfDecoys_IsRefusedSoon()
    {
        const int entries = 20_000;
        var known = Enumerable.Repeat<int?>(0x20, entries).ToArray();
        byte[] start = [0x15, 0xC1, 0x82, 0x38, 1, 0, 0x20, 0]; // 80,002 bytes
        foreach (var pattern in new byte[][] { [1, 0, 0x20, 0], start })
        {
            var header = new byte[16 * 1024 * 1024];
            for (var i = 0; i < header.Length; i++)
            {
                header[i] = pattern[i % pattern.Length];
            }

            header[0] = 1;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            Assert.Equal(ListingStatus.Unreadable, RarAndSevenZip.CheckSevenZipTypes(SevenZip(header), known));
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), watch.Elapsed.ToString());
        }
    }

    private static MemoryStream SevenZip(byte[] header) => new(
    [
        0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C, 0, 4, .. new byte[4], .. new byte[8],
        .. BitConverter.GetBytes((long)header.Length), .. new byte[4], .. header,
    ]);

    [Fact]
    public async Task FolderViews_AreLeftOut_ButOtherHiddenFilesAreNot()
    {
        _temp.Write("in/a.txt");
        _temp.Write("in/.DS_Store");
        _temp.Write("in/.hidden");
        Assert.Equal(["in/.hidden", "in/a.txt"], (await List(Pack())).Files.Select(f => f.Path).Order(StringComparer.Ordinal));
    }

    internal static string Create(TempFolder temp, string type)
    {
        var path = temp.Root + "/자료." + type;
        if (type == "rar")
        {
            File.WriteAllBytes(path, ArchiveFixtures.CreateRar());
        }
        else
        {
            ArchiveFixtures.CreateSevenZip(path, Directory.CreateDirectory(temp.Outside + "/in").FullName);
        }

        return path;
    }

    private string Pack()
    {
        TempFolder.Run("/usr/bin/tar", "--format", "7zip", "-cf", _temp.Root + "/a.7z", "-C", _temp.Root, "in");
        return _temp.Root + "/a.7z";
    }

    private async Task<ArchiveListing> List(string path) =>
        (await new MacArchiveReader(_temp.Scope).TryReadAsync(path, default))!.Listing;
}

/// <summary>Extracted by the tar tool of macOS, which reads both formats.</summary>
public abstract class OtherFormatTestBase : ExtractionTestBase
{
    private protected async Task AsksAgainAndMovesAfterTheClickAsync(string type)
    {
        var archive = RarAndSevenZipListingTests.Create(Temp, type);
        await StartAsync();

        TempFolder.Run("/usr/bin/tar", "-xf", archive, "-C", Directory.CreateDirectory(Temp.Root + "/자료").FullName);
        var card = await WaitForCardAsync();
        Assert.Equal((archive, Temp.Root + "/자료"), (card.Path, card.Destination));
        Assert.True(Host.Coordinator.Keep(card.Token));
        Assert.Equal(0, Recycler.Calls);

        TempFolder.Run("/usr/bin/tar", "-xf", archive, "-C", Directory.CreateDirectory(Temp.Root + "/자료 2").FullName);
        card = await WaitForCardAsync();
        Assert.Equal(Temp.Root + "/자료 2", card.Destination);
        Assert.Equal(CandidateState.Recycled, (await Host.ApproveAsync(card.Token, default)).State);
        Assert.Equal((1, archive), (Recycler.Calls, Recycler.LastPath));
    }

    private protected async Task PartialGivesNoCardAsync(string type)
    {
        var archive = RarAndSevenZipListingTests.Create(Temp, type);
        await StartAsync();
        TempFolder.Run("/usr/bin/tar", "-xf", archive, "-C", Temp.Root, "b.txt", "empty.txt");
        await AssertNoCardAsync();
        Assert.True(File.Exists(archive));
    }
}

public sealed class RarExtractionTests : OtherFormatTestBase
{
    [Fact]
    public Task Rar_AsksAgainAndMovesAfterTheClick() => AsksAgainAndMovesAfterTheClickAsync("rar");
}

public sealed class SevenZipExtractionTests : OtherFormatTestBase
{
    [Fact]
    public Task SevenZip_AsksAgainAndMovesAfterTheClick() => AsksAgainAndMovesAfterTheClickAsync("7z");
}

public sealed class PartialRarTests : OtherFormatTestBase
{
    [Fact]
    public Task PartialRar_NoCard() => PartialGivesNoCardAsync("rar");
}

public sealed class PartialSevenZipTests : OtherFormatTestBase
{
    [Fact]
    public Task PartialSevenZip_NoCard() => PartialGivesNoCardAsync("7z");
}

public sealed class LinkInSevenZipTests : OtherFormatTestBase
{
    [Fact]
    public async Task LinkInSevenZip_NoCard()
    {
        var source = Directory.CreateDirectory(Temp.Outside + "/src").FullName;
        File.WriteAllText(source + "/a.txt", "one");
        File.CreateSymbolicLink(source + "/link", "a.txt");
        TempFolder.Run("/usr/bin/tar", "--format", "7zip", "-cf", Temp.Root + "/a.7z", "-C", source, "a.txt", "link");
        await StartAsync();
        TempFolder.Run("/usr/bin/tar", "-xf", Temp.Root + "/a.7z", "-C", Temp.Root);
        Assert.NotNull(new FileInfo(Temp.Root + "/link").LinkTarget);
        await AssertNoCardAsync();
    }
}

using System.IO.Compression;
using System.Text;
using AfterClean.Core.Approval;
using AfterClean.Core.Archives;
using AfterClean.Core.Candidates;
using AfterClean.Core.Evidence;
using AfterClean.Core.Observation;
using AfterClean.Core.Tests.Fakes;
using AfterClean.Windows.Archives;
using AfterClean.Windows.Files;

namespace AfterClean.Core.Tests.Windows;

public sealed class ArchiveAdapterTests : IDisposable
{
    private readonly TempDownloads _temp = new();
    private readonly OffsetClock _clock = new();
    private readonly ArchiveReader _reader;

    public ArchiveAdapterTests() => _reader = new(_temp.Root);

    public void Dispose() => _temp.Dispose();

    private string Create(string type)
    {
        var path = _temp.PathOf("sample." + type);
        switch (type)
        {
            case "zip":
                ArchiveFixtures.CreateZip(path);
                break;
            case "7z":
                ArchiveFixtures.CreateSevenZip(path, Directory.CreateDirectory(Path.Combine(_temp.Outside, "w")).FullName);
                break;
            default:
                File.WriteAllBytes(path, ArchiveFixtures.CreateRar());
                break;
        }

        return path;
    }

    private async Task<ArchiveListing> List(string path) => (await _reader.TryReadAsync(path, default))!.Listing;

    [Fact]
    public void Checksum_matches_the_standard_test_value()
    {
        Assert.Equal(0xCBF43926u, Crc32.Compute("123456789"u8));
        Assert.Equal(0u, Crc32.Compute([]));
        var split = new Crc32();
        split.Append("123"u8);
        split.Append("456789"u8);
        Assert.Equal(0xCBF43926u, split.Value);
    }

    [Theory]
    [InlineData("zip")]
    [InlineData("rar")]
    [InlineData("7z")]
    public async Task Z01_listing_has_every_file_with_size_and_checksum(string type)
    {
        var listing = await List(Create(type));

        Assert.Equal(ListingStatus.Complete, listing.Status);
        Assert.Equal(
            ArchiveFixtures.Files.Select(f => (f.Name, Encoding.UTF8.GetBytes(f.Content)))
                .Select(f => new ArchiveEntry(f.Name, f.Item2.Length, Crc32.Compute(f.Item2)))
                .OrderBy(e => e.Path),
            listing.Files.Select(e => e with { Path = e.Path.Replace('\\', '/') }).OrderBy(e => e.Path));
    }

    [Theory]
    [InlineData("zip")]
    [InlineData("rar")]
    [InlineData("7z")]
    public async Task Z03_truncated_archive_has_no_complete_listing(string type)
    {
        var path = Create(type);
        using (var file = File.OpenWrite(path))
        {
            file.SetLength(file.Length - 30);
        }

        Assert.NotEqual(ListingStatus.Complete, (await List(path)).Status);
    }

    [Theory]
    [InlineData(4)]
    [InlineData(5)]
    public async Task Z03_rar_cut_or_damaged_anywhere_never_lists_less(int version)
    {
        var path = _temp.PathOf("a.rar");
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
    public async Task Z03_rar_with_streams_is_refused(string service, bool accepted)
    {
        var path = _temp.PathOf("a.rar");
        foreach (var rar in new[] { ArchiveFixtures.CreateRar4(service), ArchiveFixtures.CreateRar(service: service) })
        {
            File.WriteAllBytes(path, rar);
            Assert.Equal(accepted, (await List(path)).Status == ListingStatus.Complete);
        }
    }

    [Theory]
    [InlineData("zip")]
    [InlineData("rar")]
    [InlineData("7z")]
    public async Task Z03_file_that_is_not_an_archive_is_unreadable(string type) =>
        Assert.Equal(ListingStatus.Unreadable, (await List(_temp.Write("bad." + type))).Status);

    [Fact]
    public async Task Z03_rar_without_checksums_is_refused()
    {
        var path = _temp.PathOf("a.rar");
        File.WriteAllBytes(path, ArchiveFixtures.CreateRar(withChecksums: false));

        Assert.Equal(ListingStatus.Unreadable, (await List(path)).Status);
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(0, 0x10)]
    public async Task Z03_multi_volume_rar_is_refused(ulong archiveFlags, ulong lastFileFlags)
    {
        var path = _temp.PathOf("a.part1.rar");
        File.WriteAllBytes(path, ArchiveFixtures.CreateRar(true, archiveFlags, lastFileFlags));

        Assert.NotEqual(ListingStatus.Complete, (await List(path)).Status);
    }

    [Fact]
    public async Task Z03_split_zip_is_refused()
    {
        var path = Create("zip");
        var bytes = File.ReadAllBytes(path);
        var end = bytes.AsSpan().LastIndexOf("PK\x05\x06"u8);
        bytes[end + 4] = bytes[end + 6] = 1;
        File.WriteAllBytes(path, bytes);
        Assert.Equal(ListingStatus.MultiVolume, (await List(path)).Status);

        File.Delete(path);
        Create("zip");
        _temp.Write("sample.z01");
        Assert.Equal(ListingStatus.MultiVolume, (await List(path)).Status);
    }

    [Fact]
    public async Task Z03_zip_with_too_many_entries_is_refused_from_its_end_record()
    {
        var path = _temp.PathOf("many.zip");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            for (var i = 0; i <= HeaderLimits.MaxEntries; i++)
            {
                zip.CreateEntry($"d{i}/");
            }
        }

        using var stream = File.OpenRead(path);
        Assert.Equal(ListingStatus.TooLarge, HeaderLimits.CheckZip(stream));
        Assert.Equal(ListingStatus.TooLarge, (await List(path)).Status);
    }

    [Theory]
    [InlineData(12, ListingStatus.TooLarge)] // directory size
    [InlineData(16, ListingStatus.Unreadable)] // directory offset
    public async Task Z03_zip_that_misstates_its_directory_is_refused(int field, ListingStatus expected)
    {
        var path = Create("zip");
        var bytes = File.ReadAllBytes(path);
        bytes[bytes.AsSpan().LastIndexOf("PK\x05\x06"u8) + field + 3] = 0x7F;
        File.WriteAllBytes(path, bytes);

        Assert.Equal(expected, (await List(path)).Status);
    }

    [Fact]
    public void Z01_zip64_end_record_is_understood()
    {
        byte[] Record(uint disk, ulong entries, byte plain = 0xFF) =>
        [
            .. "PK\x06\x06"u8, .. BitConverter.GetBytes(44UL), 45, 0, 45, 0,
            .. BitConverter.GetBytes(disk), .. BitConverter.GetBytes(disk),
            .. BitConverter.GetBytes(entries), .. BitConverter.GetBytes(entries), .. new byte[16],
            .. "PK\x06\x07"u8, .. new byte[12], 1, 0, 0, 0,
            .. "PK\x05\x06"u8, .. new byte[4], .. Enumerable.Repeat(plain, 12), 0, 0,
        ];

        Assert.Equal(ListingStatus.Complete, HeaderLimits.CheckZip(new MemoryStream(Record(0, 5))));
        Assert.Equal(ListingStatus.TooLarge, HeaderLimits.CheckZip(new MemoryStream(Record(0, 5_000_000_000))));
        Assert.Equal(ListingStatus.Unreadable, HeaderLimits.CheckZip(new MemoryStream(Record(0, 5, plain: 1))));
        Assert.Equal(ListingStatus.MultiVolume, HeaderLimits.CheckZip(new MemoryStream(Record(1, 5))));
    }

    [Theory]
    [InlineData(100, 1, ListingStatus.Complete)]
    [InlineData(0x7FFFFFFF, 1, ListingStatus.TooLarge)]
    [InlineData(100, 0x7F, ListingStatus.TooLarge)]
    public void Z03_seven_zip_header_that_expands_too_far_is_refused(
        int unpacked, byte dictionaryTopByte, ListingStatus expected)
    {
        byte[] header =
        [
            0x17, 0x06, 0, 1, 0x09, 10, 0, 0x07, 0x0B, 1, 0, 1, 0x23, 3, 1, 1, 5, 0x5D, 0, 0, 0, dictionaryTopByte,
            0x0C, 0xF0, .. BitConverter.GetBytes(unpacked), 0, 0,
        ];
        byte[] file =
        [
            0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C, 0, 4, 0, 0, 0, 0,
            .. BitConverter.GetBytes(0UL), .. BitConverter.GetBytes((ulong)header.Length), 0, 0, 0, 0, .. header,
        ];

        Assert.Equal(expected, HeaderLimits.CheckSevenZip(new MemoryStream(file)));
    }

    [Fact]
    public async Task Archive_in_use_is_not_the_same_as_a_refused_one()
    {
        var path = Create("zip");
        using (new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite))
        {
            Assert.Null(await _reader.TryReadAsync(path, default));
        }

        TempDownloads.CreateHardLink(_temp.PathOf("alias.zip"), path);
        Assert.Equal(ListingStatus.Unreadable, (await List(path)).Status);
    }

    [Theory]
    [InlineData("zip")]
    [InlineData("rar")]
    [InlineData("7z")]
    public async Task Z03_encrypted_archive_is_recognized(string type)
    {
        var path = _temp.PathOf("secret." + type);
        File.WriteAllBytes(path, ArchiveFixtures.CreateEncrypted(type));

        Assert.Equal(ListingStatus.Encrypted, (await List(path)).Status);
    }

    [Fact]
    public async Task Z04_unsafe_names_in_a_real_zip_are_refused()
    {
        foreach (var name in new[] { "../evil.txt", "/evil.txt", "C:/evil.txt", "a.txt" })
        {
            var path = _temp.PathOf("names.zip");
            File.Delete(path);
            using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
            {
                zip.CreateEntry("A.TXT");
                zip.CreateEntry(name); // The last one differs only in case.
            }

            var evidence = new ExtractionEvidence(
                Guid.NewGuid(), Make.Identity(), true, true, true, true, await List(path), _temp.PathOf("out"), []);
            Assert.Equal(ReasonCode.ArchiveNotVerifiable, evidence.Evaluate().Reason);
        }
    }

    [Fact]
    public async Task Z03_zip_with_a_link_is_refused()
    {
        var path = _temp.PathOf("link.zip");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            zip.CreateEntry("link").ExternalAttributes = unchecked((int)0xA1FF0000);
        }

        Assert.Equal(ListingStatus.ContainsLinks, (await List(path)).Status);
    }

    [Theory]
    [InlineData("zip")]
    [InlineData("rar")]
    [InlineData("7z")]
    public async Task Z01_real_archive_and_files_lead_to_one_suggestion(string type)
    {
        var (detector, eligible) = await ExtractAsync(Create(type), skip: null);

        var candidate = Assert.Single(eligible);
        Assert.Equal(_temp.PathOf("sample"), candidate.Destination);
        Assert.Equal(CompletionStatus.Finished, await detector.GetStatusAsync(candidate, default));

        File.AppendAllText(_temp.PathOf("sample/b.txt"), "!");
        Assert.Equal(CompletionStatus.ResultMissing, await detector.GetStatusAsync(candidate, default));
    }

    [Fact]
    public async Task Z02_real_partial_extraction_leads_to_nothing()
    {
        var (_, eligible) = await ExtractAsync(Create("zip"), skip: "empty.txt");

        Assert.Empty(eligible);
    }

    /// <summary>Plays the part of an archiver and runs the real detector over the result.</summary>
    private async Task<(ArchiveExtractionDetector, List<Candidate>)> ExtractAsync(string archive, string? skip)
    {
        TempDownloads.SetChangeTime(archive, DateTimeOffset.UtcNow.AddHours(-1));
        var epoch = new ObservationEpoch();
        var inspector = new WindowsFileInspector(_temp.Root);
        var downloads = new DownloadTracker(_clock, inspector, inspector);
        downloads.Reconcile([archive]);
        var eligible = new List<Candidate>();
        var detector = new ArchiveExtractionDetector(
            _clock, downloads, inspector, _reader, new ExtractionOutputReader(_temp.Root, _clock), eligible.Add);

        foreach (var (name, content) in ArchiveFixtures.Files.Where(f => f.Name != skip))
        {
            detector.Handle(new(DownloadEventKind.Created, _temp.Write("sample/" + name, content), epoch.Stamp()));
        }

        await detector.RunDueAsync(default);
        for (var i = 0; i < 10; i++)
        {
            _clock.Offset += TimeSpan.FromSeconds(4);
            await detector.RunDueAsync(default);
        }

        return (detector, eligible);
    }

    [Fact]
    public async Task Z05_output_reader_reports_open_recent_missing_and_linked_files()
    {
        var sut = new ExtractionOutputReader(_temp.Root, _clock);
        var expected = new Dictionary<string, long> { [@"a\one.txt"] = 3 };
        var destination = _temp.PathOf("out");
        var since = DateTimeOffset.UtcNow.AddSeconds(-5);
        Assert.Equal(OutputStatus.Incomplete, sut.Check(destination, expected));

        var file = _temp.Write("out/a/one.txt", "abc");
        Assert.Equal(OutputStatus.Complete, sut.Check(destination, expected));
        Assert.Equal(OutputStatus.NotSettled, (await sut.ReadAsync(destination, expected, since, default)).Status);

        _clock.Offset = TimeSpan.FromSeconds(10);
        using (new FileStream(file, FileMode.Open, FileAccess.Write, FileShare.ReadWrite))
        {
            Assert.Equal(OutputStatus.NotSettled, (await sut.ReadAsync(destination, expected, since, default)).Status);
        }

        var output = await sut.ReadAsync(destination, expected, since, default);
        Assert.Equal(new ExtractedFile(@"a\one.txt", 3, Crc32.Compute("abc"u8), true), Assert.Single(output.Files));
        Assert.Equal([file], output.Snapshots.Keys);
        var late = await sut.ReadAsync(destination, expected, DateTimeOffset.UtcNow.AddMinutes(1), default);
        Assert.False(Assert.Single(late.Files).CreatedInSession);

        Directory.CreateDirectory(Path.Combine(_temp.Outside, "a"));
        File.WriteAllText(Path.Combine(_temp.Outside, "a", "one.txt"), "abc");
        TempDownloads.CreateJunction(_temp.PathOf("linked"), _temp.Outside);
        Assert.Equal(OutputStatus.OutOfScope, sut.Check(_temp.PathOf("linked"), expected));
        Assert.Equal(OutputStatus.OutOfScope, sut.Check(_temp.Outside, expected));
    }

    [Fact]
    public async Task One_busy_output_file_means_that_nothing_is_read()
    {
        var sut = new ExtractionOutputReader(_temp.Root, _clock);
        _temp.Write("out/a.txt", "abc");
        var busy = _temp.Write("out/b.txt", "abc");
        _clock.Offset = TimeSpan.FromSeconds(10);
        using var writer = new FileStream(busy, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);

        var output = await sut.ReadAsync(
            _temp.PathOf("out"), new Dictionary<string, long> { ["a.txt"] = 3, ["b.txt"] = 3 }, default, default);

        Assert.Equal((OutputStatus.NotSettled, false), (output.Status, output.ContentRead));
    }

    [Fact]
    public void Z05_files_that_are_already_there_are_found()
    {
        var sut = new ExtractionOutputReader(_temp.Root, _clock);
        _temp.Write("out/a.txt");
        var expected = new Dictionary<string, long> { ["a.txt"] = 7, ["b.txt"] = 7 };

        var (name, before) = Assert.Single(sut.FindExisting(_temp.PathOf("out"), expected, DateTimeOffset.UtcNow.AddMinutes(1)));
        Assert.Equal("a.txt", name);
        Assert.Equal(VerifiedFile.ReadPathSnapshot(_temp.PathOf("out/a.txt".Replace('/', '\\'))), before);
        Assert.Empty(sut.FindExisting(_temp.PathOf("out"), expected, DateTimeOffset.UtcNow.AddMinutes(-1)));
    }
}

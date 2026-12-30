using AfterClean.Core.Approval;
using AfterClean.Core.Archives;
using AfterClean.Core.Candidates;
using AfterClean.Core.Evidence;
using AfterClean.Core.Files;
using AfterClean.Core.Observation;
using AfterClean.Core.Tests.Fakes;

namespace AfterClean.Core.Tests.Archives;

public class ArchiveExtractionDetectorTests
{
    private const string Folder = @"C:\fake\Downloads";
    private const string Zip = Folder + @"\photos.zip";
    private const string Output = Folder + @"\photos";

    private readonly FakeClock _clock = new();
    private readonly ObservationEpoch _epoch = new();
    private readonly FakeDisk _disk;
    private readonly DownloadTracker _downloads;
    private readonly ArchiveExtractionDetector _sut;
    private readonly List<Candidate> _eligible = [];
    private readonly List<(string, ReasonCode)> _undecided = [];

    public ArchiveExtractionDetectorTests()
    {
        _disk = new(_clock);
        _downloads = new(_clock, _disk, _disk);
        _sut = new(_clock, _downloads, _disk, _disk, _disk, _eligible.Add, (a, r) => _undecided.Add((a, r)));
        AddArchive(Zip, 1);
    }

    private void AddArchive(string path, int id)
    {
        _disk.Archives[path] = (id, new(ListingStatus.Complete, [new("a/one.txt", 10, 0x11), new("two.txt", 20, 0x22)]));
        _downloads.Handle(new(DownloadEventKind.Created, path, _epoch.Stamp()));
        _clock.Advance(TimeSpan.FromMinutes(1));
    }

    private void Extract(string relative, long size, uint crc, string destination = Output)
    {
        var path = destination + '\\' + relative;
        _disk.Files[path] = (size, crc, _clock.Now);
        _sut.Handle(new(DownloadEventKind.Created, path, _epoch.Stamp()));
    }

    private void ExtractAll(string destination = Output)
    {
        Extract(@"a\one.txt", 10, 0x11, destination);
        Extract("two.txt", 20, 0x22, destination);
    }

    private async Task Wait(TimeSpan? time = null)
    {
        for (var end = _clock.Now + (time ?? TimeSpan.FromSeconds(30)); _clock.Now < end;)
        {
            await _sut.RunDueAsync(default);
            _clock.Advance(TimeSpan.FromSeconds(1));
        }
    }

    [Theory]
    [InlineData(Output)]
    [InlineData(Folder)]
    [InlineData(Folder + @"\some\where")]
    public async Task Z01_complete_extraction_is_eligible_once(string destination)
    {
        ExtractAll(destination);
        await Wait();
        await Wait();

        var candidate = Assert.Single(_eligible);
        Assert.Equal(Zip, candidate.Path);
        Assert.Equal(destination, candidate.Destination);
        Assert.Equal(ReasonCode.VerifiedExtraction, candidate.Reason);
        Assert.Equal(CompletionStatus.Finished, await _sut.GetStatusAsync(candidate, default));
    }

    [Theory]
    [InlineData(1, 4)]
    [InlineData(60, 10)]
    [InlineData(600, 70)]
    public async Task Z01_card_comes_soon_after_the_last_file(int duration, int limit)
    {
        Extract(@"a\one.txt", 10, 0x11);
        await Wait(TimeSpan.FromSeconds(duration)); // one large file is being written, without events
        _disk.Files[Output + @"\two.txt"] = (20, 0x22, _clock.Now);
        await Wait(TimeSpan.FromSeconds(limit));

        Assert.Single(_eligible);
    }

    [Fact]
    public async Task Z01_archive_and_output_can_be_in_different_folders()
    {
        ExtractAll(@"D:\data\photos");
        await Wait();

        var candidate = Assert.Single(_eligible);
        Assert.Equal((Zip, @"D:\data\photos"), (candidate.Path, candidate.Destination));
    }

    [Fact]
    public async Task Z02_common_name_elsewhere_neither_suggests_nor_fills_the_history()
    {
        for (var i = 0; i < ArchiveExtractionDetector.MaxSessions + 5; i++)
        {
            Extract("two.txt", 20, 0x22, $@"D:\work\{i}");
            await _sut.RunDueAsync(default);
            _clock.Advance(TimeSpan.FromSeconds(1));
        }

        // The real extraction still gets a session.
        ExtractAll();
        await Wait();
        Assert.Equal(Output, Assert.Single(_eligible).Destination);

        await Wait(Candidate.MaxTracking + TimeSpan.FromMinutes(5));
        Assert.Empty(_undecided);
    }

    [Fact]
    public async Task Z01_own_files_with_a_common_name_do_not_replace_the_session()
    {
        var entries = Enumerable.Range(0, 2 * ArchiveExtractionDetector.MaxSessions)
            .Select(i => new ArchiveEntry($"p{i}/two.txt", 20, 0x22)).Prepend(new("two.txt", 20, 0x22)).ToList();
        _disk.Archives[Zip] = (1, new(ListingStatus.Complete, entries));
        foreach (var entry in entries)
        {
            Extract(entry.Path.Replace('/', '\\'), 20, 0x22);
        }

        await _sut.RunDueAsync(default);
        _clock.Advance(TimeSpan.FromMinutes(1)); // a new session would now take them for old files
        await Wait();

        Assert.Equal(Output, Assert.Single(_eligible).Destination);
    }

    [Fact]
    public async Task Z01_folder_moved_into_place_as_a_whole_is_recognized()
    {
        _disk.Files[Output + @"\a\one.txt"] = (10, 0x11, _clock.Now);
        _disk.Files[Output + @"\two.txt"] = (20, 0x22, _clock.Now);
        _sut.Handle(new(DownloadEventKind.Created, Output, _epoch.Stamp()));
        await Wait();

        Assert.Single(_eligible);
    }

    [Fact]
    public async Task Z01_long_extraction_is_recognized_when_it_finishes()
    {
        Extract(@"a\one.txt", 10, 0x11);
        await Wait(TimeSpan.FromMinutes(30));
        Assert.Empty(_eligible);

        Extract("two.txt", 20, 0x22);
        await Wait(TimeSpan.FromMinutes(2));

        Assert.Single(_eligible);
    }

    [Fact]
    public async Task Z02_partial_extraction_is_never_suggested()
    {
        Extract(@"a\one.txt", 10, 0x11);
        await Wait(Candidate.MaxTracking + TimeSpan.FromMinutes(5));
        Assert.Empty(_eligible);
        Assert.Equal(0, _disk.Hashed);
        Assert.Equal([(Zip, ReasonCode.TrackingExpired)], _undecided);

        // The session is over, so a late file does not complete it.
        _disk.Files[Output + @"\two.txt"] = (20, 0x22, _clock.Now);
        await Wait();
        Assert.Empty(_eligible);
    }

    [Theory]
    [InlineData(19, 0x22)]
    [InlineData(20, 0x23)]
    public async Task Z02_wrong_size_or_content_is_never_suggested(long size, uint crc)
    {
        Extract(@"a\one.txt", 10, 0x11);
        Extract("two.txt", size, crc);
        await Wait(TimeSpan.FromMinutes(5));

        Assert.Empty(_eligible);
    }

    [Theory]
    [InlineData(ListingStatus.Encrypted)]
    [InlineData(ListingStatus.Unreadable)]
    [InlineData(ListingStatus.MultiVolume)]
    public async Task Z03_archive_without_a_complete_listing_is_ignored(ListingStatus status)
    {
        _disk.Archives[Zip] = (1, _disk.Archives[Zip].Listing with { Status = status });
        ExtractAll();
        await Wait();

        Assert.Empty(_eligible);
    }

    [Fact]
    public async Task Z05_identical_archives_are_ambiguous()
    {
        AddArchive(Folder + @"\photos (1).zip", 2);
        ExtractAll();
        await Wait();

        Assert.Empty(_eligible);
    }

    [Fact]
    public async Task Z05_two_complete_destinations_are_ambiguous()
    {
        ExtractAll();
        ExtractAll(Folder + @"\other");
        await Wait();

        Assert.Empty(_eligible);
        Assert.Equal([(Zip, ReasonCode.ExtractionNotLinked)], _undecided);
    }

    [Theory]
    [InlineData("../evil.txt")]
    [InlineData(@"C:\evil.txt")]
    [InlineData("a/../../evil.txt")]
    public async Task Z04_unsafe_names_never_reach_the_disk(string name)
    {
        _disk.Archives[Zip] = (1, new(ListingStatus.Complete, [new("two.txt", 20, 0x22), new(name, 1, 1)]));
        Extract("two.txt", 20, 0x22);
        await Wait();

        Assert.Empty(_eligible);
        Assert.All(_disk.Touched, p => Assert.Equal(Zip, p));
    }

    [Fact]
    public async Task Z05_another_archive_with_a_shared_name_does_not_interfere()
    {
        const string other = Folder + @"\other.zip";
        AddArchive(other, 2);
        _disk.Archives[other] = (2, new(ListingStatus.Complete, [new("two.txt", 99, 0x99), new("three.txt", 1, 1)]));
        ExtractAll();
        await Wait();

        Assert.Equal(Zip, Assert.Single(_eligible).Path);
    }

    [Fact]
    public async Task Z05_files_that_were_there_before_are_not_proof()
    {
        _disk.Files[Output + @"\two.txt"] = (20, 0x22, _clock.Now - TimeSpan.FromHours(1));
        Extract(@"a\one.txt", 10, 0x11);
        await Wait();

        Assert.Empty(_eligible);
    }

    [Fact]
    public async Task Z05_destination_with_a_link_is_refused()
    {
        _disk.OutOfScope = true;
        ExtractAll();
        await Wait();

        Assert.Empty(_eligible);
    }

    [Fact]
    public async Task Z05_unrelated_new_files_read_no_content()
    {
        Extract("holiday.jpg", 5, 5, Folder);
        await Wait();

        Assert.Empty(_eligible);
        Assert.Equal(0, _disk.Hashed);
    }

    [Fact]
    public async Task Z06_archive_changed_after_the_extraction_began_is_not_suggested()
    {
        ExtractAll();
        _disk.ArchiveChangedAt = _clock.Now;
        await Wait();

        Assert.Empty(_eligible);
    }

    [Theory]
    [InlineData(Output)]
    [InlineData(Output + @"\a")]
    [InlineData(Output + @"\two.txt")]
    public async Task Z06_removing_any_output_withdraws_the_suggestion(string removed)
    {
        ExtractAll();
        await Wait();
        var candidate = Assert.Single(_eligible);

        _sut.Handle(new(DownloadEventKind.Removed, removed, _epoch.Stamp()));

        Assert.Equal(ReasonCode.ResultMissing, candidate.Reason);
    }

    [Fact]
    public async Task Z06_changed_output_is_noticed_at_approval_and_unrelated_removal_is_not()
    {
        ExtractAll();
        await Wait();
        var candidate = Assert.Single(_eligible);

        _sut.Handle(new(DownloadEventKind.Removed, Output + "2", _epoch.Stamp()));
        _sut.Handle(new(DownloadEventKind.Removed, Output + @"\extra.txt", _epoch.Stamp()));
        Assert.Equal(CandidateState.Eligible, candidate.State);

        _disk.Files[Output + @"\two.txt"] = (21, 0x22, _clock.Now);
        Assert.Equal(CompletionStatus.ResultMissing, await _sut.GetStatusAsync(candidate, default));
    }

    [Fact]
    public async Task A12_lost_events_end_the_session()
    {
        ExtractAll();
        await _sut.RunDueAsync(default);
        _epoch.Invalidate();
        await Wait();

        Assert.Empty(_eligible);
    }

    [Fact]
    public async Task Probe_does_not_know_other_candidates() =>
        Assert.Equal(
            CompletionStatus.Unknown,
            await _sut.GetStatusAsync(MakeArchive.EligibleCandidate(_clock), default));

    [Fact]
    public async Task Z01_deeply_nested_listing_is_handled()
    {
        _disk.Archives[Zip] = (1, new(ListingStatus.Complete, [new("a/b/c/d.txt", 1, 1), new("a/b/e.txt", 1, 1)]));
        Extract(@"a\b\c\d.txt", 1, 1);
        Extract(@"a\b\e.txt", 1, 1);
        await Wait();

        Assert.Single(_eligible);
    }

    [Theory]
    [InlineData(Folder)]
    [InlineData(Output)]
    public async Task Z01_top_folder_named_like_the_archive_can_still_be_approved(string destination)
    {
        _disk.Archives[Zip] = (1, new(ListingStatus.Complete, [new("photos/one.txt", 10, 0x11)]));
        if (destination == Output)
        {
            _sut.Handle(new(DownloadEventKind.Created, Output, _epoch.Stamp()));
        }

        _sut.Handle(new(DownloadEventKind.Created, destination + @"\photos", _epoch.Stamp()));
        Extract(@"photos\one.txt", 10, 0x11, destination);
        await Wait();

        var candidate = Assert.Single(_eligible);
        Assert.Equal(CompletionStatus.Finished, await _sut.GetStatusAsync(candidate, default));

        Extract(@"photos\one.txt", 10, 0x11, Folder + @"\again");
        await _sut.RunDueAsync(default);
        Assert.Equal(CompletionStatus.Active, await _sut.GetStatusAsync(candidate, default));
    }

    [Fact]
    public async Task Z01_extraction_that_overwrites_every_file_is_offered()
    {
        var old = _clock.Now - TimeSpan.FromHours(1);
        _disk.Files[Output + @"\a\one.txt"] = (10, 0x11, old);
        _disk.Files[Output + @"\two.txt"] = (20, 0x22, old);
        Extract(@"a\one.txt", 10, 0x11);
        await _sut.RunDueAsync(default);
        _disk.Files[Output + @"\two.txt"] = (20, 0x22, _clock.Now);
        await Wait();

        Assert.Equal(Output, Assert.Single(_eligible).Destination);
    }

    [Theory]
    [InlineData(false)] // cancelled or skipped: the old file is untouched
    [InlineData(true)] // only its attributes were changed
    public async Task Z05_old_file_that_was_not_written_again_retains(bool touched)
    {
        var old = _clock.Now - TimeSpan.FromHours(1);
        var path = Output + @"\two.txt";
        _disk.Files[path] = (20, 0x22, old);
        Extract(@"a\one.txt", 10, 0x11);
        await _sut.RunDueAsync(default);
        if (touched)
        {
            _disk.LastWrite[path] = old;
            _disk.Files[path] = (20, 0x22, _clock.Now);
        }

        await Wait();

        await Wait(Candidate.MaxTracking);

        Assert.Empty(_eligible);
        Assert.Equal(0, _disk.Hashed); // Old files are not read, which could disturb the extraction.
        Assert.Equal([(Zip, ReasonCode.TrackingExpired)], _undecided);
    }

    [Fact]
    public async Task Z01_overwriting_file_by_file_with_pauses_gives_one_card()
    {
        var old = _clock.Now - TimeSpan.FromHours(1);
        _disk.Files[Output + @"\a\one.txt"] = (10, 0x11, old);
        _disk.Files[Output + @"\two.txt"] = (20, 0x22, old);
        Extract(@"a\one.txt", 10, 0x11);
        await Wait();
        Assert.Equal(0, _disk.Hashed);
        Extract("two.txt", 20, 0x22);
        await Wait();
        await Wait();

        Assert.Equal(CandidateState.Eligible, Assert.Single(_eligible).State);
    }

    [Fact]
    public async Task Z01_replaced_file_with_the_same_write_time_counts()
    {
        var old = _clock.Now - TimeSpan.FromHours(1);
        var path = Output + @"\two.txt";
        _disk.Files[path] = (20, 0x22, old);
        _disk.LastWrite[path] = old; // programs often restore the time in the archive
        Extract(@"a\one.txt", 10, 0x11);
        await _sut.RunDueAsync(default);
        _disk.Files[path] = (20, 0x22, _clock.Now);
        _disk.FileIds[path] = 99;
        await Wait();

        Assert.Single(_eligible);
    }

    [Fact]
    public async Task Z01_skipped_extraction_in_one_folder_does_not_block_another()
    {
        const string other = @"D:\data\photos";
        _disk.Files[Output + @"\two.txt"] = (20, 0x22, _clock.Now - TimeSpan.FromHours(1));
        Extract(@"a\one.txt", 10, 0x11);
        await Wait();
        ExtractAll(other);
        await Wait();

        Assert.Equal(other, Assert.Single(_eligible).Destination);
    }

    [Theory]
    [InlineData(0, 4)]
    [InlineData(0, 6)]
    [InlineData(0, 60)]
    [InlineData(60, 4)] // a long extraction, whose first file looks old to the late session
    public async Task Z01_late_folder_event_of_a_judged_extraction_changes_nothing(int pause, int delay)
    {
        Extract(@"a\one.txt", 10, 0x11);
        await Wait(TimeSpan.FromSeconds(pause));
        Extract("two.txt", 20, 0x22);
        await Wait(TimeSpan.FromSeconds(pause == 0 ? delay : 15));
        var candidate = Assert.Single(_eligible);
        _sut.Handle(new(DownloadEventKind.Created, Output + @"\a", _epoch.Stamp()));
        await Wait();

        Assert.Equal(CompletionStatus.Finished, await _sut.GetStatusAsync(candidate, default));
        await Wait(Candidate.MaxTracking);
        Assert.Same(candidate, Assert.Single(_eligible));
        Assert.Empty(_undecided);
    }

    [Fact]
    public async Task Z01_late_session_does_not_block_a_new_extraction_elsewhere()
    {
        const string other = @"D:\data\photos";
        ExtractAll();
        await Wait();
        Assert.Single(_eligible).TryRetain(new(VerdictKind.Unknown, ReasonCode.KeptByUser));
        ExtractAll(other);
        _sut.Handle(new(DownloadEventKind.Created, Output + @"\a", _epoch.Stamp()));
        await Wait();

        Assert.Equal(other, _eligible[^1].Destination);
        Assert.Equal((2, CandidateState.Eligible), (_eligible.Count, _eligible[^1].State));
    }

    [Fact]
    public async Task A08_extracting_again_after_keep_gives_a_new_card()
    {
        ExtractAll();
        await Wait();
        Assert.Single(_eligible)!.TryRetain(new(VerdictKind.Unknown, ReasonCode.KeptByUser));
        ExtractAll();
        await Wait();

        Assert.Equal(2, _eligible.Count);
        Assert.Equal(CandidateState.Eligible, _eligible[1].State);
    }

    [Fact]
    public async Task Z05_copy_of_the_archive_elsewhere_in_downloads_is_noticed()
    {
        AddArchive(Folder + @"\sub\photos.zip", 2);
        ExtractAll();
        await Wait();

        Assert.Empty(_eligible);
    }

    [Fact]
    public async Task Z05_archive_beyond_the_session_limits_is_noticed()
    {
        for (var i = 0; i < ArchiveExtractionDetector.MaxSessions + 5; i++)
        {
            AddArchive($@"{Folder}\copy{i}.zip", i + 2);
            if (i > 0)
            {
                _disk.Archives[$@"{Folder}\copy{i}.zip"] = (i + 2, new(ListingStatus.Complete, [new("other.txt", 1, 1)]));
            }
        }

        ExtractAll();
        await Wait();

        Assert.Empty(_eligible);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Z05_refused_archive_counts_as_a_copy_only_with_the_same_size(bool sameSize)
    {
        const string other = Folder + @"\other.zip";
        AddArchive(other, 2);
        _disk.Archives[other] = (2, new(ListingStatus.Unreadable, []));
        _disk.SizeOffset[other] = sameSize ? 0 : 1;
        ExtractAll();
        await Wait();

        Assert.Equal(sameSize ? 0 : 1, _eligible.Count);
    }

    [Fact]
    public async Task Z05_archive_in_use_delays_the_decision()
    {
        const string other = Folder + @"\other.zip";
        AddArchive(other, 2);
        _disk.Busy = other;
        ExtractAll();
        await Wait();
        Assert.Empty(_eligible);

        _disk.Busy = null;
        await Wait();
        Assert.Empty(_eligible); // It turned out to be a copy.
    }

    [Fact]
    public async Task Z02_output_removed_while_it_was_read_is_not_suggested()
    {
        _disk.AfterRead = () => _disk.Files.Remove(Output + @"\two.txt");
        ExtractAll();
        await Wait();

        Assert.Empty(_eligible);
    }

    [Fact]
    public async Task Content_is_read_only_a_few_times()
    {
        _disk.NeverSettles = true;
        ExtractAll();
        await Wait(TimeSpan.FromMinutes(20));

        Assert.Empty(_eligible);
        Assert.Equal(ArchiveExtractionDetector.MaxContentReads, _disk.Hashed);
    }

    [Fact]
    public async Task Failing_archive_does_not_stop_another()
    {
        const string bad = Folder + @"\photos-bad.zip";
        AddArchive(bad, 2);
        _disk.Throws = bad;
        ExtractAll();
        await _sut.RunDueAsync(default);
        _disk.Throws = null;
        _disk.Archives[bad] = (2, new(ListingStatus.Complete, [new("other.txt", 1, 1)]));
        await Wait();

        Assert.Equal(Zip, Assert.Single(_eligible).Path);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    public async Task Z01_events_that_arrive_while_listings_are_read_do_not_withdraw_the_card(int delay)
    {
        _disk.BeforeList = () =>
        {
            Extract("two.txt", 20, 0x22);
            _clock.Advance(TimeSpan.FromSeconds(delay));
        };
        Extract(@"a\one.txt", 10, 0x11);
        await Wait(TimeSpan.FromSeconds(8));
        var candidate = Assert.Single(_eligible);
        Assert.Equal(CompletionStatus.Finished, await _sut.GetStatusAsync(candidate, default));

        await Wait();
        Assert.Single(_eligible);
        Assert.Equal(CandidateState.Eligible, candidate.State);
    }

    [Fact]
    public async Task Z01_late_events_of_judged_files_do_not_withdraw_the_card()
    {
        _disk.AfterRead = () => _sut.Handle(new(DownloadEventKind.Created, Output + @"\two.txt", _epoch.Stamp()));
        ExtractAll();
        await Wait();

        Assert.Equal(CandidateState.Eligible, Assert.Single(_eligible).State);
    }

    [Fact]
    public async Task Z01_files_that_are_touched_for_a_while_still_give_a_card()
    {
        _disk.FailedReads = ArchiveExtractionDetector.MaxContentReads - 1;
        ExtractAll();
        await Wait(TimeSpan.FromSeconds(30));
        Assert.Empty(_eligible);
        await Wait();

        Assert.Single(_eligible);
    }

    private sealed class FakeDisk(FakeClock clock)
        : IFileInspector, IFileSnapshotReader, IArchiveReader, IExtractionOutputReader
    {
        public Dictionary<string, (int Id, ArchiveListing Listing)> Archives { get; } = [];
        public Dictionary<string, (long Size, uint Crc, DateTimeOffset At)> Files { get; } = [];
        public Dictionary<string, UInt128> FileIds { get; } = [];
        public Dictionary<string, DateTimeOffset> LastWrite { get; } = [];
        public DateTimeOffset ArchiveChangedAt { get; set; } = new(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
        public bool OutOfScope { get; set; }
        public bool NeverSettles { get; set; }
        public string? Busy { get; set; }
        public Dictionary<string, long> SizeOffset { get; } = [];
        public string? Throws { get; set; }
        public Action BeforeList { get; set; } = () => { };
        public int FailedReads { get; set; }
        public Action AfterRead { get; set; } = () => { };
        public int Hashed { get; private set; }
        public HashSet<string> Touched { get; } = [];

        private bool Touch(string destination, string name)
        {
            Touched.Add(destination + '\\' + name);
            return true;
        }

        public Task<FileInspection> InspectAsync(string path, CancellationToken cancellationToken)
        {
            Hashed++;
            return Task.FromResult(FileInspection.Verified(Make.Identity(Archives[path].Id), ArchiveChangedAt));
        }

        public FileSnapshot? TryRead(string path)
        {
            Touched.Add(path);
            if (Archives.TryGetValue(path, out var archive))
            {
                var identity = Make.Identity(archive.Id);
                return new(identity.VolumeSerial, identity.FileId, identity.Size + SizeOffset.GetValueOrDefault(path), identity.LastWriteUtc);
            }

            return Files.TryGetValue(path, out var file) ? new(7, FileIds.GetValueOrDefault(path, file.Crc), file.Size, LastWrite.GetValueOrDefault(path, file.At)) : null;
        }

        public Task<ArchiveContents?> TryReadAsync(string path, CancellationToken cancellationToken)
        {
            var before = BeforeList;
            BeforeList = () => { };
            before();
            return Read(path);
        }

        private Task<ArchiveContents?> Read(string path) =>
            path == Throws ? throw new InvalidOperationException()
            : Task.FromResult(path == Busy ? null : new ArchiveContents(TryRead(path)!, Archives[path].Listing));

        public IReadOnlyDictionary<string, FileSnapshot?> FindExisting(
            string destination, IReadOnlyDictionary<string, long> expected, DateTimeOffset before) =>
            expected.Keys.Where(k => Touch(destination, k) && Files.TryGetValue(destination + '\\' + k, out var f) && f.At < before)
                .ToDictionary(k => k, k => TryRead(destination + '\\' + k));

        public OutputStatus Check(string destination, IReadOnlyDictionary<string, long> expected) =>
            OutOfScope ? OutputStatus.OutOfScope
            : expected.All(e => Touch(destination, e.Key) && Files.TryGetValue(destination + '\\' + e.Key, out var f) && f.Size == e.Value)
                ? OutputStatus.Complete : OutputStatus.Incomplete;

        public Task<ExtractionOutput> ReadAsync(
            string destination,
            IReadOnlyDictionary<string, long> expected,
            DateTimeOffset since,
            CancellationToken cancellationToken)
        {
            Hashed++;
            var found = expected.Keys.Select(k => (Key: k, Path: destination + '\\' + k)).ToList();
            var settled = found.All(f => Files[f.Path].At <= clock.Now - ArchiveExtractionDetector.QuietPeriod);
            if (settled && FailedReads > 0)
            {
                FailedReads--;
                return Task.FromResult(ExtractionOutput.Of(OutputStatus.NotSettled) with { ContentRead = true });
            }

            if (!settled || NeverSettles)
            {
                return Task.FromResult(ExtractionOutput.Of(OutputStatus.NotSettled) with { ContentRead = NeverSettles });
            }

            var output = new ExtractionOutput(
                OutputStatus.Complete,
                [.. found.Select(f => new ExtractedFile(
                    f.Key, Files[f.Path].Size, Files[f.Path].Crc, Files[f.Path].At >= since))],
                found.ToDictionary(f => f.Path, f => TryRead(f.Path)!));
            AfterRead();
            return Task.FromResult(output);
        }
    }
}

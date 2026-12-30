using AfterClean.Core.Candidates;
using AfterClean.Core.Evidence;
using AfterClean.Core.Files;
using AfterClean.Core.Observation;
using AfterClean.Core.Tests.Fakes;

namespace AfterClean.Core.Tests.Observation;

public class DownloadTrackerTests
{
    private const string Msi = @"C:\fake\Downloads\app.msi";

    private readonly FakeClock _clock = new();
    private readonly FakeInspector _inspector = new();
    private readonly FakeSnapshots _snapshots = new();
    private readonly ObservationEpoch _epoch = new();
    private readonly DownloadTracker _sut;
    private DateTimeOffset? _changedAt = new(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private int _inspections;

    public DownloadTrackerTests()
    {
        _sut = new(_clock, _inspector, _snapshots);
        _inspector.Result = _ =>
        {
            _inspections++;
            return Task.FromResult(FileInspection.Verified(Make.Identity(), _changedAt));
        };
    }

    private void Raise(DownloadEventKind kind, string path = Msi) => _sut.Handle(new(kind, path, _epoch.Stamp()));

    private void Settle() => _clock.Advance(DownloadTracker.QuietPeriod);

    private Task<Candidate?> Open(string path = Msi) => _sut.OpenAsync(path, _clock.Now, _epoch.Stamp(), default);

    [Fact]
    public async Task A01_browser_download_becomes_one_candidate()
    {
        const string partial = @"C:\fake\Downloads\app.msi.crdownload";
        Raise(DownloadEventKind.Created, partial);
        Raise(DownloadEventKind.Changed, partial);
        Assert.Null(await Open(partial));
        Raise(DownloadEventKind.Removed, partial);
        Raise(DownloadEventKind.Created);
        Raise(DownloadEventKind.Changed);
        Raise(DownloadEventKind.Changed);
        Settle();

        var first = await Open();
        var second = await Open(Msi.ToUpperInvariant());

        Assert.Equal(CandidateState.Stable, first!.State);
        Assert.Equal(CandidateKind.Installer, first.Kind);
        Assert.Same(first, second);
        Assert.Equal(1, _inspections);
    }

    [Fact]
    public async Task A01_nothing_is_hashed_until_the_file_is_used()
    {
        Raise(DownloadEventKind.Created);
        Settle();
        Assert.Equal(0, _inspections);

        // Waiting long before installing is fine.
        _clock.Advance(TimeSpan.FromDays(1));
        Assert.NotNull(await Open());
    }

    [Fact]
    public async Task A01_file_that_is_still_changing_is_not_opened()
    {
        Raise(DownloadEventKind.Created);
        Settle();
        Raise(DownloadEventKind.Changed);

        Assert.Null(await Open());
        Settle();
        Assert.NotNull(await Open());
    }

    [Fact]
    public async Task A07_rejected_inspection_or_unknown_file_gives_no_candidate()
    {
        Assert.Null(await Open());
        Raise(DownloadEventKind.Created);
        Settle();
        _inspector.Result = _ => Task.FromResult(FileInspection.Rejected(FileStatus.AccessDenied));

        Assert.Null(await Open());
    }

    [Fact]
    public async Task A07_unobserved_file_is_opened_only_when_that_is_allowed()
    {
        const string other = @"D:\data\app.msi";
        Task<Candidate?> OpenOther(bool allowed) =>
            _sut.OpenAsync(other, _clock.Now, _epoch.Stamp(), default, allowed);

        Assert.Null(await OpenOther(false));
        _changedAt = _clock.Now; // touched after the use began
        Assert.Null(await OpenOther(true));
        _changedAt = _clock.Now.AddMinutes(-1);
        Assert.Null(await OpenOther(false)); // knowing it from an earlier use does not make it observed
        Assert.Equal(CandidateState.Stable, (await OpenOther(true))!.State);
    }

    [Fact]
    public async Task A10_change_during_inspection_gives_no_candidate()
    {
        Raise(DownloadEventKind.Created);
        Settle();
        _inspector.Result = _ =>
        {
            Raise(DownloadEventKind.Changed);
            return Task.FromResult(FileInspection.Verified(Make.Identity(), _changedAt));
        };

        Assert.Null(await Open());
    }

    [Theory]
    [InlineData(DownloadEventKind.Removed)]
    [InlineData(DownloadEventKind.Changed)]
    [InlineData(DownloadEventKind.Created)]
    public async Task A10_removed_or_rewritten_file_ends_its_candidate(DownloadEventKind kind)
    {
        Raise(DownloadEventKind.Created);
        Settle();
        var candidate = await Open();
        _snapshots.Current = _snapshots.Current! with { Size = 5 };

        Raise(kind);

        Assert.Equal(CandidateState.Unknown, candidate!.State);
        Assert.Equal(ReasonCode.FileChanged, candidate.Reason);
    }

    [Fact]
    public async Task Change_event_without_a_real_change_keeps_the_candidate()
    {
        Raise(DownloadEventKind.Created);
        Settle();
        var candidate = await Open();

        Raise(DownloadEventKind.Changed);

        Assert.Equal(CandidateState.Stable, candidate!.State);
    }

    [Fact]
    public async Task A12_use_reported_before_a_loss_gives_no_candidate()
    {
        Raise(DownloadEventKind.Created);
        Settle();
        var stamp = _epoch.Stamp();
        _epoch.Invalidate();

        Assert.Null(await _sut.OpenAsync(Msi, _clock.Now, stamp, default));
        Assert.NotNull(await Open());
    }

    [Fact]
    public async Task A12_reconcile_adds_new_files_and_ends_missing_ones()
    {
        Raise(DownloadEventKind.Created);
        Settle();
        var candidate = await Open();
        _snapshots.Current = null;

        _sut.Reconcile([@"C:\fake\Downloads\new.zip", @"C:\fake\Downloads\notes.txt"]);

        Assert.Equal(ReasonCode.FileChanged, candidate!.Reason);
        Assert.Equal([@"C:\fake\Downloads\new.zip"], _sut.GetFiles(CandidateKind.Archive));
        Assert.Empty(_sut.GetFiles(CandidateKind.Installer));
    }

    [Fact]
    public async Task A12_known_files_are_bounded_and_files_in_use_are_kept()
    {
        Raise(DownloadEventKind.Created);
        Settle();
        var candidate = await Open();

        for (var i = 0; i < DownloadTracker.MaxFiles + 10; i++)
        {
            Raise(DownloadEventKind.Created, $@"C:\fake\Downloads\{i}.exe");
        }

        Assert.Equal(DownloadTracker.MaxFiles, _sut.GetFiles(CandidateKind.Installer).Count);
        Assert.Contains(Msi, _sut.GetFiles(CandidateKind.Installer));
        Assert.Equal(CandidateState.Stable, candidate!.State);
    }

    private sealed class FakeSnapshots : IFileSnapshotReader
    {
        private static readonly FileIdentity Identity = Make.Identity();

        public FileSnapshot? Current { get; set; } =
            new(Identity.VolumeSerial, Identity.FileId, Identity.Size, Identity.LastWriteUtc);

        public FileSnapshot? TryRead(string path) => Current;
    }

    [Fact]
    public async Task A10_file_touched_after_its_use_began_gives_no_candidate()
    {
        Raise(DownloadEventKind.Created);
        Settle();

        _changedAt = _clock.Now;
        Assert.Null(await Open());
        _changedAt = null;
        Assert.Null(await Open());
        _changedAt = _clock.Now - TimeSpan.FromTicks(1);
        Assert.NotNull(await Open());
    }

    [Fact]
    public async Task A04_second_use_during_inspection_gives_no_candidate()
    {
        Raise(DownloadEventKind.Created);
        Settle();
        var inspection = new TaskCompletionSource<FileInspection>();
        _inspector.Result = _ => inspection.Task;

        var first = Open();
        Assert.Null(await Open());
        inspection.SetResult(FileInspection.Verified(Make.Identity(), _changedAt));

        Assert.Null(await first);
    }

    [Fact]
    public async Task A04_second_use_right_after_a_harmless_change_event_finds_the_live_candidate()
    {
        Raise(DownloadEventKind.Created);
        Settle();
        var candidate = await Open();
        Raise(DownloadEventKind.Changed);

        Assert.Same(candidate, await Open());
    }

    [Fact]
    public async Task A10_moving_a_parent_folder_ends_the_candidates_in_it()
    {
        const string inside = @"C:\fake\Downloads\sub\app.msi";
        const string similar = @"C:\fake\Downloads\sub2\app.msi";
        Raise(DownloadEventKind.Created, inside);
        Raise(DownloadEventKind.Created, similar);
        Settle();
        var candidate = await Open(inside);

        Raise(DownloadEventKind.Removed, @"C:\fake\Downloads\sub");

        Assert.Equal(ReasonCode.FileChanged, candidate!.Reason);
        Assert.Equal([similar], _sut.GetFiles(CandidateKind.Installer));
    }

    [Fact]
    public async Task A12_reconcile_keeps_known_subfolder_files_but_waits_for_them_to_settle()
    {
        const string inside = @"C:\fake\Downloads\sub\app.msi";
        Raise(DownloadEventKind.Created, inside);
        Settle();

        _sut.Reconcile([]);

        Assert.Null(await Open(inside));
        Settle();
        Assert.NotNull(await Open(inside));
    }

    [Fact]
    public void A12_installers_do_not_push_out_archives()
    {
        const string deep = @"C:\fake\Documents\old\backup\photos.zip";
        _sut.Reconcile([.. Enumerable.Range(0, DownloadTracker.MaxFiles).Select(i => $@"C:\fake\{i}.msi"), deep]);
        for (var i = 0; i < DownloadTracker.MaxFiles; i++)
        {
            Raise(DownloadEventKind.Created, $@"C:\fake\new{i}.exe");
        }

        Assert.Equal([deep], _sut.GetFiles(CandidateKind.Archive));
    }

    [Fact]
    public void A12_extracted_files_do_not_push_out_downloads()
    {
        Raise(DownloadEventKind.Created, @"C:\fake\Downloads\tools.zip");
        for (var i = 0; i < DownloadTracker.MaxFiles + 10; i++)
        {
            Raise(DownloadEventKind.Created, $@"C:\fake\Downloads\tools\{i}.exe");
        }

        Assert.Single(_sut.GetFiles(CandidateKind.Archive));
    }

    [Fact]
    public async Task A12_nothing_opens_while_an_observer_is_down()
    {
        Raise(DownloadEventKind.Created);
        Settle();
        _epoch.Suspend(this);
        _epoch.Suspend(_clock);
        Assert.Null(await Open());

        _epoch.Resume(this);
        Assert.Null(await Open());
        _epoch.Resume(_clock);
        Assert.NotNull(await Open());
    }
}

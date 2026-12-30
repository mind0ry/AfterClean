using AfterClean.Core.Approval;
using AfterClean.Core.Candidates;
using AfterClean.Core.Evidence;
using AfterClean.Core.Files;
using AfterClean.Core.Installers;
using AfterClean.Core.Observation;
using AfterClean.Core.Tests.Fakes;

namespace AfterClean.Core.Tests.Installers;

public class MsiInstallDetectorTests
{
    private const string Msi = @"C:\fake\Downloads\app.msi";
    private const int Client = 4242;
    private static readonly Guid Product = Guid.NewGuid();

    private readonly FakeClock _clock = new();
    private readonly ObservationEpoch _epoch = new();
    private readonly FakePackages _packages = new();
    private readonly FakeSystem _system = new();
    private readonly DownloadTracker _downloads;
    private readonly MsiInstallDetector _sut;
    private readonly List<Candidate> _eligible = [];
    private readonly List<string?> _endedProducts = [];
    private long _record = 100;
    private DateTimeOffset _changedAt = new(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public MsiInstallDetectorTests()
    {
        _downloads = new(_clock, new FakeInspector { Result = _ => Task.FromResult(FileInspection.Verified(Make.Identity(), _changedAt)) }, _packages);
        _downloads.Reconcile([Msi]);
        _clock.Advance(DownloadTracker.QuietPeriod);
        _sut = new(_clock, _downloads, _packages, _system, _eligible.Add, _endedProducts.Add);
    }

    private MsiEvent Event(int id) => new(id, _record++, _clock.Now, true, _epoch.Stamp());

    private MsiEvent Begin(string path = Msi) => Event(1040) with { PackagePath = path, ClientProcessId = Client };

    private MsiEvent End(string path = Msi) => Event(1042) with { PackagePath = path, ClientProcessId = Client };

    private MsiEvent Succeeded() => Event(11707) with { ProductCode = Product };

    private MsiEvent Completed(int? status = 0) => Event(1033) with { ProductCode = Product, Status = status };

    private async Task Run(params MsiEvent[] events)
    {
        foreach (var e in events)
        {
            await _sut.HandleAsync(e, default);
        }

        _clock.Advance(MsiInstallDetector.GracePeriod);
        await _sut.CompleteDueAsync(default);
    }

    private async Task<Candidate> Live() => (await _downloads.OpenAsync(Msi, _clock.Now, _epoch.Stamp(), default))!;

    [Fact]
    public async Task A02_verified_install_of_the_exact_file_is_eligible_once()
    {
        await Run(Begin(), Succeeded(), Completed(), End());
        await _sut.CompleteDueAsync(default);

        var candidate = Assert.Single(_eligible);
        Assert.Equal(Msi, candidate.Path);
        Assert.Equal(ReasonCode.VerifiedInstall, candidate.Reason);
        Assert.Equal(CompletionStatus.Finished, await _sut.GetStatusAsync(candidate, default));
    }

    [Theory]
    [InlineData(@"D:\game\redist\APP.msi", true)]
    [InlineData(@"D:\game\redist\suite.msi", false)] // installed along with the one that was opened
    [InlineData(null, false)]
    public async Task A07_file_outside_the_folders_counts_only_if_the_user_opened_it(string? openedFile, bool expected)
    {
        const string other = @"D:\game\redist\app.msi";
        _system.OpenedFile = openedFile;
        await Run(Begin(other), Succeeded(), Completed(), End(other));

        Assert.Equal(expected ? [other] : [], _eligible.Select(c => c.Path));
    }

    [Fact]
    public async Task A04_product_is_reported_at_the_end_of_a_transaction_whatever_its_result()
    {
        await _sut.HandleAsync(Begin(), default);
        Assert.Empty(_endedProducts);
        await _sut.HandleAsync(Completed(1602), default);
        await _sut.HandleAsync(End(), default);

        Assert.Single(_endedProducts);
        Assert.Empty(_eligible);
    }

    [Fact]
    public async Task A02_nothing_is_decided_before_the_grace_period_ends()
    {
        foreach (var e in new[] { Begin(), Succeeded(), Completed(), End() })
        {
            await _sut.HandleAsync(e, default);
        }

        await _sut.CompleteDueAsync(default);

        Assert.Empty(_eligible);
        Assert.Equal(CompletionStatus.Unknown, await _sut.GetStatusAsync(await Live(), default));
    }

    [Theory]
    [InlineData(1602, CandidateState.Failed, ReasonCode.InstallCancelled)]
    [InlineData(1603, CandidateState.Failed, ReasonCode.InstallFailed)]
    [InlineData(1618, CandidateState.Failed, ReasonCode.InstallFailed)]
    [InlineData(1641, CandidateState.PendingReboot, ReasonCode.RebootRequired)]
    [InlineData(3010, CandidateState.PendingReboot, ReasonCode.RebootRequired)]
    [InlineData(null, CandidateState.Unknown, ReasonCode.OutcomeUnknown)]
    public async Task A03_unsuccessful_status_retains(int? status, CandidateState state, ReasonCode reason)
    {
        await _sut.HandleAsync(Begin(), default);
        var candidate = await Live();

        await Run(Succeeded(), Completed(status), End());

        Assert.Empty(_eligible);
        Assert.Equal(state, candidate.State);
        Assert.Equal(reason, candidate.Reason);
    }

    [Theory]
    [InlineData(1005)]
    [InlineData(1025)]
    [InlineData(1029)]
    [InlineData(1034)]
    [InlineData(1035)]
    [InlineData(1036)]
    [InlineData(1038)]
    [InlineData(1033)]
    [InlineData(11707)]
    [InlineData(11708)]
    [InlineData(11724)]
    [InlineData(11728)]
    [InlineData(99999)]
    public async Task A03_any_other_event_in_the_transaction_retains(int id)
    {
        await Run(Begin(), Succeeded(), Completed(), Event(id) with { ProductCode = Product, Status = 0 }, End());

        Assert.Empty(_eligible);
    }

    [Fact]
    public async Task A03_result_logged_after_the_transaction_retains()
    {
        await Run(Begin(), Succeeded(), Completed(), End(), Event(1038) with { ProductCode = Product });

        Assert.Empty(_eligible);
    }

    [Fact]
    public async Task A04_success_of_another_product_or_user_retains()
    {
        await Run(Begin(), Succeeded() with { ProductCode = Guid.NewGuid() }, Completed(), End());
        await Run(Begin(), Succeeded(), Completed() with { ProductCode = Guid.NewGuid() }, End());
        await Run(Begin(), Succeeded() with { ProductCode = null }, Completed(), End());
        await Run(Begin(), Succeeded(), Completed() with { ByCurrentUser = false }, End());
        await Run(Begin() with { ByCurrentUser = false }, Succeeded(), Completed(), End());

        Assert.Empty(_eligible);
    }

    [Fact]
    public async Task A04_success_without_or_outside_a_transaction_is_ignored()
    {
        await Run(Succeeded(), Completed());
        await Run(Begin(@"C:\elsewhere\app.msi"), Succeeded(), Completed(), End(@"C:\elsewhere\app.msi"));
        await Run(Begin(), End());
        await Run(Succeeded(), Completed());

        Assert.Empty(_eligible);
    }

    [Fact]
    public async Task A04_overlapping_transactions_retain()
    {
        await Run(Begin(), Begin(@"C:\elsewhere\b.msi"), Succeeded(), Completed(), End());
        Assert.Empty(_eligible);

        await Run(Begin(@"C:\elsewhere\b.msi"), Begin(), Succeeded(), Completed(), End());
        Assert.Empty(_eligible);
    }

    [Fact]
    public async Task A04_end_of_another_transaction_retains()
    {
        await Run(Begin(), Succeeded(), Completed(), End() with { ClientProcessId = Client + 1 });
        await Run(Begin(), Succeeded(), Completed(), End(@"C:\elsewhere\b.msi"));

        Assert.Empty(_eligible);
    }

    [Fact]
    public async Task A04_second_install_of_the_file_withdraws_the_first()
    {
        await Run(Begin(), Succeeded(), Completed(), End());
        var candidate = Assert.Single(_eligible);

        await _sut.HandleAsync(Begin(), default);

        Assert.Equal(CandidateState.Unknown, candidate.State);
        Assert.Equal(ReasonCode.ConflictingEvidence, candidate.Reason);
        Assert.Equal(CompletionStatus.Active, await _sut.GetStatusAsync(candidate, default));
    }

    [Fact]
    public async Task A07_unverified_client_process_retains()
    {
        _system.ClientFound = false;
        var begin = Begin();

        await Run(begin, Succeeded(), Completed(), End());

        Assert.Empty(_eligible);
        Assert.Equal((Client, begin.Time), _system.LastQuery);
    }

    [Fact]
    public async Task A07_lost_events_retain()
    {
        await _sut.HandleAsync(Begin(), default);
        await _sut.HandleAsync(Succeeded(), default);
        _epoch.Invalidate();

        await Run(Completed(), End());

        Assert.Empty(_eligible);
    }

    [Fact]
    public async Task A10_unreadable_or_different_package_retains()
    {
        _packages.Package = null;
        await Run(Begin(), Succeeded(), Completed(), End());

        _packages.Package = new(_packages.Snapshot with { Size = 1 }, Product);
        await Run(Begin(), Succeeded(), Completed(), End());

        Assert.Empty(_eligible);
    }

    [Fact]
    public async Task A15_out_of_order_or_unfinished_transactions_retain()
    {
        var (begin, succeeded, completed, end) = (Begin(), Succeeded(), Completed(), End());
        await Run(begin, completed, succeeded, end);
        Assert.Empty(_eligible);

        await Run(Begin(), Succeeded(), Completed());
        Assert.Empty(_eligible);
        _clock.Advance(Candidate.MaxTracking);
        await Run(End());
        Assert.Empty(_eligible);
    }

    [Fact]
    public async Task Next_transaction_in_the_grace_period_does_not_lose_the_previous_result()
    {
        await Run(Begin(), Succeeded(), Completed(), End(), Begin(@"C:\elsewhere\b.msi"));

        Assert.Single(_eligible);
    }

    private sealed class FakePackages : IMsiPackageReader, IFileSnapshotReader
    {
        public FakePackages()
        {
            var identity = Make.Identity();
            Snapshot = new(identity.VolumeSerial, identity.FileId, identity.Size, identity.LastWriteUtc);
            Package = new(Snapshot, Product);
        }

        public FileSnapshot Snapshot { get; }
        public MsiPackage? Package { get; set; }

        public Task<MsiPackage?> TryReadAsync(string path, CancellationToken cancellationToken) =>
            Task.FromResult(Package);

        public FileSnapshot? TryRead(string path) => Snapshot;
    }

    private sealed class FakeSystem : IMsiSystem
    {
        public bool ClientFound { get; set; } = true;
        public string? OpenedFile { get; set; }
        public bool ClientRunning { get; set; }
        public bool Installed { get; set; } = true;
        public DateTimeOffset StartedAt { get; set; } = new(2025, 6, 1, 0, 0, 0, TimeSpan.Zero);
        public (int, DateTimeOffset) LastQuery { get; private set; }

        public MsiClient? FindClient(int processId, DateTimeOffset runningAt)
        {
            LastQuery = (processId, runningAt);
            return ClientFound ? new(processId, StartedAt, OpenedFile) : null;
        }

        public bool IsRunning(MsiClient client) => ClientRunning;

        public bool IsInstalled(Guid productCode) => Installed && productCode == Product;
    }

    [Fact]
    public async Task A10_file_rewritten_after_the_install_began_retains()
    {
        var begin = Begin();
        _changedAt = begin.Time;
        _system.StartedAt = begin.Time;

        await Run(begin, Succeeded(), Completed(), End());

        Assert.Empty(_eligible);
    }

    [Fact]
    public async Task A10_file_replaced_while_the_wizard_was_open_retains()
    {
        _changedAt = _system.StartedAt + TimeSpan.FromMinutes(1);

        await Run(Begin(), Succeeded(), Completed(), End());

        Assert.Empty(_eligible);
    }

    [Fact]
    public async Task A04_late_result_retains_even_after_another_transaction_began()
    {
        await Run(
            Begin(), Succeeded(), Completed(), End(),
            Begin(@"C:\elsewhere\b.msi"), Event(1038) with { ProductCode = Product });

        Assert.Empty(_eligible);
    }

    [Fact]
    public async Task A03_later_event_for_the_product_withdraws_the_suggestion()
    {
        await Run(Begin(), Succeeded(), Completed(), End());
        var candidate = Assert.Single(_eligible);

        await _sut.HandleAsync(Event(1034) with { ProductCode = Guid.NewGuid() }, default);
        Assert.Equal(CandidateState.Eligible, candidate.State);
        await _sut.HandleAsync(Event(1034) with { ProductCode = Product }, default);

        Assert.Equal(ReasonCode.ConflictingEvidence, candidate.Reason);
    }

    [Fact]
    public async Task A07_judging_waits_until_the_installer_window_is_closed()
    {
        _system.ClientRunning = true;
        await Run(Begin(), Succeeded(), Completed(), End());
        Assert.Empty(_eligible);

        _system.ClientRunning = false;
        await _sut.CompleteDueAsync(default);
        var candidate = Assert.Single(_eligible);

        _system.ClientRunning = true;
        Assert.Equal(CompletionStatus.Active, await _sut.GetStatusAsync(candidate, default));
    }

    [Fact]
    public async Task A07_open_transaction_without_a_path_blocks_approval()
    {
        await Run(Begin(), Succeeded(), Completed(), End());
        var candidate = Assert.Single(_eligible);

        await _sut.HandleAsync(Begin() with { PackagePath = null }, default);

        Assert.Equal(CompletionStatus.Active, await _sut.GetStatusAsync(candidate, default));
    }

    [Fact]
    public async Task A03_product_that_is_not_installed_retains()
    {
        _system.Installed = false;
        await Run(Begin(), Succeeded(), Completed(), End());
        Assert.Empty(_eligible);
    }

    [Fact]
    public async Task A03_product_removed_before_approval_is_noticed()
    {
        await Run(Begin(), Succeeded(), Completed(), End());
        _system.Installed = false;

        Assert.Equal(
            CompletionStatus.ResultMissing, await _sut.GetStatusAsync(Assert.Single(_eligible), default));
    }

    [Fact]
    public async Task A12_reset_forgets_a_transaction_whose_end_was_lost()
    {
        await _sut.HandleAsync(Begin(), default);
        var candidate = await Live();
        await _sut.ResetAsync(default);
        Assert.Equal(ReasonCode.ObservationLost, candidate.Reason);

        _record = 1; // The log was cleared.
        await Run(Begin(), Succeeded(), Completed(), End());
        Assert.Single(_eligible);
    }

    [Fact]
    public async Task A05_exe_named_in_a_transaction_is_ignored()
    {
        const string exe = @"C:\fake\Downloads\app.exe";
        _downloads.Reconcile([exe]);
        _clock.Advance(DownloadTracker.QuietPeriod);

        await Run(Begin(exe), Succeeded(), Completed(), End(exe));

        Assert.Empty(_eligible);
    }
}

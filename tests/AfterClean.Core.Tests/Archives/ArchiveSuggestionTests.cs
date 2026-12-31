using AfterClean.Core.Approval;
using AfterClean.Core.Candidates;
using AfterClean.Core.Evidence;
using AfterClean.Core.Files;
using AfterClean.Core.Tests.Fakes;

namespace AfterClean.Core.Tests.Archives;

/// <summary>The archive module on top of the shared candidate, card and recycle flow.</summary>
public class ArchiveSuggestionTests
{
    private readonly FakeClock _clock = new();
    private readonly FakeInspector _inspector = new();
    private readonly FakeProbe _archiveProbe = new();
    private readonly FakeProbe _installerProbe = new();
    private readonly FakeRecycler _recycler = new();
    private readonly SuggestionCoordinator _sut;

    public ArchiveSuggestionTests() => _sut = new(
        _clock,
        _inspector,
        new Dictionary<CandidateKind, ICompletionProbe>
        {
            [CandidateKind.Installer] = _installerProbe,
            [CandidateKind.Archive] = _archiveProbe,
        },
        _recycler);

    [Fact]
    public async Task Z01_card_shows_the_archive_and_recycles_only_after_approval()
    {
        // The other module's probe must not matter.
        _installerProbe.Result = () => CompletionStatus.Active;
        Assert.True(_sut.Offer(MakeArchive.EligibleCandidate(_clock)));

        var card = _sut.ShowNext()!;

        Assert.Equal(
            new Suggestion(
                card.Token,
                CandidateKind.Archive,
                @"C:\fake\Downloads\photos1.zip",
                1000,
                null,
                MakeArchive.Destination),
            card);
        Assert.Equal(0, _recycler.Calls);
        Assert.Equal(CandidateState.Recycled, (await _sut.ApproveAsync(card.Token, default)).State);
        Assert.Equal(1, _recycler.Calls);
        Assert.EndsWith("photos1.zip", _recycler.LastPath);
    }

    [Fact]
    public void Z01_another_destination_asks_again_at_once_but_the_same_one_does_not()
    {
        Assert.True(_sut.Offer(MakeArchive.EligibleCandidate(_clock)));
        Assert.True(_sut.Keep(_sut.ShowNext()!.Token));
        Assert.False(_sut.Offer(MakeArchive.EligibleCandidate(_clock)));

        var elsewhere = MakeArchive.AwaitingEvidence(_clock);
        var evidence = MakeArchive.Evidence(elsewhere.OperationId!.Value) with { Destination = @"C:\fake\Desktop\photos" };
        Assert.True(elsewhere.TryApplyEvidence(evidence));
        Assert.True(_sut.Offer(elsewhere));
        Assert.Equal(evidence.Destination, _sut.ShowNext()!.Destination);
    }

    [Fact]
    public void Z02_partial_extraction_is_never_offered()
    {
        var candidate = MakeArchive.AwaitingEvidence(_clock);
        var partial = MakeArchive.Evidence(candidate.OperationId!.Value) with { Extracted = [] };

        Assert.True(candidate.TryApplyEvidence(partial));

        Assert.Equal(CandidateState.Failed, candidate.State);
        Assert.False(_sut.Offer(candidate));
        Assert.Null(_sut.ShowNext());
    }

    [Fact]
    public async Task Z06_missing_output_or_replaced_archive_keeps_the_archive()
    {
        Assert.True(_sut.Offer(MakeArchive.EligibleCandidate(_clock, 1)));
        _archiveProbe.Result = () => CompletionStatus.ResultMissing;
        Assert.Equal(
            ReasonCode.ResultMissing, (await _sut.ApproveAsync(_sut.ShowNext()!.Token, default)).Reason);

        Assert.True(_sut.Offer(MakeArchive.EligibleCandidate(_clock, 2)));
        _archiveProbe.Result = () => CompletionStatus.Finished;
        _inspector.Result = _ => Task.FromResult(FileInspection.Verified(Make.Identity(3)));
        Assert.Equal(ReasonCode.FileChanged, (await _sut.ApproveAsync(_sut.ShowNext()!.Token, default)).Reason);

        Assert.Equal(0, _recycler.Calls);
    }

    [Fact]
    public async Task Z07_turning_archives_off_withdraws_their_cards_but_not_installer_cards()
    {
        var visible = MakeArchive.EligibleCandidate(_clock, 1);
        var queued = MakeArchive.EligibleCandidate(_clock, 2);
        Assert.True(_sut.Offer(visible));
        var card = _sut.ShowNext()!;
        Assert.True(_sut.Offer(queued));
        Assert.True(_sut.Offer(Make.EligibleCandidate(_clock, 3)));

        _sut.SetEnabled(CandidateKind.Archive, false);

        Assert.False(_sut.IsCurrent(card.Token));
        Assert.False((await _sut.ApproveAsync(card.Token, default)).Accepted);
        Assert.Equal(ReasonCode.NotificationsDisabled, visible.Reason);
        Assert.Equal(CandidateState.Kept, queued.State);
        Assert.False(_sut.Offer(MakeArchive.EligibleCandidate(_clock, 4)));
        Assert.Equal(CandidateKind.Installer, _sut.ShowNext()!.Kind);
        Assert.Equal(0, _recycler.Calls);
    }

    [Fact]
    public void Z07_archives_can_be_turned_back_on()
    {
        _sut.SetEnabled(CandidateKind.Archive, false);
        _sut.SetEnabled(CandidateKind.Archive, true);

        Assert.True(_sut.Offer(MakeArchive.EligibleCandidate(_clock)));
    }

    [Fact]
    public void Z08_evidence_of_one_kind_is_refused_by_the_other()
    {
        var archive = MakeArchive.AwaitingEvidence(_clock);
        var installer = Make.AwaitingEvidence(_clock);

        Assert.False(archive.TryApplyEvidence(Make.Evidence(archive)));
        Assert.False(installer.TryApplyEvidence(MakeArchive.Evidence(installer.OperationId!.Value)));

        Assert.Equal(CandidateState.AwaitingEvidence, archive.State);
        Assert.Equal(CandidateState.AwaitingEvidence, installer.State);
    }

    [Fact]
    public async Task Kind_without_a_probe_is_kept()
    {
        var sut = new SuggestionCoordinator(
            _clock, _inspector, new Dictionary<CandidateKind, ICompletionProbe>(), _recycler);
        Assert.True(sut.Offer(MakeArchive.EligibleCandidate(_clock)));

        Assert.Equal(
            ReasonCode.RevalidationError, (await sut.ApproveAsync(sut.ShowNext()!.Token, default)).Reason);
        Assert.Equal(0, _recycler.Calls);
    }

    [Fact]
    public void Z08_detection_modules_do_not_reference_each_other()
    {
        var root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "AfterClean.sln")))
        {
            root = Path.GetDirectoryName(root)!;
        }

        var core = Path.Combine(root, "src", "AfterClean.Core");
        AssertNoReference("Installers", "Archives");
        AssertNoReference("Archives", "Installers");
        foreach (var shared in new[] { "Approval", "Candidates", "Evidence", "Files" })
        {
            AssertNoReference(shared, "Installers");
            AssertNoReference(shared, "Archives");
        }

        void AssertNoReference(string from, string to)
        {
            var files = Directory.GetFiles(Path.Combine(core, from), "*.cs");
            Assert.NotEmpty(files);
            Assert.All(files, f => Assert.DoesNotContain($"AfterClean.Core.{to}", File.ReadAllText(f)));
        }
    }

    [Fact]
    public async Task Malformed_late_evidence_withdraws_the_visible_card()
    {
        var candidate = MakeArchive.EligibleCandidate(_clock);
        Assert.True(_sut.Offer(candidate));
        var card = _sut.ShowNext()!;

        candidate.TryApplyEvidence(MakeArchive.Evidence(candidate.OperationId!.Value) with { Listing = null! });

        Assert.Equal(ReasonCode.EvidenceError, candidate.Reason);
        Assert.False((await _sut.ApproveAsync(card.Token, default)).Accepted);
        Assert.Equal(0, _recycler.Calls);
    }

    [Fact]
    public async Task Z06_output_removed_during_the_gateway_recheck_prevents_the_shell_call()
    {
        var candidate = MakeArchive.EligibleCandidate(_clock);
        Assert.True(_sut.Offer(candidate));
        _recycler.Recheck = () =>
        {
            Assert.True(candidate.TryRetain(new(VerdictKind.Unknown, ReasonCode.ResultMissing)));
            return Task.CompletedTask;
        };

        Assert.Equal(
            ReasonCode.ResultMissing, (await _sut.ApproveAsync(_sut.ShowNext()!.Token, default)).Reason);
        Assert.Equal(0, _recycler.Calls);
    }

    [Fact]
    public async Task Z07_turning_archives_off_does_not_undo_a_click_and_the_file_is_not_suggested_again()
    {
        Assert.True(_sut.Offer(MakeArchive.EligibleCandidate(_clock)));
        _recycler.Recheck = () =>
        {
            _sut.SetEnabled(CandidateKind.Archive, false);
            return Task.CompletedTask;
        };

        Assert.Equal(CandidateState.Recycled, (await _sut.ApproveAsync(_sut.ShowNext()!.Token, default)).State);

        _sut.SetEnabled(CandidateKind.Archive, true);
        Assert.False(_sut.Offer(MakeArchive.EligibleCandidate(_clock)));
    }

    [Fact]
    public void Z07_turning_installers_off_withdraws_their_cards_but_not_archive_cards()
    {
        var installer = Make.EligibleCandidate(_clock, 1);
        Assert.True(_sut.Offer(installer));
        Assert.True(_sut.Offer(MakeArchive.EligibleCandidate(_clock, 2)));

        _sut.SetEnabled(CandidateKind.Installer, false);

        Assert.Equal(ReasonCode.NotificationsDisabled, installer.Reason);
        Assert.False(_sut.Offer(Make.EligibleCandidate(_clock, 3)));
        Assert.Equal(CandidateKind.Archive, _sut.ShowNext()!.Kind);
    }
}

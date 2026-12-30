using AfterClean.Core.Candidates;
using AfterClean.Core.Evidence;
using AfterClean.Core.Files;
using AfterClean.Core.Installers;
using AfterClean.Core.Tests.Fakes;

namespace AfterClean.Core.Tests.Candidates;

public class CandidateTests
{
    private readonly FakeClock _clock = new();

    [Fact]
    public void A15_out_of_order_steps_are_refused()
    {
        var operation = Guid.NewGuid();
        var success = new InstallEvidence(
            operation, Make.Identity(), true, true, InstallOutcome.VerifiedSuccess, true);
        var candidate = new Candidate(CandidateKind.Installer, "x.msi", _clock, new ObservationEpoch().Stamp());

        Assert.False(candidate.TryLinkExecution(operation, Make.Identity()));
        Assert.False(candidate.TryAwaitEvidence());
        Assert.False(candidate.TryApplyEvidence(success));
        Assert.Equal(CandidateState.Observed, candidate.State);

        Assert.True(candidate.TryMarkStable(Make.Identity()));
        Assert.False(candidate.TryMarkStable(Make.Identity(2)));
        Assert.Equal(Make.Identity(), candidate.Identity);
        Assert.False(candidate.TryLinkExecution(Guid.Empty, Make.Identity()));
        Assert.False(candidate.TryApplyEvidence(success));
        Assert.Equal(CandidateState.Stable, candidate.State);

        Assert.True(candidate.TryLinkExecution(operation, Make.Identity()));
        Assert.False(candidate.TryApplyEvidence(success));
        Assert.Equal(CandidateState.ExecutionLinked, candidate.State);
    }

    [Theory]
    [InlineData(InstallOutcome.Unknown, true, CandidateState.Unknown, ReasonCode.OutcomeUnknown)]
    [InlineData(InstallOutcome.Failed, true, CandidateState.Failed, ReasonCode.InstallFailed)]
    [InlineData(InstallOutcome.Cancelled, true, CandidateState.Failed, ReasonCode.InstallCancelled)]
    [InlineData(InstallOutcome.RebootRequired, true, CandidateState.PendingReboot, ReasonCode.RebootRequired)]
    [InlineData(InstallOutcome.VerifiedSuccess, false, CandidateState.Unknown, ReasonCode.ConflictingEvidence)]
    public void A03_negative_evidence_is_final(
        InstallOutcome outcome, bool unambiguous, CandidateState state, ReasonCode reason)
    {
        var candidate = Make.AwaitingEvidence(_clock);

        Assert.True(candidate.TryApplyEvidence(Make.Evidence(candidate, outcome, unambiguous)));
        Assert.False(candidate.TryApplyEvidence(Make.Evidence(candidate)));

        Assert.Equal(state, candidate.State);
        Assert.Equal(reason, candidate.Reason);
    }

    [Fact]
    public void A04_success_of_another_operation_is_ignored()
    {
        var candidate = Make.AwaitingEvidence(_clock);

        Assert.False(candidate.TryApplyEvidence(
            Make.Evidence(candidate) with { OperationId = Guid.NewGuid(), File = Make.Identity(2) }));

        Assert.Equal(CandidateState.AwaitingEvidence, candidate.State);
    }

    [Fact]
    public void A04_evidence_of_a_missed_operation_on_the_same_file_retains()
    {
        var candidate = Make.AwaitingEvidence(_clock);

        candidate.TryApplyEvidence(Make.Evidence(candidate) with { OperationId = Guid.NewGuid() });

        Assert.Equal(CandidateState.Unknown, candidate.State);
        Assert.Equal(ReasonCode.ConflictingEvidence, candidate.Reason);
    }

    [Fact]
    public void A12_lost_events_end_candidates_that_were_never_offered()
    {
        var epoch = new ObservationEpoch();
        var waiting = Make.AwaitingEvidence(_clock, 1, epoch);
        var eligible = Make.EligibleCandidate(_clock, 2, epoch);
        var success = Make.Evidence(waiting);

        epoch.Invalidate();

        Assert.False(waiting.TryApplyEvidence(success));
        Assert.Equal(ReasonCode.ObservationLost, waiting.Reason);
        Assert.Equal(CandidateState.Unknown, eligible.State);
        Assert.Equal(CandidateState.Eligible, Make.EligibleCandidate(_clock, 3, epoch).State);
    }

    [Fact]
    public void A04_success_for_another_file_retains()
    {
        var candidate = Make.AwaitingEvidence(_clock);

        candidate.TryApplyEvidence(Make.Evidence(candidate) with { File = Make.Identity(2) });

        Assert.Equal(CandidateState.Unknown, candidate.State);
        Assert.Equal(ReasonCode.FileChanged, candidate.Reason);
    }

    [Fact]
    public void A04_second_operation_on_the_same_file_retains()
    {
        var candidate = Make.AwaitingEvidence(_clock);
        var success = Make.Evidence(candidate);

        Assert.False(candidate.TryLinkExecution(candidate.OperationId!.Value, Make.Identity()));
        Assert.Equal(CandidateState.AwaitingEvidence, candidate.State);

        Assert.False(candidate.TryLinkExecution(Guid.NewGuid(), Make.Identity()));
        Assert.Equal(CandidateState.Unknown, candidate.State);
        Assert.Equal(ReasonCode.ConflictingEvidence, candidate.Reason);
        Assert.False(candidate.TryApplyEvidence(success));
    }

    [Fact]
    public void A10_file_replaced_before_execution_is_not_linked()
    {
        var candidate = new Candidate(CandidateKind.Installer, "x.msi", _clock, new ObservationEpoch().Stamp());
        Assert.True(candidate.TryMarkStable(Make.Identity()));

        Assert.False(candidate.TryLinkExecution(Guid.NewGuid(), Make.Identity(2)));

        Assert.Equal(CandidateState.Unknown, candidate.State);
        Assert.Equal(ReasonCode.FileChanged, candidate.Reason);
    }

    [Fact]
    public void Retain_cannot_be_used_to_make_a_candidate_eligible()
    {
        var candidate = Make.AwaitingEvidence(_clock);

        Assert.False(candidate.TryRetain(new(VerdictKind.Eligible, ReasonCode.VerifiedInstall)));

        Assert.Equal(CandidateState.AwaitingEvidence, candidate.State);
    }

    [Fact]
    public void A15_success_arriving_after_the_tracking_limit_is_not_eligible()
    {
        var candidate = Make.AwaitingEvidence(_clock);
        _clock.Advance(Candidate.MaxTracking);

        Assert.False(candidate.TryApplyEvidence(Make.Evidence(candidate)));

        Assert.Equal(CandidateState.Expired, candidate.State);
    }

    [Fact]
    public void Tracking_expires_at_the_limit_even_if_the_wall_clock_goes_back()
    {
        var candidate = Make.AwaitingEvidence(_clock);

        _clock.Advance(Candidate.MaxTracking - TimeSpan.FromTicks(1));
        Assert.Equal(CandidateState.AwaitingEvidence, candidate.State);
        _clock.Advance(TimeSpan.FromTicks(1));
        _clock.Now -= TimeSpan.FromDays(1);
        Assert.Equal(CandidateState.Expired, candidate.State);
    }

    [Theory]
    [InlineData("")]
    [InlineData("AB")]
    [InlineData("ZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZ")]
    public void Invalid_hash_is_rejected(string hash)
    {
        Assert.Throws<ArgumentException>(() => Make.Identity() with { Sha256 = hash });
        Assert.Throws<ArgumentException>(() => new FileIdentity(1, 1, 1, default, hash));
    }

    [Fact]
    public void Hash_case_does_not_affect_identity() =>
        Assert.Equal(Make.Identity(), Make.Identity() with { Sha256 = new string('a', 64) });

    [Fact]
    public void A12_candidate_built_from_an_event_received_before_a_loss_is_ended()
    {
        var epoch = new ObservationEpoch();
        var received = epoch.Stamp();
        epoch.Invalidate();

        var candidate = new Candidate(CandidateKind.Installer, "x.msi", _clock, received);

        Assert.False(candidate.TryMarkStable(Make.Identity()));
        Assert.Equal(ReasonCode.ObservationLost, candidate.Reason);
        Assert.False(default(EpochStamp).IsCurrent);
    }
}

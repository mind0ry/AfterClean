using AfterClean.Core.Approval;
using AfterClean.Core.Candidates;
using AfterClean.Core.Evidence;
using AfterClean.Core.Files;
using AfterClean.Core.Installers;
using AfterClean.Core.Tests.Fakes;

namespace AfterClean.Core.Tests.Approval;

public class SuggestionCoordinatorTests
{
    private readonly FakeClock _clock = new();
    private readonly FakeInspector _inspector = new();
    private readonly FakeProbe _probe = new();
    private readonly FakeRecycler _recycler = new();
    private readonly ObservationEpoch _epoch = new();
    private readonly SuggestionCoordinator _sut;

    public SuggestionCoordinatorTests() => _sut = Create();

    private SuggestionCoordinator Create(TimeSpan? timeout = null) => new(
        _clock,
        _inspector,
        new Dictionary<CandidateKind, ICompletionProbe> { [CandidateKind.Installer] = _probe },
        _recycler,
        timeout);

    private (Candidate Candidate, Suggestion Suggestion) Show(int id = 1)
    {
        var candidate = Make.EligibleCandidate(_clock, id, _epoch);
        Assert.True(_sut.Offer(candidate));
        var suggestion = _sut.ShowNext();
        Assert.NotNull(suggestion);
        return (candidate, suggestion);
    }

    [Fact]
    public void A02_eligible_candidate_gets_one_prompt_and_no_automatic_recycle()
    {
        var (candidate, suggestion) = Show();

        Assert.Equal(@"C:\fake\Downloads\app1.msi", suggestion.Path);
        Assert.Equal(CandidateState.Prompted, candidate.State);
        Assert.False(_sut.Offer(candidate));
        Assert.Null(_sut.ShowNext());
        Assert.Equal(0, _recycler.Calls);
    }

    [Fact]
    public void A03_candidates_that_are_not_eligible_are_never_shown()
    {
        Assert.False(_sut.Offer(Make.AwaitingEvidence(_clock)));
        Assert.Null(_sut.ShowNext());
    }

    [Fact]
    public async Task A08_keep_consumes_the_token_and_the_file_is_not_suggested_again()
    {
        var (candidate, suggestion) = Show();

        Assert.True(_sut.Keep(suggestion.Token));
        Assert.False(_sut.Keep(suggestion.Token));
        Assert.False((await _sut.ApproveAsync(suggestion.Token, default)).Accepted);

        Assert.Equal(CandidateState.Kept, candidate.State);
        Assert.False(_sut.Offer(Make.EligibleCandidate(_clock)));
        Assert.Null(_sut.ShowNext());
        Assert.Equal(0, _recycler.Calls);
    }

    [Fact]
    public async Task A08_expired_prompt_cannot_be_approved()
    {
        var (candidate, suggestion) = Show();
        _clock.Advance(SuggestionCoordinator.PromptLifetime);
        _clock.Now -= TimeSpan.FromDays(1);

        Assert.False((await _sut.ApproveAsync(suggestion.Token, default)).Accepted);

        Assert.Equal(CandidateState.Expired, candidate.State);
        Assert.Equal(0, _recycler.Calls);
    }

    [Fact]
    public async Task Unknown_token_is_refused_and_leaves_the_card_usable()
    {
        var (_, suggestion) = Show();

        Assert.False((await _sut.ApproveAsync(Guid.NewGuid(), default)).Accepted);
        Assert.False((await _sut.ApproveAsync(Guid.Empty, default)).Accepted);
        Assert.Equal(0, _recycler.Calls);

        Assert.True((await _sut.ApproveAsync(suggestion.Token, default)).Accepted);
    }

    [Fact]
    public async Task A09_explicit_approval_recycles_exactly_once()
    {
        var (candidate, suggestion) = Show();

        var result = await _sut.ApproveAsync(suggestion.Token, default);

        Assert.Equal(new ApprovalResult(true, CandidateState.Recycled, ReasonCode.RecycleSucceeded), result);
        Assert.Equal(CandidateState.Recycled, candidate.State);
        Assert.Equal(1, _recycler.Calls);
        Assert.Equal(candidate.Path, _recycler.LastPath);
        Assert.Equal(candidate.Identity, _recycler.LastExpected);
    }

    public static TheoryData<string> IdentityChanges => ["volume", "id", "size", "time", "hash"];

    [Theory]
    [MemberData(nameof(IdentityChanges))]
    public async Task A10_any_identity_change_keeps_the_file(string change)
    {
        var (candidate, suggestion) = Show();
        var original = Make.Identity();
        _inspector.Result = _ => Task.FromResult(FileInspection.Verified(change switch
        {
            "volume" => original with { VolumeSerial = 8 },
            "id" => original with { FileId = 99 },
            "size" => original with { Size = 1001 },
            "time" => original with { LastWriteUtc = original.LastWriteUtc.AddTicks(1) },
            _ => original with { Sha256 = new string('B', 64) },
        }));

        var result = await _sut.ApproveAsync(suggestion.Token, default);

        Assert.Equal(ReasonCode.FileChanged, result.Reason);
        Assert.Equal(CandidateState.RetainedError, candidate.State);
        Assert.Equal(0, _recycler.Calls);
    }

    [Fact]
    public async Task A10_unverifiable_file_or_failed_check_keeps_the_file()
    {
        var (_, first) = Show(1);
        _inspector.Result = _ => Task.FromResult(FileInspection.Rejected(FileStatus.HardLinked));
        Assert.Equal(ReasonCode.FileNotVerifiable, (await _sut.ApproveAsync(first.Token, default)).Reason);

        var (_, second) = Show(2);
        _inspector.Result = _ => throw new UnauthorizedAccessException();
        Assert.Equal(ReasonCode.RevalidationError, (await _sut.ApproveAsync(second.Token, default)).Reason);

        Assert.Equal(0, _recycler.Calls);
    }

    [Theory]
    [InlineData(CompletionStatus.Unknown)]
    [InlineData(CompletionStatus.Active)]
    public async Task A07_install_not_known_to_be_finished_keeps_the_file(CompletionStatus activity)
    {
        var (_, suggestion) = Show();
        _probe.Result = () => activity;

        Assert.Equal(ReasonCode.OperationStillActive, (await _sut.ApproveAsync(suggestion.Token, default)).Reason);
        Assert.Equal(0, _recycler.Calls);
    }

    [Theory]
    [InlineData(RecycleResult.IdentityMismatch, ReasonCode.FileChanged)]
    [InlineData(RecycleResult.Failed, ReasonCode.RecycleFailed)]
    [InlineData(RecycleResult.Cancelled, ReasonCode.RecycleCancelled)]
    [InlineData(RecycleResult.Unavailable, ReasonCode.RecycleUnavailable)]
    public async Task A11_unsuccessful_recycle_is_reported_and_not_retried(RecycleResult outcome, ReasonCode reason)
    {
        var (candidate, suggestion) = Show();
        _recycler.Result = () => Task.FromResult(outcome);

        Assert.Equal(reason, (await _sut.ApproveAsync(suggestion.Token, default)).Reason);
        Assert.False((await _sut.ApproveAsync(suggestion.Token, default)).Accepted);

        Assert.Equal(CandidateState.RetainedError, candidate.State);
        Assert.Equal(1, _recycler.Calls);
    }

    [Fact]
    public async Task A11_unclear_recycle_outcome_is_neither_success_nor_retained()
    {
        var (_, unclear) = Show();
        _recycler.Result = () => Task.FromResult(RecycleResult.Unknown);
        Assert.Equal(CandidateState.RecycleOutcomeUnknown, (await _sut.ApproveAsync(unclear.Token, default)).State);

        var (_, suggestion) = Show(2);
        _inspector.Result = _ => Task.FromResult(FileInspection.Verified(Make.Identity(2)));
        _recycler.Result = () => throw new IOException();

        var result = await _sut.ApproveAsync(suggestion.Token, default);

        Assert.Equal(CandidateState.RecycleOutcomeUnknown, result.State);
        Assert.Equal(ReasonCode.RecycleOutcomeUnknown, result.Reason);
        Assert.Equal(2, _recycler.Calls);
    }

    [Fact]
    public async Task A11_second_click_during_the_operation_does_nothing()
    {
        var (_, suggestion) = Show(1);
        Assert.True(_sut.Offer(Make.EligibleCandidate(_clock, 2)));
        var pending = new TaskCompletionSource<RecycleResult>();
        _recycler.Result = () => pending.Task;

        var first = _sut.ApproveAsync(suggestion.Token, default);
        Assert.False((await _sut.ApproveAsync(suggestion.Token, default)).Accepted);
        Assert.False(_sut.Keep(suggestion.Token));
        Assert.Null(_sut.ShowNext());

        pending.SetResult(RecycleResult.Recycled);
        Assert.Equal(CandidateState.Recycled, (await first).State);
        Assert.Equal(1, _recycler.Calls);
        Assert.NotNull(_sut.ShowNext());
    }

    [Fact]
    public async Task Cancellation_before_the_shell_call_keeps_the_file()
    {
        var (candidate, suggestion) = Show();

        await _sut.ApproveAsync(suggestion.Token, new CancellationToken(canceled: true));

        Assert.Equal(CandidateState.RetainedError, candidate.State);
        Assert.Equal(0, _recycler.Calls);
    }

    [Fact]
    public void A12_queue_is_bounded_and_overflow_keeps_the_file()
    {
        for (var id = 1; id <= SuggestionCoordinator.MaxPending; id++)
        {
            Assert.True(_sut.Offer(Make.EligibleCandidate(_clock, id)));
        }

        var overflow = Make.EligibleCandidate(_clock, 100);

        Assert.False(_sut.Offer(overflow));
        Assert.Equal(CandidateState.Kept, overflow.State);
        Assert.Equal(ReasonCode.PromptQueueFull, overflow.Reason);
    }

    [Fact]
    public void Candidate_that_expired_in_the_queue_is_not_shown()
    {
        var candidate = Make.EligibleCandidate(_clock);
        Assert.True(_sut.Offer(candidate));
        _clock.Advance(Candidate.MaxTracking);

        Assert.Null(_sut.ShowNext());
        Assert.Equal(CandidateState.Expired, candidate.State);
    }

    [Fact]
    public void Expired_queue_entry_does_not_block_a_later_install_of_the_same_file()
    {
        Assert.True(_sut.Offer(Make.EligibleCandidate(_clock)));
        _clock.Advance(Candidate.MaxTracking);

        Assert.True(_sut.Offer(Make.EligibleCandidate(_clock)));
        Assert.NotNull(_sut.ShowNext());
    }

    [Theory]
    [InlineData(InstallOutcome.RebootRequired, CandidateState.PendingReboot)]
    [InlineData(InstallOutcome.Failed, CandidateState.Failed)]
    public async Task A03_contradiction_after_eligibility_withdraws_queued_and_visible_cards(
        InstallOutcome late, CandidateState expected)
    {
        var (visible, suggestion) = Show(1);
        var queued = Make.EligibleCandidate(_clock, 2, _epoch);
        Assert.True(_sut.Offer(queued));

        Assert.True(visible.TryApplyEvidence(Make.Evidence(visible, late)));
        Assert.True(queued.TryApplyEvidence(Make.Evidence(queued, late)));

        Assert.False(_sut.IsCurrent(suggestion.Token));
        Assert.False((await _sut.ApproveAsync(suggestion.Token, default)).Accepted);
        Assert.Null(_sut.ShowNext());
        Assert.Equal(expected, visible.State);
        Assert.Equal(expected, queued.State);
        Assert.Equal(0, _recycler.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Contradiction_or_lost_events_during_revalidation_prevent_the_recycle(bool lostEvents)
    {
        var (candidate, suggestion) = Show();
        var inspection = new TaskCompletionSource<FileInspection>();
        _inspector.Result = _ => inspection.Task;
        var approval = _sut.ApproveAsync(suggestion.Token, default);

        if (lostEvents)
        {
            _epoch.Invalidate();
        }
        else
        {
            Assert.True(candidate.TryApplyEvidence(Make.Evidence(candidate, InstallOutcome.RebootRequired)));
        }

        inspection.SetResult(FileInspection.Verified(Make.Identity()));
        var result = await approval;

        Assert.Equal(lostEvents ? ReasonCode.ObservationLost : ReasonCode.RebootRequired, result.Reason);
        Assert.Equal(0, _recycler.Calls);
    }

    [Fact]
    public async Task A12_lost_events_end_the_visible_and_queued_candidates()
    {
        var (visible, suggestion) = Show(1);
        var queued = Make.EligibleCandidate(_clock, 2, _epoch);
        Assert.True(_sut.Offer(queued));

        _epoch.Invalidate();

        Assert.False((await _sut.ApproveAsync(suggestion.Token, default)).Accepted);
        Assert.Null(_sut.ShowNext());
        Assert.Equal(ReasonCode.ObservationLost, visible.Reason);
        Assert.Equal(ReasonCode.ObservationLost, queued.Reason);
        Assert.Equal(0, _recycler.Calls);
    }

    [Fact]
    public async Task Install_starting_during_inspection_keeps_the_file()
    {
        var (_, suggestion) = Show();
        var activity = CompletionStatus.Finished;
        _probe.Result = () => activity;
        _inspector.Result = _ =>
        {
            activity = CompletionStatus.Active;
            return Task.FromResult(FileInspection.Verified(Make.Identity()));
        };

        Assert.Equal(ReasonCode.OperationStillActive, (await _sut.ApproveAsync(suggestion.Token, default)).Reason);
        Assert.Equal(0, _recycler.Calls);
    }

    [Fact]
    public async Task Stalled_inspection_times_out_and_does_not_block_the_next_card()
    {
        var sut = Create(TimeSpan.FromMilliseconds(50));
        Assert.True(sut.Offer(Make.EligibleCandidate(_clock, 1)));
        Assert.True(sut.Offer(Make.EligibleCandidate(_clock, 2)));
        var stalled = new TaskCompletionSource<FileInspection>();
        _inspector.Result = _ => stalled.Task;

        var result = await sut.ApproveAsync(sut.ShowNext()!.Token, default);
        stalled.SetResult(FileInspection.Verified(Make.Identity()));

        Assert.Equal(ReasonCode.ApprovalTimedOut, result.Reason);
        Assert.Equal(CandidateState.RetainedError, result.State);
        Assert.NotNull(sut.ShowNext());
        Assert.Equal(0, _recycler.Calls);
    }

    [Fact]
    public async Task A11_parallel_clicks_recycle_at_most_once()
    {
        for (var id = 1; id <= 50; id++)
        {
            var current = id;
            _inspector.Result = _ => Task.FromResult(FileInspection.Verified(Make.Identity(current)));
            var (_, suggestion) = Show(id);
            var before = _recycler.Calls;

            var clicks = Enumerable.Range(0, 4)
                .Select(_ => Task.Run(() => _sut.ApproveAsync(suggestion.Token, default)));
            var keep = Task.Run(() => _sut.Keep(suggestion.Token));
            var results = await Task.WhenAll(clicks);
            var kept = await keep;

            // Exactly one of the competing decisions wins.
            Assert.Equal(1, results.Count(r => r.Accepted) + (kept ? 1 : 0));
            Assert.Equal(kept ? 0 : 1, _recycler.Calls - before);
        }
    }

    [Fact]
    public void A08_kept_file_is_asked_about_again_only_after_a_later_operation()
    {
        var (_, first) = Show();
        Assert.True(_sut.Keep(first.Token));

        _clock.Advance(SuggestionCoordinator.RememberFor - TimeSpan.FromTicks(1));
        Assert.False(_sut.Offer(Make.EligibleCandidate(_clock)));

        _clock.Advance(TimeSpan.FromTicks(1));
        Assert.True(_sut.Offer(Make.EligibleCandidate(_clock)));
    }

    [Theory]
    [InlineData(RecycleResult.Failed, ReasonCode.RecycleFailed, true)]
    [InlineData(RecycleResult.InUse, ReasonCode.FileInUse, true)]
    [InlineData(RecycleResult.Cancelled, ReasonCode.RecycleCancelled, false)]
    [InlineData(RecycleResult.Unavailable, ReasonCode.RecycleUnavailable, false)]
    [InlineData(RecycleResult.Unknown, ReasonCode.RecycleOutcomeUnknown, false)]
    [InlineData(RecycleResult.Recycled, ReasonCode.RecycleSucceeded, false)]
    public async Task A11_file_that_could_not_be_moved_may_be_suggested_again(
        RecycleResult result, ReasonCode reason, bool again)
    {
        _recycler.Result = () => Task.FromResult(result);
        var (_, suggestion) = Show();
        Assert.Equal(reason, (await _sut.ApproveAsync(suggestion.Token, default)).Reason);

        Assert.Equal(again, _sut.GetSuggested().Count == 0);
        Assert.Equal(again, _sut.Offer(Make.EligibleCandidate(_clock)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Contradiction_during_the_gateway_recheck_prevents_the_shell_call(bool lostEvents)
    {
        var (candidate, suggestion) = Show();
        _recycler.Recheck = () =>
        {
            if (lostEvents)
            {
                _epoch.Invalidate();
            }
            else
            {
                Assert.True(candidate.TryApplyEvidence(Make.Evidence(candidate, InstallOutcome.RebootRequired)));
            }

            return Task.CompletedTask;
        };

        var result = await _sut.ApproveAsync(suggestion.Token, default);

        Assert.Equal(lostEvents ? ReasonCode.ObservationLost : ReasonCode.RebootRequired, result.Reason);
        Assert.Equal(0, _recycler.Calls);
    }

    [Fact]
    public async Task Evidence_during_the_shell_call_does_not_hide_its_result()
    {
        var (candidate, suggestion) = Show();
        _recycler.Result = () =>
        {
            Assert.False(candidate.TryApplyEvidence(Make.Evidence(candidate, InstallOutcome.RebootRequired)));
            _epoch.Invalidate();
            return Task.FromResult(RecycleResult.Recycled);
        };

        Assert.Equal(CandidateState.Recycled, (await _sut.ApproveAsync(suggestion.Token, default)).State);
    }

    [Fact]
    public async Task Gateway_recheck_that_hangs_times_out_and_can_no_longer_commit()
    {
        var sut = Create(TimeSpan.FromMilliseconds(50));
        Assert.True(sut.Offer(Make.EligibleCandidate(_clock)));
        var hang = new TaskCompletionSource();
        _recycler.Recheck = () => hang.Task;

        var result = await sut.ApproveAsync(sut.ShowNext()!.Token, default).WaitAsync(TimeSpan.FromSeconds(20));
        hang.SetResult();
        await Task.Delay(50);

        Assert.Equal(ReasonCode.ApprovalTimedOut, result.Reason);
        Assert.Equal(0, _recycler.Calls);
    }

    [Fact]
    public async Task Slow_shell_call_is_awaited_past_the_limit_and_reported_truthfully()
    {
        var sut = Create(TimeSpan.FromMilliseconds(500));
        Assert.True(sut.Offer(Make.EligibleCandidate(_clock)));
        _recycler.Result = async () =>
        {
            await Task.Delay(900);
            return RecycleResult.Recycled;
        };

        Assert.Equal(CandidateState.Recycled, (await sut.ApproveAsync(sut.ShowNext()!.Token, default)).State);
    }

    [Fact]
    public async Task Time_passing_while_asleep_counts_toward_the_limit()
    {
        var (_, suggestion) = Show();
        _recycler.Recheck = () =>
        {
            _clock.Advance(SuggestionCoordinator.DefaultApprovalTimeout);
            return Task.CompletedTask;
        };

        Assert.Equal(ReasonCode.ApprovalTimedOut, (await _sut.ApproveAsync(suggestion.Token, default)).Reason);
        Assert.Equal(0, _recycler.Calls);
    }

    [Fact]
    public async Task Synchronously_blocking_inspector_is_also_timed_out()
    {
        var sut = Create(TimeSpan.FromMilliseconds(50));
        Assert.True(sut.Offer(Make.EligibleCandidate(_clock)));
        using var release = new ManualResetEventSlim();
        _inspector.Result = _ =>
        {
            release.Wait(TimeSpan.FromSeconds(10));
            return Task.FromResult(FileInspection.Rejected(FileStatus.Error));
        };
        var token = sut.ShowNext()!.Token;

        var result = await Task.Run(() => sut.ApproveAsync(token, default));
        Assert.False(release.IsSet);
        release.Set();

        Assert.Equal(ReasonCode.ApprovalTimedOut, result.Reason);
        Assert.Equal(0, _recycler.Calls);
    }

    [Fact]
    public async Task Cancellation_during_inspection_keeps_the_file()
    {
        var (candidate, suggestion) = Show();
        using var cancel = new CancellationTokenSource();
        var inspection = new TaskCompletionSource<FileInspection>();
        _inspector.Result = _ => inspection.Task;

        var approval = _sut.ApproveAsync(suggestion.Token, cancel.Token);
        cancel.Cancel();
        Assert.Equal(ReasonCode.ApprovalCancelled, (await approval).Reason);
        inspection.SetResult(FileInspection.Verified(Make.Identity()));

        Assert.Equal(CandidateState.RetainedError, candidate.State);
        Assert.Equal(0, _recycler.Calls);
    }

    [Fact]
    public async Task File_check_refusal_reports_its_cause()
    {
        var (_, suggestion) = Show();
        _inspector.Result = _ => Task.FromResult(FileInspection.Rejected(FileStatus.HardLinked));

        Assert.Equal(FileStatus.HardLinked, (await _sut.ApproveAsync(suggestion.Token, default)).FileStatus);
    }

    [Fact]
    public void Second_candidate_for_a_queued_file_is_refused()
    {
        Assert.True(_sut.Offer(Make.EligibleCandidate(_clock)));

        var duplicate = Make.EligibleCandidate(_clock);

        Assert.False(_sut.Offer(duplicate));
        Assert.Equal(ReasonCode.AlreadySuggested, duplicate.Reason);
    }

    [Fact]
    public void Remembered_files_are_bounded_and_the_oldest_is_dropped_first()
    {
        for (var id = 1; id <= SuggestionCoordinator.MaxRemembered + 1; id++)
        {
            Assert.True(_sut.Keep(Show(id).Suggestion.Token));
            _clock.Advance(TimeSpan.FromMilliseconds(1));
        }

        Assert.False(_sut.Offer(Make.EligibleCandidate(_clock, 2)));
        Assert.True(_sut.Offer(Make.EligibleCandidate(_clock, 1)));
    }

    [Theory]
    [InlineData(RecycleResult.Unavailable, CandidateState.RetainedError, ReasonCode.RecycleUnavailable)]
    [InlineData(RecycleResult.IdentityMismatch, CandidateState.RetainedError, ReasonCode.FileChanged)]
    [InlineData(RecycleResult.Recycled, CandidateState.RecycleOutcomeUnknown, ReasonCode.RecycleOutcomeUnknown)]
    public async Task A11_gateway_results_without_a_commit(
        RecycleResult result, CandidateState state, ReasonCode reason)
    {
        var (_, suggestion) = Show();
        _recycler.BeforeCommit = result;

        Assert.Equal(new(true, state, reason), await _sut.ApproveAsync(suggestion.Token, default));
        Assert.Equal(0, _recycler.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Bad_cancellation_callback_in_an_adapter_does_not_affect_the_timeout(bool blocks)
    {
        var inspector = new CallbackInspector(blocks);
        var sut = new SuggestionCoordinator(
            _clock,
            inspector,
            new Dictionary<CandidateKind, ICompletionProbe> { [CandidateKind.Installer] = _probe },
            _recycler,
            TimeSpan.FromMilliseconds(50));
        Assert.True(sut.Offer(Make.EligibleCandidate(_clock)));

        var result = await sut.ApproveAsync(sut.ShowNext()!.Token, default).WaitAsync(TimeSpan.FromSeconds(20));
        inspector.Release.Set();

        Assert.Equal(CandidateState.RetainedError, result.State);
        Assert.Equal(ReasonCode.ApprovalTimedOut, result.Reason);
    }

    [Fact]
    public async Task A04_second_operation_withdraws_a_visible_card()
    {
        var (candidate, suggestion) = Show();

        Assert.False(candidate.TryLinkExecution(Guid.NewGuid(), Make.Identity()));

        Assert.False((await _sut.ApproveAsync(suggestion.Token, default)).Accepted);
        Assert.Equal(ReasonCode.ConflictingEvidence, candidate.Reason);
    }

    private sealed class CallbackInspector(bool blocks) : IFileInspector
    {
        public ManualResetEventSlim Release { get; } = new();

        public async Task<FileInspection> InspectAsync(string path, CancellationToken cancellationToken)
        {
            using var registration = cancellationToken.Register(() =>
            {
                if (!blocks)
                {
                    throw new InvalidOperationException();
                }

                Release.Wait(TimeSpan.FromSeconds(30));
            });
            await Task.Run(() => Release.Wait(TimeSpan.FromSeconds(30)), CancellationToken.None);
            return FileInspection.Rejected(FileStatus.Error);
        }
    }

    [Fact]
    public void A08_expired_card_is_not_shown_again_but_a_new_operation_asks()
    {
        Show();
        _clock.Advance(SuggestionCoordinator.PromptLifetime);

        Assert.Null(_sut.ShowNext());
        Assert.True(_sut.Offer(Make.EligibleCandidate(_clock)));
    }
}

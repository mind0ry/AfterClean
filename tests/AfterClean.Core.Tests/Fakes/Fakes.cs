using System.Diagnostics;
using AfterClean.Core.Approval;
using AfterClean.Core.Candidates;
using AfterClean.Core.Evidence;
using AfterClean.Core.Files;
using AfterClean.Core.Installers;

namespace AfterClean.Core.Tests.Fakes;

internal sealed class FakeClock : TimeProvider
{
    private long _ticks = 1;

    /// <summary>Wall clock only; users can change it in either direction.</summary>
    public DateTimeOffset Now { get; set; } = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public void Advance(TimeSpan by)
    {
        _ticks += by.Ticks;
        Now += by;
    }

    public override DateTimeOffset GetUtcNow() => Now;

    public override long GetTimestamp() => _ticks;
}

/// <summary>Real time plus an offset, so that waiting can be skipped.</summary>
internal sealed class OffsetClock : TimeProvider
{
    public TimeSpan Offset { get; set; }

    public override DateTimeOffset GetUtcNow() => System.GetUtcNow() + Offset;

    public override long GetTimestamp() =>
        Stopwatch.GetTimestamp() + (long)(Offset.TotalSeconds * Stopwatch.Frequency);
}

internal sealed class FakeInspector : IFileInspector
{
    public Func<string, Task<FileInspection>> Result { get; set; } =
        _ => Task.FromResult(FileInspection.Verified(Make.Identity()));

    public Task<FileInspection> InspectAsync(string path, CancellationToken cancellationToken) => Result(path);
}

internal sealed class FakeProbe : ICompletionProbe
{
    public Func<CompletionStatus> Result { get; set; } = () => CompletionStatus.Finished;

    public Task<CompletionStatus> GetStatusAsync(Candidate candidate, CancellationToken cancellationToken) =>
        Task.FromResult(Result());
}

internal sealed class FakeRecycler : IRecycleGateway
{
    private int _calls;

    /// <summary>Simulated shell calls, which only happen after a successful commit.</summary>
    public int Calls => _calls;
    /// <summary>When set, the gateway stops here and never asks to commit.</summary>
    public RecycleResult? BeforeCommit { get; set; }
    public Func<Task> Recheck { get; set; } = () => Task.CompletedTask;
    public string? LastPath { get; private set; }
    public FileIdentity? LastExpected { get; private set; }
    public Func<Task<RecycleResult>> Result { get; set; } = () => Task.FromResult(RecycleResult.Recycled);

    public async Task<RecycleResult> RecycleAsync(
        string path, FileIdentity expected, Func<bool> tryCommit, CancellationToken cancellationToken)
    {
        await Recheck();
        if (BeforeCommit is { } early)
        {
            return early;
        }

        if (!tryCommit())
        {
            return RecycleResult.NotCommitted;
        }

        Interlocked.Increment(ref _calls);
        LastPath = path;
        LastExpected = expected;
        return await Result();
    }
}

internal static class Make
{
    public static FileIdentity Identity(int id = 1) =>
        new(7, (UInt128)id, 1000, new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), new string('A', 64));

    public static InstallEvidence Evidence(
        Candidate candidate, InstallOutcome outcome = InstallOutcome.VerifiedSuccess, bool unambiguous = true) =>
        new(candidate.OperationId!.Value, candidate.Identity, true, true, outcome, unambiguous);

    public static Candidate AwaitingEvidence(TimeProvider clock, int id = 1, ObservationEpoch? epoch = null)
    {
        var candidate = new Candidate(
            CandidateKind.Installer, $@"C:\fake\Downloads\app{id}.msi", clock, (epoch ?? new()).Stamp());
        Assert.True(candidate.TryMarkStable(Identity(id)));
        Assert.True(candidate.TryLinkExecution(Guid.NewGuid(), Identity(id)));
        Assert.True(candidate.TryAwaitEvidence());
        return candidate;
    }

    public static Candidate EligibleCandidate(TimeProvider clock, int id = 1, ObservationEpoch? epoch = null)
    {
        var candidate = AwaitingEvidence(clock, id, epoch);
        Assert.True(candidate.TryApplyEvidence(Evidence(candidate)));
        Assert.Equal(CandidateState.Eligible, candidate.State);
        return candidate;
    }
}

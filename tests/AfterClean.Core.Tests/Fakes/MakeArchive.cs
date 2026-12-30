using AfterClean.Core.Archives;
using AfterClean.Core.Candidates;
using AfterClean.Core.Evidence;

namespace AfterClean.Core.Tests.Fakes;

internal static class MakeArchive
{
    public const string Destination = @"C:\fake\Downloads\photos";

    public static ExtractionEvidence Evidence(Guid operationId, int id = 1) => new(
        operationId,
        Make.Identity(id),
        ExactEligibleFile: true,
        ConfirmedSingleMatch: true,
        ConfirmedDestinationInScope: true,
        ConfirmedSettled: true,
        new(ListingStatus.Complete, [new("a/One.txt", 10, 0x11), new("empty.txt", 0, 0)]),
        Destination,
        [new(@"a\one.txt", 10, 0x11, true), new("empty.txt", 0, 0, true)]);

    public static Candidate AwaitingEvidence(TimeProvider clock, int id = 1)
    {
        var candidate = new Candidate(CandidateKind.Archive, $@"C:\fake\Downloads\photos{id}.zip", clock, new ObservationEpoch().Stamp());
        Assert.True(candidate.TryMarkStable(Make.Identity(id)));
        Assert.True(candidate.TryLinkExecution(Guid.NewGuid(), Make.Identity(id)));
        Assert.True(candidate.TryAwaitEvidence());
        return candidate;
    }

    public static Candidate EligibleCandidate(TimeProvider clock, int id = 1)
    {
        var candidate = AwaitingEvidence(clock, id);
        Assert.True(candidate.TryApplyEvidence(Evidence(candidate.OperationId!.Value, id)));
        Assert.Equal(CandidateState.Eligible, candidate.State);
        return candidate;
    }
}

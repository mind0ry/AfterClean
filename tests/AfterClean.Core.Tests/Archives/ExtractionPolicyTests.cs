using AfterClean.Core.Archives;
using AfterClean.Core.Evidence;
using AfterClean.Core.Tests.Fakes;

namespace AfterClean.Core.Tests.Archives;

public class ExtractionPolicyTests
{
    private static ExtractionEvidence Full => MakeArchive.Evidence(Guid.NewGuid());

    private static void AssertVerdict(ExtractionEvidence evidence, VerdictKind kind, ReasonCode reason) =>
        Assert.Equal(new Verdict(kind, reason), evidence.Evaluate());

    private static ExtractionEvidence WithEntries(params ArchiveEntry[] entries) =>
        Full with { Listing = new(ListingStatus.Complete, entries) };

    [Fact]
    public void Z01_complete_matching_extraction_is_eligible() =>
        AssertVerdict(Full, VerdictKind.Eligible, ReasonCode.VerifiedExtraction);

    [Fact]
    public void Z01_other_files_in_the_destination_do_not_matter() => AssertVerdict(
        Full with { Extracted = [.. Full.Extracted, new("unrelated.txt", 1, 1, false)] },
        VerdictKind.Eligible,
        ReasonCode.VerifiedExtraction);

    [Fact]
    public void Z02_any_missing_file_is_a_partial_extraction()
    {
        foreach (var missing in Full.Extracted)
        {
            AssertVerdict(
                Full with { Extracted = [.. Full.Extracted.Where(f => f != missing)] },
                VerdictKind.Failed,
                ReasonCode.ExtractionIncomplete);
        }

        AssertVerdict(Full with { Extracted = [] }, VerdictKind.Failed, ReasonCode.ExtractionIncomplete);
    }

    [Fact]
    public void Z02_wrong_size_or_content_is_a_failed_extraction()
    {
        var first = Full.Extracted.First();
        foreach (var damaged in new[] { first with { Size = first.Size - 1 }, first with { Crc32 = first.Crc32 + 1 } })
        {
            AssertVerdict(
                Full with { Extracted = [damaged, .. Full.Extracted.Skip(1)] },
                VerdictKind.Failed,
                ReasonCode.ExtractionMismatch);
        }
    }

    [Fact]
    public void Z03_only_a_complete_listing_is_accepted()
    {
        foreach (var status in Enum.GetValues<ListingStatus>().Append((ListingStatus)99))
        {
            var evidence = Full with { Listing = Full.Listing with { Status = status } };
            Assert.Equal(status == ListingStatus.Complete, evidence.Evaluate().MayPrompt);
        }
    }

    [Fact]
    public void Z03_unverifiable_contents_are_unknown()
    {
        ExtractionEvidence[] cases =
        [
            WithEntries(),
            WithEntries(new ArchiveEntry("a.txt", 10, null)),
            WithEntries(new ArchiveEntry("a.txt", -1, 1)),
            WithEntries(new("a.txt", ArchiveListing.MaxTotalBytes, 1), new("b.txt", 1, 1)),
            WithEntries(new("a.txt", long.MaxValue, 1), new("b.txt", long.MaxValue, 1)),
            WithEntries([.. Enumerable.Range(0, ArchiveListing.MaxFiles + 1).Select(i => new ArchiveEntry($"{i}", 0, 0))]),
        ];

        Assert.All(cases, c => AssertVerdict(c, VerdictKind.Unknown, ReasonCode.ArchiveNotVerifiable));
    }

    [Fact]
    public void Z04_unsafe_or_duplicate_names_are_unknown()
    {
        var safe = Full.Listing.Files;

        AssertVerdict(
            WithEntries([.. safe, new("../evil.txt", 1, 1)]), VerdictKind.Unknown, ReasonCode.ArchiveNotVerifiable);
        AssertVerdict(
            WithEntries([.. safe, safe[0] with { Path = safe[0].Path.ToUpperInvariant() }]),
            VerdictKind.Unknown,
            ReasonCode.ArchiveNotVerifiable);
    }

    [Fact]
    public void Z05_unconfirmed_circumstances_are_never_eligible()
    {
        AssertVerdict(Full with { ExactEligibleFile = false }, VerdictKind.Excluded, ReasonCode.FileNotEligible);
        AssertVerdict(Full with { ConfirmedSingleMatch = false }, VerdictKind.Unknown, ReasonCode.ExtractionNotLinked);
        AssertVerdict(Full with { Destination = null }, VerdictKind.Unknown, ReasonCode.ExtractionNotLinked);
        AssertVerdict(Full with { ConfirmedSettled = false }, VerdictKind.Unknown, ReasonCode.ExtractionNotSettled);
        AssertVerdict(
            Full with { Extracted = [.. Full.Extracted, Full.Extracted.First()] },
            VerdictKind.Unknown,
            ReasonCode.ConflictingEvidence);
    }

    [Fact]
    public void Z05_file_that_existed_before_the_session_is_not_proof()
    {
        var old = Full.Extracted.First() with { CreatedInSession = false };

        AssertVerdict(
            Full with { Extracted = [old, .. Full.Extracted.Skip(1)] },
            VerdictKind.Unknown,
            ReasonCode.ExtractionNotLinked);
    }

    [Fact]
    public void Z03_unknown_or_inconsistent_size_is_not_treated_as_an_empty_file()
    {
        AssertVerdict(
            WithEntries(new ArchiveEntry("empty.txt", null, 0)),
            VerdictKind.Unknown,
            ReasonCode.ArchiveNotVerifiable);
        AssertVerdict(
            WithEntries(new ArchiveEntry("empty.txt", 0, 5)), VerdictKind.Unknown, ReasonCode.ArchiveNotVerifiable);
    }

    [Fact]
    public void Z04_destination_not_confirmed_inside_downloads_is_unknown() => AssertVerdict(
        Full with { ConfirmedDestinationInScope = false }, VerdictKind.Unknown, ReasonCode.DestinationOutOfScope);

    [Fact]
    public void Separator_style_of_extracted_paths_does_not_matter() => AssertVerdict(
        Full with { Extracted = [.. Full.Extracted.Select(f => f with { RelativePath = f.RelativePath.Replace('\\', '/') })] },
        VerdictKind.Eligible,
        ReasonCode.VerifiedExtraction);
}

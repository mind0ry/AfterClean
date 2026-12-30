using AfterClean.Core.Approval;
using AfterClean.Core.Candidates;
using AfterClean.Core.Evidence;
using AfterClean.Core.Files;
using AfterClean.Core.Presentation;

namespace AfterClean.Core.Tests.Presentation;

public class TextsTests
{
    private const string Downloads = @"C:\fake\Downloads";

    [Fact]
    public void A02_installer_card_has_product_file_size_and_folder()
    {
        var text = Texts.ForCard(
            new(Guid.NewGuid(), CandidateKind.Installer, Downloads + @"\sub\app.msi", 5 * 1024 * 1024, "제품", null));

        Assert.Equal("설치가 완료되었습니다", text.Title);
        Assert.Equal(
            [("제품", "제품"), ("파일", "app.msi"), ("용량", "5 MB"), ("위치", Downloads + @"\sub")], text.Lines);
    }

    [Fact]
    public void A02_probable_install_is_not_called_complete()
    {
        var text = Texts.ForCard(new(
            Guid.NewGuid(), CandidateKind.Installer, Downloads + @"\a.exe", 1, "제품", null, IsProbable: true));

        Assert.Equal("설치된 것으로 보입니다. 원본을 정리할까요?", text.Title);
    }

    [Fact]
    public void Z01_archive_card_has_name_size_and_destination()
    {
        var text = Texts.ForCard(
            new(Guid.NewGuid(), CandidateKind.Archive, Downloads + @"\a.zip", 1536, null, Downloads + @"\a"));

        Assert.Equal("압축 해제가 완료되었습니다", text.Title);
        Assert.Equal(
            [("원본 파일", "a.zip"), ("용량", "1.5 KB"), ("원본 위치", Downloads), ("압축 해제 경로", Downloads + @"\a")], text.Lines);
    }

    [Fact]
    public void Characters_that_disguise_a_name_are_removed()
    {
        var text = Texts.ForCard(
            new(Guid.NewGuid(), CandidateKind.Archive, Downloads + "\\a\u202Egpj.zip", 1, null, Downloads + "\\b\u2066\u200F\n"));

        Assert.Equal("agpj.zip", text.Lines[0].Value);
        Assert.Equal(Downloads + @"\b", text.Lines[3].Value);
        Assert.Equal("한글 😀", Texts.Clean("한글 😀"));
    }

    [Fact]
    public void Every_reason_and_state_has_its_own_text()
    {
        Assert.All(
            Enum.GetValues<ReasonCode>().Where(r => r != ReasonCode.None),
            r => Assert.NotEqual(Texts.Describe(ReasonCode.None), Texts.Describe(r)));
        var texts = Enum.GetValues<ReasonCode>().Select(Texts.Describe).ToList();
        Assert.Equal(texts.Count, texts.Distinct().Count());
        Assert.All(Enum.GetValues<CandidateState>(), s => Assert.NotEmpty(Texts.Describe(s)));
    }

    [Theory]
    [InlineData(CandidateState.Recycled, ReasonCode.RecycleSucceeded, true)]
    [InlineData(CandidateState.RecycleOutcomeUnknown, ReasonCode.RecycleOutcomeUnknown, false)]
    [InlineData(CandidateState.RetainedError, ReasonCode.RecycleFailed, false)]
    public void Only_a_real_success_is_reported_as_moved(CandidateState state, ReasonCode reason, bool moved) =>
        Assert.Equal(moved, Texts.ForResult(new(true, state, reason)) == "휴지통으로 옮겼습니다.");

    [Fact]
    public void Kept_file_and_unknown_outcome_are_not_mixed_up()
    {
        Assert.Contains("그대로", Texts.ForResult(new(true, CandidateState.RetainedError, ReasonCode.FileChanged)));
        Assert.Contains("사용 중", Texts.ForResult(
            new(true, CandidateState.RetainedError, ReasonCode.FileNotVerifiable, FileStatus.InUse)));
        Assert.DoesNotContain("그대로", Texts.UnknownResult);
        Assert.Contains("옮기지 않았습니다", Texts.ForResult(ApprovalResult.NotPending));
    }
}

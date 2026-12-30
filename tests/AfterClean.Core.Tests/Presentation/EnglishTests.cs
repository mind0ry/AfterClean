using System.Globalization;
using System.Text.RegularExpressions;
using AfterClean.App;
using AfterClean.Core.Approval;
using AfterClean.Core.Candidates;
using AfterClean.Core.Evidence;
using AfterClean.Core.Files;
using AfterClean.Core.Presentation;
using AfterClean.Core.Storage;
using AfterClean.Core.Tests.App;

namespace AfterClean.Core.Tests.Presentation;

/// <summary>The language is set for the whole process, so these never run beside other tests.</summary>
[CollectionDefinition(nameof(EnglishTests), DisableParallelization = true)]
public class EnglishCollection;

[Collection(nameof(EnglishTests))]
public sealed class EnglishTests : IDisposable
{
    private static readonly CultureInfo Korean = new("ko-KR");

    public EnglishTests() => Texts.SetLanguage("en", Korean);

    public void Dispose() => Texts.SetLanguage("ko", Korean);

    [Theory]
    [InlineData(null, "ko-KR", false)]
    [InlineData(null, "en-US", true)]
    [InlineData(null, "ja-JP", true)]
    [InlineData("ko", "en-US", false)]
    [InlineData("en", "ko-KR", true)]
    [InlineData("damaged", "ko-KR", false)]
    public void Setting_wins_over_the_language_of_Windows(string? setting, string windows, bool english)
    {
        Texts.SetLanguage(setting, new(windows));
        Assert.Equal(english, Texts.IsEnglish);
    }

    [Theory]
    [InlineData(new[] { "--language", "ko" }, "ko")]
    [InlineData(new[] { "--language", "en" }, "en")]
    [InlineData(new[] { "--language", "xx" }, null)]
    [InlineData(new[] { "--language" }, null)]
    [InlineData(new string[0], null)]
    public void Language_of_the_setup_wizard_is_accepted(string[] args, string? expected) =>
        Assert.Equal(expected, Program.GetLanguage(args));

    [Fact]
    public void Every_text_is_translated_and_distinct()
    {
        var reasons = Enum.GetValues<ReasonCode>().Select(Texts.Describe).ToList();
        Assert.Equal(reasons.Count, reasons.Distinct().Count());
        var results = Enum.GetValues<FileStatus>()
            .Select(s => Texts.ForResult(new(true, CandidateState.RetainedError, ReasonCode.FileNotVerifiable, s)));
        Assert.All(
            [
                .. reasons, .. results, .. Enum.GetValues<CandidateState>().Select(Texts.Describe),
                .. Enum.GetValues<FileStatus>().Select(Texts.DescribeFolder),
                Texts.ForResult(ApprovalResult.NotPending), Texts.FormatSize(1), Texts.Keep, Texts.Recycle,
            ],
            AssertEnglish);
    }

    [Fact]
    public void A02_cards_are_english_and_a_probable_install_is_not_called_complete()
    {
        const string path = @"C:\fake\Downloads\a.exe";
        var probable = Texts.ForCard(new(Guid.NewGuid(), CandidateKind.Installer, path, 1, "Tool", null, IsProbable: true));
        var verified = Texts.ForCard(new(Guid.NewGuid(), CandidateKind.Installer, path, 1, "Tool", null));
        var archive = Texts.ForCard(new(Guid.NewGuid(), CandidateKind.Archive, path, 1, null, path));

        Assert.Equal("This seems to be installed. Clean up the original?", probable.Title);
        Assert.Equal("Installation is complete", verified.Title);
        Assert.Equal("Extraction is complete", archive.Title);
        Assert.All(probable.Lines.Concat(archive.Lines), l => AssertEnglish(l.Label));
    }

    [Fact]
    public void Windows_are_english_and_the_language_is_returned() => FormTests.OnSta(() =>
    {
        using var settings = new SettingsForm([@"C:\d"], new(Language: "ko"), false, _ => null);
        using var history = new HistoryForm(
            [new(DateTimeOffset.UnixEpoch, CandidateKind.Installer, "a.exe", CandidateState.Unknown, ReasonCode.OutcomeUnknown)]);
        using var empty = new HistoryForm([]);
        Assert.All(
            new Form[] { settings, history, empty }.SelectMany(AllTexts).Where(t => t is not "언어 / Language" and not "한국어"),
            AssertEnglish);

        Assert.True(settings.TrySave());
        Assert.Equal("ko", settings.Choice!.Language);
    });

    private static void AssertEnglish(string text)
    {
        Assert.NotEmpty(text);
        Assert.DoesNotMatch(new Regex("[가-힣]"), text);
    }

    private static IEnumerable<string> AllTexts(Control control)
    {
        var own = control switch
        {
            ListView list => list.Columns.Cast<ColumnHeader>().Select(c => c.Text)
                .Concat(list.Items.Cast<ListViewItem>().SelectMany(i => i.SubItems.Cast<ListViewItem.ListViewSubItem>()).Select(s => s.Text)),
            ComboBox box => box.Items.Cast<string>(),
            _ => [control.Text],
        };
        return own.Where(t => t.Length > 0).Concat(control.Controls.Cast<Control>().SelectMany(AllTexts));
    }
}

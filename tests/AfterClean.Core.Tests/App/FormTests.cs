using System.Runtime.ExceptionServices;
using AfterClean.App;
using AfterClean.Core.Approval;
using AfterClean.Core.Candidates;
using AfterClean.Core.Evidence;
using AfterClean.Core.Presentation;
using AfterClean.Core.Storage;

namespace AfterClean.Core.Tests.App;

/// <summary>Drives the forms without showing them.</summary>
public class FormTests
{
    private static readonly CardText Text = new("제목", [("파일", "a&b.msi")]);

    private int _kept;
    private int _approved;
    private bool _current = true;
    private TaskCompletionSource<ApprovalResult> _result = new();

    private CardForm Create() => new(
        Text,
        () => _current,
        () => _kept++,
        () =>
        {
            _approved++;
            return _result.Task;
        });

    [Fact]
    public void A08_closing_the_card_keeps_the_file() => OnSta(() =>
    {
        using var card = Create();
        card.CreateControl();
        _ = card.Handle;
        card.Close();

        Assert.Equal((1, 0), (_kept, _approved));
    });

    [Fact]
    public void A09_recycle_needs_a_deliberate_click_and_works_once() => OnSta(() =>
    {
        using var card = Create();
        _ = card.ApproveAsync();
        Assert.Equal(0, _approved); // Too early: the card has only just appeared.

        card.Tick();
        Assert.True(card.CanRecycle);
        Assert.Null(card.AcceptButton);
        Assert.NotEqual("휴지통으로 이동", card.ActiveControl?.Text);
        var first = card.ApproveAsync();
        _ = card.ApproveAsync();
        Assert.Equal(1, _approved);
        Assert.False(card.CanRecycle);

        _result.SetResult(new(true, CandidateState.Recycled, ReasonCode.RecycleSucceeded));
        Assert.True(first.IsCompletedSuccessfully);
        Assert.Equal("휴지통으로 옮겼습니다.", card.Status);
        Assert.Equal(0, _kept);
    });

    [Fact]
    public void A11_unexpected_error_claims_nothing() => OnSta(() =>
    {
        using var card = Create();
        card.Tick();
        _result.SetException(new InvalidOperationException());
        _ = card.ApproveAsync();

        Assert.Equal(Texts.UnknownResult, card.Status);
        Assert.False(card.CanRecycle);
    });

    [Fact]
    public void A08_withdrawn_card_closes_without_a_decision() => OnSta(() =>
    {
        using var card = Create();
        _ = card.Handle;
        _current = false;
        card.Tick();

        Assert.True(card.IsDisposed);
        Assert.Equal((0, 0), (_kept, _approved));
    });

    [Fact]
    public void Z07_settings_return_each_choice_and_refuse_a_bad_folder() => OnSta(() =>
    {
        string? error = "나쁜 폴더";
        using var form = new SettingsForm([], new(null, true, false), false, _ => error);
        Assert.False(form.TryAdd(@"C:\d\sub"));
        Assert.Equal(error, form.Error);
        Assert.False(form.TrySave());
        Assert.Null(form.Choice);

        error = null;
        Assert.True(form.TryAdd(@"C:\d\sub"));
        Assert.True(form.TryAdd(@"C:\d2"));
        Assert.True(form.TryAdd(@"C:\d\")); // replaces the folder inside it
        Assert.False(form.TryAdd(@"C:\D\other"));
        form.RemoveSelected(); // nothing is selected
        Assert.True(form.TrySave());
        Assert.Equal([@"C:\d2", @"C:\d"], form.Choice!.Folders);
        Assert.Equal((true, false, false), (form.Choice.NotifyInstallers, form.Choice.NotifyArchives, form.Choice.Startup));
    });

    [Fact]
    public void History_shows_kept_files_with_the_reason() => OnSta(() =>
    {
        using var form = new HistoryForm(
            [new(DateTimeOffset.UnixEpoch, CandidateKind.Archive, "a.zip", CandidateState.Unknown, ReasonCode.ExtractionNotLinked)]);
        var list = Assert.Single(form.Controls.OfType<ListView>());
        Assert.Equal("a.zip", list.Items[0].SubItems[2].Text);
        Assert.Equal(Texts.Describe(ReasonCode.ExtractionNotLinked), list.Items[0].SubItems[4].Text);
    });

    internal static void OnSta(Action action)
    {
        ExceptionDispatchInfo? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception e)
            {
                error = ExceptionDispatchInfo.Capture(e);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        error?.Throw();
    }
}

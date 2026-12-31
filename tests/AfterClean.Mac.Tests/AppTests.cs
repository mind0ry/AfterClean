using System.Globalization;
using AfterClean.Core.Approval;
using AfterClean.Core.Candidates;
using AfterClean.Core.Evidence;
using AfterClean.Core.Presentation;
using AfterClean.Core.Storage;
using AfterClean.Mac.App;
using AfterClean.Mac.Files;
using AfterClean.Mac.Recycling;

namespace AfterClean.Mac.Tests;

public sealed class AppTests : IDisposable
{
    private readonly TempFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    private sealed class FakeUi : IUi, ITrash, IStartupRegistration
    {
        public List<(string Window, object? View)> Shown { get; } = [];
        public bool HasQuit { get; private set; }
        public bool Startup { get; private set; }

        public T Last<T>() => Shown.Select(s => s.View).OfType<T>().Last();
        public void Show(string window, object? view) => Shown.Add((window, view));
        public void Quit() => HasQuit = true;
        public bool TryMove(string path) => throw new InvalidOperationException();
        public bool IsEnabled() => Startup;
        public bool IsUsedByOther() => false;
        public bool TrySet(bool enabled)
        {
            Startup = enabled;
            return true;
        }
    }

    private (MacApp App, FakeUi Ui) Create()
    {
        SynchronizationContext.SetSynchronizationContext(new());
        var ui = new FakeUi();
        return (new(_temp.Outside, ui, ui, ui, new(_temp.Outside, TimeProvider.System), CultureInfo.GetCultureInfo("ko")), ui);
    }

    [Fact]
    public async Task FirstStart_AsksBeforeWatchingAndKeepsStartupOff()
    {
        var (app, ui) = Create();
        await app.HandleAsync(new("ready"));

        Assert.Equal(MacFolder.GetDefaults(), ui.Last<SettingsView>().Folders);
        Assert.False(ui.Last<SettingsView>().Startup);
        Assert.False(ui.Last<MenuView>().Items.Single(i => i.Type == "pause").Enabled); // nothing is watched

        await app.HandleAsync(new("settingsClosed"));
        await app.HandleAsync(new("save")); // too late
        Assert.False(File.Exists(_temp.Outside + "/settings.json"));

        await app.HandleAsync(new("quit"));
        Assert.True(ui.HasQuit);
    }

    [Fact]
    public async Task Settings_FoldersOutsideHomeAndEmptyListAreRefused()
    {
        var (app, ui) = Create();
        await app.HandleAsync(new("ready"));
        await app.HandleAsync(new("addFolder", _temp.Root, Startup: true, Language: 2));
        var view = ui.Last<SettingsView>();
        Assert.NotEqual("", view.Error);
        Assert.Equal((3, true, 2), (view.Folders.Count, view.Startup, view.Language));

        for (var i = 0; i < 3; i++)
        {
            await app.HandleAsync(new("removeFolder", Index: 0));
        }

        await app.HandleAsync(new("save"));
        Assert.NotEqual("", ui.Last<SettingsView>().Error);
        Assert.False(File.Exists(_temp.Outside + "/settings.json"));
    }

    private static (Card Card, List<CardView?> Views, int[] Counts) CreateCard(Func<Task<ApprovalResult>> approve, Func<bool>? isCurrent = null)
    {
        var views = new List<CardView?>();
        var counts = new int[2];
        Card card = new(new("title", [("a", "b")]), isCurrent ?? (() => true), () => counts[0]++, () =>
        {
            counts[1]++;
            return approve();
        }, views.Add);
        card.Refresh();
        return (card, views, counts);
    }

    [Fact]
    public async Task Card_ButtonWorksOnlyAfterASecondAndOnce()
    {
        var pending = new TaskCompletionSource<ApprovalResult>();
        var (card, views, counts) = CreateCard(() => pending.Task);
        await card.ApproveAsync();
        Assert.Equal(0, counts[1]);
        Assert.False(views[^1]!.RecycleEnabled);

        card.Tick();
        Assert.True(views[^1]!.RecycleEnabled);
        var first = card.ApproveAsync();
        await card.ApproveAsync();
        card.Dismiss(); // The result has to be shown.
        Assert.False(views[^1]!.KeepEnabled);
        pending.SetResult(new(true, CandidateState.Recycled, ReasonCode.RecycleSucceeded));
        await first;
        Assert.Equal((0, 1), (counts[0], counts[1]));
        Assert.Equal(Texts.ForResult(new(true, CandidateState.Recycled, ReasonCode.RecycleSucceeded)), views[^1]!.Status);

        for (var i = 0; i < 10; i++)
        {
            card.Tick();
        }

        Assert.Null(views[^1]);
        Assert.Equal(0, counts[0]);
    }

    [Fact]
    public void Card_ClosedOrWithdrawn_Keeps()
    {
        var (card, views, counts) = CreateCard(() => throw new InvalidOperationException());
        card.Dismiss();
        Assert.Null(views[^1]);
        Assert.Equal((1, 0), (counts[0], counts[1]));

        (card, views, counts) = CreateCard(() => throw new InvalidOperationException(), () => false);
        card.Tick();
        Assert.Null(views[^1]);
        Assert.Equal(0, counts[1]);
    }

    [Fact]
    public void EnglishTexts_SayTrash()
    {
        var before = Texts.IsEnglish;
        Texts.SetLanguage("en", CultureInfo.InvariantCulture);
        Assert.Equal("Move to Trash", Texts.Recycle);
        Assert.Equal("Moved to the Trash.", Texts.Describe(ReasonCode.RecycleSucceeded));
        Texts.SetLanguage(before ? "en" : "ko", CultureInfo.InvariantCulture);
    }
}

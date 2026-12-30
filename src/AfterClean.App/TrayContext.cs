using System.Globalization;
using AfterClean.Core.Approval;
using AfterClean.Core.Candidates;
using AfterClean.Core.Evidence;
using AfterClean.Core.Presentation;
using AfterClean.Core.Storage;
using AfterClean.Windows.Files;
using AfterClean.Windows.Startup;

namespace AfterClean.App;

/// <summary>The tray icon and its windows. Everything here runs on the UI thread.</summary>
internal sealed class TrayContext : ApplicationContext
{
    private readonly Control _ui = new();
    private readonly NotifyIcon _tray;
    private readonly ToolStripMenuItem _statusItem = new() { Enabled = false };
    private readonly ToolStripMenuItem _pauseItem = new();
    private readonly ToolStripMenuItem _historyItem = new();
    private readonly ToolStripMenuItem _settingsItem = new();
    private readonly ToolStripMenuItem _exitItem = new();
    private readonly JsonFile<AppSettings> _settingsFile;
    private readonly StateStore _state;
    private readonly DiagnosticLog _log;
    private readonly CultureInfo _windowsLanguage;
    private readonly StartupRegistration _startup = new(Environment.ProcessPath!);

    private AppSettings _settings;
    private AppHost? _host;
    private CardForm? _card;
    private HistoryForm? _history;
    private Task<ApprovalResult?> _approval = Task.FromResult<ApprovalResult?>(null);
    private CancellationTokenSource _stopping = new();
    private Func<string> _problem = () => Texts.T("설정이 필요합니다", "Settings are needed");
    private bool _busy;

    public TrayContext(string dataFolder, DiagnosticLog log, CultureInfo windowsLanguage, string? firstLanguage)
    {
        (_log, _windowsLanguage) = (log, windowsLanguage);
        _settingsFile = new(Path.Combine(dataFolder, "settings.json"), new());
        _settings = _settingsFile.Load();
        if (!_settings.SetupDone)
        {
            _settings = _settings with { Language = firstLanguage };
        }

        Texts.SetLanguage(_settings.Language, windowsLanguage);
        _state = new(new(Path.Combine(dataFolder, "state.json"), AppState.Empty));
        _ = _ui.Handle; // Lets worker threads post to this thread.

        var menu = new ContextMenuStrip();
        menu.Items.AddRange(
        [
            _statusItem,
            new ToolStripSeparator(),
            _historyItem,
            _settingsItem,
            _pauseItem,
            new ToolStripSeparator(),
            _exitItem,
        ]);
        menu.Opening += (_, _) => UpdateStatus();
        _historyItem.Click += (_, _) => ShowHistory();
        _settingsItem.Click += async (_, _) => await RunAsync(ShowSettingsAsync);
        _exitItem.Click += async (_, _) => await RunAsync(ExitAsync);
        _pauseItem.Click += (_, _) => TogglePause();
        using var icon = typeof(TrayContext).Assembly.GetManifestResourceStream("app.ico")!;
        _tray = new()
        {
            Icon = new(icon, SystemInformation.SmallIconSize),
            ContextMenuStrip = menu,
            Visible = true,
        };
        _tray.DoubleClick += (_, _) => ShowHistory();
        UpdateStatus();

        _ui.BeginInvoke(async () => await RunAsync(IsSetUp() ? StartHostAsync : ShowSettingsAsync));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _tray.Visible = false;
            _tray.ContextMenuStrip?.Dispose();
            _tray.Dispose();
            _stopping.Dispose();
            _ui.Dispose();
        }

        base.Dispose(disposing);
    }

    /// <summary>One at a time: settings, start and exit must not overlap.</summary>
    private async Task RunAsync(Func<Task> action)
    {
        if (_busy)
        {
            return;
        }

        _busy = true;
        try
        {
            await action();
        }
        catch (Exception e)
        {
            _log.Write(e);
            _problem = () => Texts.T("오류로 중단되었습니다", "Stopped because of an error");
        }
        finally
        {
            _busy = false;
        }

        UpdateStatus();
    }

    /// <summary>The first version had one folder, so its users are asked about the others first.</summary>
    private bool IsSetUp() => _settings is { SetupDone: true, Folders: not null };

    private IReadOnlyList<string> GetFolders() =>
        _settings.Folders?.Where(f => !string.IsNullOrEmpty(f)).ToList()
        ?? [
            .. KnownFolders.GetDefaults().Prepend(_settings.DownloadsPath).OfType<string>()
                .Where(f => Validate(f) is null).Distinct(StringComparer.OrdinalIgnoreCase),
        ];

    private static string? Validate(string path) =>
        path.Length == 0 ? Texts.T("폴더를 선택해 주세요.", "Please choose a folder.")
        : WatchedFolder.TryOpen(path, out var status) is not { } root ? Texts.DescribeFolder(status)
        : !WatchedFolder.IsSuitable(root.Path) ? Texts.T("Windows나 프로그램이 사용하는 폴더는 선택할 수 없습니다.", "Folders used by Windows or by programs cannot be chosen.")
        : null;

    private async Task ShowSettingsAsync()
    {
        using var form = new SettingsForm(GetFolders(), _settings, _startup.IsEnabled(), Validate);
        if (_settings.Folders is null
            && KnownFolders.GetDefaults().Where(f => Validate(f) is not null).ToList() is { Count: > 0 } skipped)
        {
            form.ShowNotice(Texts.T($"감시할 수 없어 뺀 기본 폴더: {Texts.Clean(string.Join(", ", skipped))}", $"Default folders left out because they cannot be watched: {Texts.Clean(string.Join(", ", skipped))}"));
        }

        form.ShowDialog();
        if (form.Choice is not { } choice)
        {
            return;
        }

        var before = GetFolders();
        var folderChanged = !before.SequenceEqual(choice.Folders, StringComparer.OrdinalIgnoreCase);
        var changed = _settings with
        {
            Folders = choice.Folders,
            NotifyInstallers = choice.NotifyInstallers,
            NotifyArchives = choice.NotifyArchives,
            SetupDone = true,
            Language = choice.Language,
        };
        var oldLanguage = _settings.Language;
        var firstTime = !_settings.SetupDone;
        _settings = changed;
        if (choice.Language != oldLanguage)
        {
            Texts.SetLanguage(choice.Language, _windowsLanguage);
            _history?.Close(); // Opens in the new language next time.
        }

        if (!_settingsFile.TrySave(changed))
        {
            Warn(Texts.T("설정을 저장하지 못했습니다. 이번 실행에만 적용됩니다.", "The settings could not be saved. They apply only until the app is closed."));
        }

        var startup = choice.Startup;
        if (startup && _startup.IsUsedByOther())
        {
            startup = MessageBox.Show(
                Texts.T("다른 위치의 AfterClean이 이미 자동 시작으로 등록되어 있습니다. 이 프로그램으로 바꿀까요?", "Another copy of AfterClean is already set to start automatically. Use this one instead?"),
                Texts.AppName,
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question,
                MessageBoxDefaultButton.Button2) == DialogResult.Yes;
        }

        if (!StartupOption.Apply(_startup, startup))
        {
            Warn(Texts.T("자동 시작 설정을 바꾸지 못했습니다.", "The automatic start setting could not be changed."));
        }

        if (_host is null || folderChanged || _host.Monitor.IsDown)
        {
            var paused = _host is { Monitor.IsPaused: true };
            await StopHostAsync();
            await StartHostAsync(paused);
        }
        else
        {
            _host.Apply(changed);
        }

        if (firstTime && _host is not null)
        {
            _tray.ShowBalloonTip(5000, Texts.AppName, Texts.T("알림 영역에서 실행 중입니다.", "Running in the notification area."), ToolTipIcon.Info);
        }
    }

    private Task StartHostAsync() => StartHostAsync(paused: false);

    private async Task StartHostAsync(bool paused)
    {
        var paths = GetFolders();
        var folders = await Task.Run(() => WatchedFolder.OpenAll(paths));
        if (folders.Count == 0)
        {
            _problem = () => Texts.T("감시할 수 있는 폴더가 없습니다", "No folder can be watched");
            _tray.ShowBalloonTip(
                5000, Texts.AppName, Texts.T("감시할 수 있는 폴더가 없습니다. 설정을 확인해 주세요.", "No folder can be watched. Please check the settings."), ToolTipIcon.Warning);
            return;
        }

        var missing = paths.Where(p => Validate(p) is not null).ToList();
        if (missing.Count > 0)
        {
            _tray.ShowBalloonTip(
                5000, Texts.AppName, Texts.T($"감시할 수 없는 폴더: {Texts.Clean(string.Join(", ", missing))}", $"Folders that cannot be watched: {Texts.Clean(string.Join(", ", missing))}"), ToolTipIcon.Warning);
        }

        var host = new AppHost(folders, _settings, _state, _log, TimeProvider.System, () => Post(ShowCard));
        if (paused)
        {
            host.Monitor.Pause();
        }

        try
        {
            // Scans the folders and subscribes to events; kept off the UI thread.
            await Task.Run(host.Monitor.Start);
        }
        catch
        {
            await host.DisposeAsync();
            throw;
        }

        _host = host;
        ShowCard(); // Something may have been queued before the host was set.
    }

    private async Task StopHostAsync()
    {
        // Before the shell call this ends the approval; during it, the real result is awaited.
        await _stopping.CancelAsync();
        var result = await _approval;
        _approval = Task.FromResult<ApprovalResult?>(null);
        if (_card is not null && result is { State: CandidateState.RecycleOutcomeUnknown })
        {
            Warn(Texts.UnknownResult);
        }

        _card?.Close();
        if (_host is { } host)
        {
            _host = null;
            await host.DisposeAsync();
        }

        _stopping.Dispose();
        _stopping = new();
    }

    private async Task ExitAsync()
    {
        await StopHostAsync();
        ExitThread();
    }

    private void ShowCard()
    {
        if (_card is not null || _host is not { } host || host.ShowNext() is not { } suggestion)
        {
            return;
        }

        _card = new(
            Texts.ForCard(suggestion),
            () => host.Coordinator.IsCurrent(suggestion.Token),
            () => host.Coordinator.Keep(suggestion.Token),
            () =>
            {
                var approval = host.ApproveAsync(suggestion.Token, _stopping.Token);
                _approval = approval.ContinueWith(
                    a => (ApprovalResult?)(a.IsCompletedSuccessfully ? a.Result
                        : new(true, CandidateState.RecycleOutcomeUnknown, ReasonCode.RecycleOutcomeUnknown)),
                    TaskScheduler.Default);
                return approval;
            });
        _card.FormClosed += (_, _) =>
        {
            _card = null;
            Post(ShowCard);
        };
        _card.Show();
    }

    private void ShowHistory()
    {
        if (_history is not null)
        {
            _history.Activate();
            return;
        }

        _history = new(_state.Current.History);
        _history.FormClosed += (_, _) => _history = null;
        _history.Show();
    }

    private void TogglePause()
    {
        if (_host is { } host)
        {
            if (host.Monitor.IsPaused)
            {
                host.Monitor.Resume();
            }
            else
            {
                host.Monitor.Pause();
            }
        }

        UpdateStatus();
    }

    private void UpdateStatus()
    {
        if (_tray is null)
        {
            return;
        }

        var status = _host is not { } host ? _problem()
            : host.Monitor.IsPaused ? Texts.T("일시정지됨", "Paused")
            : host.Monitor.IsDown ? Texts.T("감시 중단됨 (계속되면 설정에서 폴더를 다시 저장)", "Watching stopped (if this stays, save the folders again in the settings)")
            : host.MissingFolders > 0 ? Texts.T($"감시 중 (찾을 수 없는 폴더 {host.MissingFolders}개 제외)", $"Watching (folders not found: {host.MissingFolders})")
            : Texts.T("감시 중", "Watching");
        _historyItem.Text = Texts.T("최근 결과…", "Recent results…");
        _settingsItem.Text = Texts.T("설정…", "Settings…");
        _exitItem.Text = Texts.T("종료", "Exit");
        _statusItem.Text = status;
        _tray.Text = $"{Texts.AppName} - {status}";
        _pauseItem.Text = _host is { Monitor.IsPaused: true } ? Texts.T("다시 시작", "Resume") : Texts.T("일시정지", "Pause");
        _pauseItem.Enabled = _host is not null;

        // Requests are ignored while the settings are open, so do not offer them.
        _settingsItem.Enabled = _exitItem.Enabled = !_busy;
    }

    private void Post(Action action)
    {
        try
        {
            _ui.BeginInvoke(action);
        }
        catch (InvalidOperationException)
        {
            // The app is closing.
        }
    }

    private static void Warn(string text) =>
        MessageBox.Show(text, Texts.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
}

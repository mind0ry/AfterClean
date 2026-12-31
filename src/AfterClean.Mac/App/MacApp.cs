using System.Globalization;
using AfterClean.Core.Approval;
using AfterClean.Core.Candidates;
using AfterClean.Core.Evidence;
using AfterClean.Core.Presentation;
using AfterClean.Core.Storage;
using AfterClean.Mac.Files;
using AfterClean.Mac.Recycling;

namespace AfterClean.Mac.App;

internal sealed record MenuView(string Status, IReadOnlyList<MenuEntry> Items);

internal sealed record MenuEntry(string Type, string Title, bool Enabled = true);

internal sealed record SettingsView(
    string Title, string FoldersLabel, IReadOnlyList<string> Folders, string Add, string Remove, string Error,
    string StartupLabel, bool Startup, IReadOnlyList<string> Languages, int Language, string Note, string Save,
    string Cancel);

internal sealed record HistoryView(string Title, string Empty, IReadOnlyList<string> Columns, IReadOnlyList<string[]> Rows);

/// <summary>The menu bar item and its windows. Everything here runs on the UI thread.</summary>
internal sealed class MacApp
{
    private static readonly string?[] Languages = [null, "ko", "en"];

    private readonly IUi _ui;
    private readonly ITrash _trash;
    private readonly IStartupRegistration _startup;
    private readonly DiagnosticLog _log;
    private readonly CultureInfo _systemLanguage;
    private readonly JsonFile<AppSettings> _settingsFile;
    private readonly StateStore _state;
    private readonly SynchronizationContext _thread;

    private AppSettings _settings;
    private MacHost? _host;
    private Card? _card;
    private List<string>? _editedFolders;
    private bool _historyOpen;
    private Task<ApprovalResult?> _approval = Task.FromResult<ApprovalResult?>(null);
    private CancellationTokenSource _stopping = new();
    private Func<string> _problem = () => Texts.T("설정이 필요합니다", "Settings are needed");
    private bool _busy;
    private bool _exiting;

    /// <summary>Create on the UI thread, after its synchronization context was set.</summary>
    public MacApp(
        string dataFolder, IUi ui, ITrash trash, IStartupRegistration startup, DiagnosticLog log,
        CultureInfo systemLanguage)
    {
        (_ui, _trash, _startup, _log, _systemLanguage) = (ui, trash, startup, log, systemLanguage);
        _thread = SynchronizationContext.Current!;
        _settingsFile = new(Path.Combine(dataFolder, "settings.json"), new());
        _settings = _settingsFile.Load();
        _state = new(new(Path.Combine(dataFolder, "state.json"), AppState.Empty));
        Texts.SetLanguage(_settings.Language, systemLanguage);
    }

    public async Task HandleAsync(UiEvent e)
    {
        switch (e.Type)
        {
            case "ready":
                UpdateMenu();
                if (_settings is { SetupDone: true, Folders: not null })
                {
                    await RunAsync(() => StartHostAsync(paused: false));
                }
                else
                {
                    ShowSettings(); // Nothing is observed before the user agreed.
                }

                break;
            case "tick":
                _card?.Tick();
                break;
            case "menu":
                UpdateMenu();
                break;
            case "keep":
                _card?.Dismiss();
                break;
            case "recycle" when _card is { } card:
                await card.ApproveAsync();
                break;
            case "history":
                _historyOpen = true;
                ShowHistory();
                break;
            case "historyClosed":
                _historyOpen = false;
                break;
            case "settings":
                ShowSettings();
                break;
            case "settingsClosed":
                _editedFolders = null;
                break;
            case "addFolder" when e.Path is { } path:
                AddFolder(path, e);
                break;
            case "removeFolder" when _editedFolders is { } folders && e.Index >= 0 && e.Index < folders.Count:
                folders.RemoveAt(e.Index);
                ShowSettings(e);
                break;
            case "save" when _editedFolders is { } folders:
                if (folders.Count == 0)
                {
                    ShowSettings(e, Texts.T("폴더를 하나 이상 추가해 주세요.", "Please add at least one folder."));
                    break;
                }

                await RunAsync(() => SaveAsync([.. folders], e));
                break;
            case "pause":
                TogglePause();
                break;
            case "quit" when !_exiting:
                _exiting = true;
                try
                {
                    await StopHostAsync();
                }
                finally
                {
                    _ui.Quit();
                }

                break;
        }
    }

    /// <summary>One at a time: saving and starting must not overlap.</summary>
    private async Task RunAsync(Func<Task> action)
    {
        if (_busy || _exiting)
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

        UpdateMenu();
    }

    private IReadOnlyList<string> GetFolders() =>
        _settings.Folders?.Where(f => !string.IsNullOrEmpty(f)).ToList() ?? MacFolder.GetDefaults();

    private static string? Validate(string path) =>
        MacFolder.TryOpen(path, out var status) is not { } folder
            ? status == FileStatusDenied
                ? Texts.T(
                    "이 폴더에 접근할 수 없습니다. 시스템 설정 > 개인정보 보호 및 보안 > 파일 및 폴더에서 AfterClean을 허용해 주세요.",
                    "This folder cannot be accessed. Allow AfterClean in System Settings > Privacy & Security > Files and Folders.")
                : Texts.DescribeFolder(status)
        : !MacFolder.IsSuitable(folder.Path)
            ? Texts.T(
                "홈 폴더 안의 폴더만 선택할 수 있습니다. 라이브러리, 응용 프로그램, 숨긴 폴더는 제외합니다.",
                "Only folders inside your home folder can be chosen, except the Library, Applications and hidden folders.")
        : null;

    private const Core.Files.FileStatus FileStatusDenied = Core.Files.FileStatus.AccessDenied;

    /// <param name="edited">What is selected in the open window, which must not be lost.</param>
    private void ShowSettings(UiEvent? edited = null, string error = "")
    {
        _editedFolders ??= [.. GetFolders()];
        _ui.Show("settings", new SettingsView(
            Texts.T($"{Texts.AppName} 설정", $"{Texts.AppName} settings"),
            Texts.T("감시할 폴더 (하위 폴더 포함)", "Watched folders (with their subfolders)"),
            [.. _editedFolders.Select(Texts.Clean)],
            Texts.T("폴더 추가…", "Add folder…"),
            Texts.T("선택한 폴더 빼기", "Remove selected folder"),
            error,
            Texts.T("로그인할 때 자동으로 시작", "Start automatically when I log in"),
            edited?.Startup ?? _startup.IsEnabled(),
            [Texts.T("macOS 언어와 같게", "Same as macOS"), "한국어", "English"],
            edited?.Language ?? Math.Max(0, Array.IndexOf(Languages, _settings.Language)),
            Texts.T(
                "ZIP, RAR, 7Z 파일을 확인합니다. 원본과 압축을 푼 위치가 모두 감시할 폴더 안에 있어야 합니다. 버튼을 누르기 전에는 파일을 옮기지 않습니다.",
                "ZIP, RAR and 7Z files are checked. The archive and the folder it is extracted to must both be inside the watched folders. No file is moved before you press the button."),
            _settings.SetupDone ? Texts.T("저장", "Save") : Texts.T("시작", "Start"),
            Texts.T("취소", "Cancel")));
    }

    private void AddFolder(string path, UiEvent edited)
    {
        if (_editedFolders is not { } folders)
        {
            return;
        }

        path = Path.TrimEndingDirectorySeparator(path).Normalize();
        var error = folders.Any(f => IsSameOrBelow(path, f))
            ? Texts.T("이미 포함된 폴더입니다.", "This folder is already included.") : Validate(path) ?? "";
        if (error.Length == 0)
        {
            folders.RemoveAll(f => IsSameOrBelow(f, path));
            folders.Add(path);
        }

        ShowSettings(edited, error);
    }

    private static bool IsSameOrBelow(string path, string folder) =>
        (path + '/').StartsWith(folder + '/', StringComparison.OrdinalIgnoreCase);

    private async Task SaveAsync(IReadOnlyList<string> folders, UiEvent choice)
    {
        var folderChanged = !GetFolders().SequenceEqual(folders, StringComparer.OrdinalIgnoreCase);
        _settings = _settings with
        {
            Folders = folders,
            SetupDone = true,
            Language = Languages[Math.Clamp(choice.Language, 0, Languages.Length - 1)],
        };
        Texts.SetLanguage(_settings.Language, _systemLanguage);
        _editedFolders = null;
        _ui.Show("settings", null);
        if (_historyOpen)
        {
            ShowHistory();
        }

        if (!_settingsFile.TrySave(_settings))
        {
            Warn(Texts.T("설정을 저장하지 못했습니다. 이번 실행에만 적용됩니다.", "The settings could not be saved. They apply only until the app is closed."));
        }

        if (!StartupOption.Apply(_startup, choice.Startup))
        {
            Warn(Texts.T(
                "자동 시작 설정을 바꾸지 못했습니다. 시스템 설정 > 일반 > 로그인 항목을 확인해 주세요.",
                "The automatic start setting could not be changed. Check System Settings > General > Login Items."));
        }

        if (_host is null || folderChanged || _host.Monitor.IsDown)
        {
            var paused = _host is { Monitor.IsPaused: true };
            await StopHostAsync();
            await StartHostAsync(paused);
        }
    }

    private async Task StartHostAsync(bool paused)
    {
        // Opening a folder can wait for the user's answer to the macOS permission question.
        var paths = GetFolders();
        var (folders, refused) = await Task.Run(
            () => (MacFolder.OpenAll(paths), paths.Where(p => Validate(p) is not null).ToList()));
        if (_exiting)
        {
            return;
        }

        if (refused.Count > 0)
        {
            Warn(Texts.T("감시할 수 없는 폴더:", "Folders that cannot be watched:") + "\n"
                + string.Join('\n', refused.Select(p => $"{Texts.Clean(p)}: {Validate(p)}")));
        }

        if (folders.Count == 0)
        {
            _problem = () => Texts.T("감시할 수 있는 폴더가 없습니다", "No folder can be watched");
            return;
        }

        var host = new MacHost(
            folders, _state, _log, TimeProvider.System, scope => new TrashGateway(scope, _trash),
            () => _thread.Post(_ => ShowCard(), null));
        if (paused)
        {
            host.Monitor.Pause();
        }

        try
        {
            await Task.Run(host.Monitor.Start);
        }
        catch
        {
            await host.DisposeAsync();
            throw;
        }

        if (_exiting)
        {
            await host.DisposeAsync();
            return;
        }

        _host = host;
        ShowCard(); // Something may have been queued before the host was set.
    }

    private async Task StopHostAsync()
    {
        // Before the move this ends the approval; during it, the real result is awaited.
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
            },
            view =>
            {
                _ui.Show("card", view);
                if (view is null)
                {
                    _card = null;
                    _thread.Post(_ => ShowCard(), null);
                }
            });
        _card.Refresh();
    }

    private void ShowHistory() => _ui.Show("history", new HistoryView(
        Texts.T($"{Texts.AppName} 최근 결과", $"{Texts.AppName} recent results"),
        Texts.T("아직 기록이 없습니다.", "No results yet."),
        [Texts.T("시각", "Time"), Texts.T("파일", "File"), Texts.T("결과", "Result"), Texts.T("이유", "Reason")],
        [
            .. _state.Current.History.Select(i => new[]
            {
                i.At.LocalDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
                Texts.Clean(i.FileName),
                Texts.Describe(i.State),
                Texts.Describe(i.Reason),
            }),
        ]));

    private void TogglePause()
    {
        if (_host is { Monitor: var monitor })
        {
            if (monitor.IsPaused)
            {
                monitor.Resume();
            }
            else
            {
                monitor.Pause();
            }
        }

        UpdateMenu();
    }

    private void UpdateMenu()
    {
        var status = _host is not { } host ? _problem()
            : host.Monitor.IsPaused ? Texts.T("일시정지됨", "Paused")
            : host.Monitor.IsDown ? Texts.T("감시 중단됨 (계속되면 설정에서 폴더를 다시 저장)", "Watching stopped (if this stays, save the folders again in the settings)")
            : host.MissingFolders > 0 ? Texts.T($"감시 중 (찾을 수 없는 폴더 {host.MissingFolders}개 제외)", $"Watching (folders not found: {host.MissingFolders})")
            : Texts.T("감시 중", "Watching");
        _ui.Show("menu", new MenuView(
            status,
            [
                new("history", Texts.T("최근 결과…", "Recent results…")),
                new("settings", Texts.T("설정…", "Settings…"), !_busy),
                new("pause", _host is { Monitor.IsPaused: true } ? Texts.T("다시 시작", "Resume") : Texts.T("일시정지", "Pause"), _host is not null),
                new("quit", Texts.T("종료", "Quit"), !_exiting),
            ]));
    }

    private void Warn(string text) => _ui.Show("alert", text);
}

using AfterClean.Core.Presentation;
using AfterClean.Core.Storage;

namespace AfterClean.App;

internal sealed record SettingsChoice(
    IReadOnlyList<string> Folders, bool NotifyInstallers, bool NotifyArchives, bool Startup, string? Language);

/// <summary>Settings, also shown on the first start. Changes nothing itself.</summary>
internal sealed class SettingsForm : Form
{
    private static readonly string?[] Languages = [null, "ko", "en"];

    private readonly Func<string, string?> _validate;
    private readonly ListBox _folders = new() { Width = 440, Height = 90, HorizontalScrollbar = true };
    private readonly CheckBox _installers = new() { Text = Texts.T("설치 파일 알림 (MSI, EXE)", "Notify about installers (MSI, EXE)"), AutoSize = true };
    private readonly CheckBox _archives = new() { Text = Texts.T("압축 파일 알림 (ZIP, RAR, 7Z)", "Notify about archives (ZIP, RAR, 7Z)"), AutoSize = true };
    private readonly CheckBox _startup = new() { Text = Texts.T("Windows에 로그인할 때 자동으로 시작", "Start automatically when I sign in to Windows"), AutoSize = true };
    private readonly ComboBox _language = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200 };
    private readonly Label _error = new() { AutoSize = true, ForeColor = Color.Firebrick, MaximumSize = new(440, 0) };

    /// <param name="validate">Returns the reason why a folder cannot be used, or null.</param>
    public SettingsForm(
        IReadOnlyList<string> folders, AppSettings settings, bool startupEnabled, Func<string, string?> validate)
    {
        _validate = validate;
        Text = Texts.T($"{Texts.AppName} 설정", $"{Texts.AppName} settings");
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new(96, 96);
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Font = new("Malgun Gothic", 9.5f);
        Padding = new(16);

        _folders.Items.AddRange([.. folders]);
        _installers.Checked = settings.NotifyInstallers;
        _archives.Checked = settings.NotifyArchives;
        _startup.Checked = startupEnabled;
        _language.Items.AddRange([Texts.T("Windows 언어와 같게", "Same as Windows"), "한국어", "English"]);
        _language.SelectedIndex = Math.Max(0, Array.IndexOf(Languages, settings.Language));

        var add = new Button { Text = Texts.T("폴더 추가…", "Add folder…"), AutoSize = true };
        add.Click += (_, _) => Browse();
        var remove = new Button { Text = Texts.T("선택한 폴더 빼기", "Remove selected folder"), AutoSize = true };
        remove.Click += (_, _) => RemoveSelected();
        var save = new Button { Text = settings.SetupDone ? Texts.T("저장", "Save") : Texts.T("시작", "Start"), AutoSize = true };
        save.Click += (_, _) => TrySave();
        var cancel = new Button { Text = Texts.T("취소", "Cancel"), AutoSize = true, DialogResult = DialogResult.Cancel };
        (AcceptButton, CancelButton) = (save, cancel);

        var layout = Column();
        layout.Controls.Add(new Label { Text = Texts.T("감시할 폴더 (하위 폴더 포함)", "Watched folders (with their subfolders)"), AutoSize = true });
        layout.Controls.Add(_folders);
        layout.Controls.Add(Row(add, remove));
        layout.Controls.Add(_error);
        layout.Controls.Add(_installers);
        layout.Controls.Add(_archives);
        layout.Controls.Add(_startup);

        // In both languages, so that it is found in the wrong one.
        layout.Controls.Add(Row(new Label { Text = "언어 / Language", AutoSize = true, Margin = new(3, 7, 3, 0) }, _language));
        layout.Controls.Add(new Label
        {
            Text = Texts.T(
                "버튼을 누르기 전에는 파일을 옮기지 않습니다. "
                + "압축 파일은 원본과 푼 위치가 모두 감시할 폴더 안에 있어야 합니다. "
                + "탐색기에서 직접 연 MSI는 다른 폴더에 있어도 확인합니다. EXE는 감시할 폴더에서 실행하고 "
                + "설치된 앱 목록에 맞는 프로그램이 새로 나타나거나 버전이 바뀐 경우만 묻습니다.",
                "No file is moved before you press the button. "
                + "An archive and the folder it is extracted to must both be inside the watched folders. "
                + "An MSI that you open in Explorer is also checked in other folders. For an EXE you are asked only if it "
                + "runs from a watched folder and a matching program appears in the installed apps or changes its version."),
            AutoSize = true,
            MaximumSize = new(440, 0),
            ForeColor = SystemColors.GrayText,
            Margin = new(3, 12, 3, 8),
        });
        var buttons = Row(save, cancel);
        buttons.Anchor = AnchorStyles.Right;
        layout.Controls.Add(buttons);
        Controls.Add(layout);
    }

    /// <summary>Set when the dialog was confirmed.</summary>
    public SettingsChoice? Choice { get; private set; }

    internal string Error => _error.Text;

    internal void ShowNotice(string text) => _error.Text = text;

    internal bool TrySave()
    {
        if (_folders.Items.Count == 0)
        {
            _error.Text = Texts.T("폴더를 하나 이상 추가해 주세요.", "Please add at least one folder.");
            return false;
        }

        Choice = new([.. _folders.Items.Cast<string>()], _installers.Checked, _archives.Checked, _startup.Checked,
            Languages[_language.SelectedIndex]);
        DialogResult = DialogResult.OK;
        return true;
    }

    /// <summary>Folders that are saved but missing now stay in the list; only new ones are checked.</summary>
    internal bool TryAdd(string path)
    {
        path = Path.TrimEndingDirectorySeparator(path);
        var existing = _folders.Items.Cast<string>().ToList();
        _error.Text = existing.Any(e => IsSameOrBelow(path, e)) ? Texts.T("이미 포함된 폴더입니다.", "This folder is already included.") : _validate(path) ?? "";
        if (_error.Text.Length > 0)
        {
            return false;
        }

        foreach (var inside in existing.Where(e => IsSameOrBelow(e, path)))
        {
            _folders.Items.Remove(inside);
        }

        _folders.Items.Add(path);
        return true;
    }

    internal void RemoveSelected()
    {
        if (_folders.SelectedIndex >= 0)
        {
            _folders.Items.RemoveAt(_folders.SelectedIndex);
        }
    }

    private static bool IsSameOrBelow(string path, string folder) =>
        (path + '\\').StartsWith(folder + '\\', StringComparison.OrdinalIgnoreCase);

    private static FlowLayoutPanel Column() => new()
    {
        AutoSize = true,
        AutoSizeMode = AutoSizeMode.GrowAndShrink,
        FlowDirection = FlowDirection.TopDown,
        Dock = DockStyle.Fill,
        WrapContents = false,
    };

    private static FlowLayoutPanel Row(params Control[] controls)
    {
        var row = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false,
            Margin = new(0),
        };
        row.Controls.AddRange(controls);
        return row;
    }

    private void Browse()
    {
        using var dialog = new FolderBrowserDialog();
        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            TryAdd(dialog.SelectedPath);
        }
    }
}

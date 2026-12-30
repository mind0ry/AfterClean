using AfterClean.Core.Approval;
using AfterClean.Core.Candidates;
using AfterClean.Core.Presentation;

namespace AfterClean.App;

/// <summary>
/// One suggestion in the corner of the screen. Never takes the focus. Closing it in any way
/// keeps the file; only a click on the recycle button asks for the move.
/// </summary>
internal sealed class CardForm : Form
{
    private const int TopMostStyle = 0x8;
    private const int CloseAfterSeconds = 10;

    private enum Phase
    {
        Open,
        Processing,
        Done,
    }

    private readonly Func<bool> _isCurrent;
    private readonly Action _keep;
    private readonly Func<Task<ApprovalResult>> _approve;
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 1000 };
    private readonly Label _status = new() { AutoSize = true, UseMnemonic = false, Visible = false };
    private readonly Button _keepButton = new() { Text = Texts.Keep, AutoSize = true };
    private readonly Button _recycleButton = new() { Text = Texts.Recycle, AutoSize = true, Enabled = false };
    private Phase _phase = Phase.Open;
    private int _secondsLeft = -1;

    /// <param name="isCurrent">False once the suggestion expired or was withdrawn.</param>
    public CardForm(CardText text, Func<bool> isCurrent, Action keep, Func<Task<ApprovalResult>> approve)
    {
        (_isCurrent, _keep, _approve) = (isCurrent, keep, approve);
        Text = Texts.AppName;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new(96, 96);
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Font = new("Malgun Gothic", 9.5f);
        Padding = new(14);

        var layout = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2,
            Dock = DockStyle.Fill,
        };
        layout.ColumnStyles.Add(new(SizeType.AutoSize));
        layout.ColumnStyles.Add(new(SizeType.Absolute, 300));
        AddWide(layout, new Label
        {
            Text = text.Title,
            AutoSize = true,
            Font = new(Font, FontStyle.Bold),
            Margin = new(3, 0, 3, 8),
        });
        foreach (var (label, value) in text.Lines)
        {
            layout.Controls.Add(new Label { Text = label, AutoSize = true, ForeColor = SystemColors.GrayText });

            // Names are data: no mnemonics. A cut text shows itself in full as a tooltip.
            layout.Controls.Add(new Label
            {
                Text = value,
                AutoEllipsis = true,
                UseMnemonic = false,
                Dock = DockStyle.Fill,
                Height = 20,
            });
        }

        _status.MaximumSize = new(380, 0);
        _status.Margin = new(3, 8, 3, 0);
        AddWide(layout, _status);
        var buttons = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Anchor = AnchorStyles.Right,
            Margin = new(0, 10, 0, 0),
        };
        buttons.Controls.Add(_keepButton);
        buttons.Controls.Add(_recycleButton);
        AddWide(layout, buttons);
        Controls.Add(layout);

        // No accept button: Enter must never move a file.
        CancelButton = _keepButton;
        _keepButton.Click += (_, _) => Close();
        _recycleButton.Click += async (_, _) => await ApproveAsync();
        _timer.Tick += (_, _) => Tick();
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var parameters = base.CreateParams;
            parameters.ExStyle |= TopMostStyle;
            return parameters;
        }
    }

    internal bool CanRecycle => _recycleButton.Enabled;

    internal string Status => _status.Text;

    /// <summary>Once a second while the card is open.</summary>
    internal void Tick()
    {
        switch (_phase)
        {
            case Phase.Open when !_isCurrent():
                _phase = Phase.Done;
                Close();
                break;
            case Phase.Open:
                // Not from the start, so that a click meant for the window below cannot hit it.
                _recycleButton.Enabled = true;
                break;
            case Phase.Done when _secondsLeft > 0 && --_secondsLeft == 0:
                Close();
                break;
        }
    }

    internal async Task ApproveAsync()
    {
        if (_phase != Phase.Open || !_recycleButton.Enabled)
        {
            return;
        }

        _phase = Phase.Processing;
        _keepButton.Enabled = _recycleButton.Enabled = false;
        SetStatus(Texts.T("파일을 다시 확인하고 있습니다…", "Checking the file again…"));
        ApprovalResult? result = null;
        try
        {
            result = await _approve();
        }
        catch (Exception)
        {
            // Not expected. Nothing is claimed about the file.
        }

        _phase = Phase.Done;
        if (IsDisposed)
        {
            return;
        }

        SetStatus(result is { } known ? Texts.ForResult(known) : Texts.UnknownResult);
        _recycleButton.Visible = false;
        _keepButton.Text = Texts.T("닫기", "Close");
        _keepButton.Enabled = true;
        if (result is { State: CandidateState.Recycled })
        {
            _secondsLeft = CloseAfterSeconds;
        }
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        MoveToCorner();
        _timer.Start();
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        if (IsHandleCreated)
        {
            MoveToCorner();
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (_phase == Phase.Processing && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true; // The result has to be shown.
        }
        else if (_phase == Phase.Open)
        {
            _phase = Phase.Done;
            _keep();
        }

        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _timer.Dispose();
        }

        base.Dispose(disposing);
    }

    private static void AddWide(TableLayoutPanel layout, Control control)
    {
        layout.Controls.Add(control);
        layout.SetColumnSpan(control, 2);
    }

    private void SetStatus(string text)
    {
        _status.Text = text;
        _status.Visible = true;
    }

    private void MoveToCorner()
    {
        var area = Screen.PrimaryScreen?.WorkingArea ?? Screen.GetWorkingArea(this);
        Location = new(area.Right - Width - 12, area.Bottom - Height - 12);
    }
}

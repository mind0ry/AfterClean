using AfterClean.Core.Evidence;
using AfterClean.Core.Presentation;
using AfterClean.Core.Storage;

namespace AfterClean.App;

/// <summary>Recent results, including the files that were left alone and why.</summary>
internal sealed class HistoryForm : Form
{
    public HistoryForm(IReadOnlyList<HistoryItem> items)
    {
        Text = Texts.T($"{Texts.AppName} 최근 결과", $"{Texts.AppName} recent results");
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new(96, 96);
        ClientSize = new(1060, 380);
        Font = new("Malgun Gothic", 9.5f);

        var list = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            ShowItemToolTips = true,
        };
        list.Columns.Add(Texts.T("시각", "Time"), 130);
        list.Columns.Add(Texts.T("종류", "Type"), 70);
        list.Columns.Add(Texts.T("파일", "File"), 210);
        list.Columns.Add(Texts.T("결과", "Result"), 150);
        list.Columns.Add(Texts.T("이유", "Reason"), 470);
        list.Items.AddRange(
        [
            .. items.Select(i => new ListViewItem(
            [
                i.At.LocalDateTime.ToString("yyyy-MM-dd HH:mm"),
                i.Kind == CandidateKind.Archive ? Texts.T("압축", "Archive") : Texts.T("설치", "Installer"),
                Texts.Clean(i.FileName),
                Texts.Describe(i.State),
                Texts.Describe(i.Reason),
            ])
            { ToolTipText = Texts.Describe(i.Reason) }),
        ]);
        Controls.Add(list);
        if (items.Count == 0)
        {
            Controls.Add(new Label
            {
                Text = Texts.T("아직 기록이 없습니다.", "No results yet."),
                Dock = DockStyle.Top,
                AutoSize = true,
                Padding = new(8),
            });
        }
    }
}

using AfterClean.Core.Approval;
using AfterClean.Core.Candidates;
using AfterClean.Core.Presentation;

namespace AfterClean.Mac.App;

/// <summary>What the card shows now.</summary>
internal sealed record CardView(
    string Title, IReadOnlyList<string[]> Lines, string Status, string Keep, bool KeepEnabled, string Recycle,
    bool RecycleEnabled, bool RecycleVisible);

/// <summary>
/// One suggestion. Closing it in any way keeps the file; only a click on the recycle button asks
/// for the move. Runs on the UI thread.
/// </summary>
internal sealed class Card(
    CardText text, Func<bool> isCurrent, Action keep, Func<Task<ApprovalResult>> approve, Action<CardView?> show)
{
    private const int CloseAfterSeconds = 10;

    private enum Phase
    {
        Open,
        Processing,
        Done,
    }

    private Phase _phase = Phase.Open;
    private bool _armed;
    private bool _closed;
    private string _status = "";
    private int _secondsLeft = -1;

    public void Refresh() => show(new(
        text.Title, [.. text.Lines.Select(l => new[] { l.Label, l.Value })], _status,
        _phase == Phase.Done ? Texts.T("닫기", "Close") : Texts.Keep, _phase != Phase.Processing,
        Texts.Recycle, _phase == Phase.Open && _armed, _phase != Phase.Done));

    /// <summary>Once a second while the card is open.</summary>
    public void Tick()
    {
        switch (_phase)
        {
            case Phase.Open when !isCurrent():
                Close();
                break;
            case Phase.Open when !_armed:
                // Not from the start, so that a click meant for the window below cannot hit it.
                _armed = true;
                Refresh();
                break;
            case Phase.Done when _secondsLeft > 0 && --_secondsLeft == 0:
                Close();
                break;
        }
    }

    /// <summary>The keep button and the close button. Ignored while moving: the result has to be shown.</summary>
    public void Dismiss()
    {
        if (_phase != Phase.Processing)
        {
            Close();
        }
    }

    public void Close()
    {
        if (_closed)
        {
            return;
        }

        _closed = true;
        if (_phase == Phase.Open)
        {
            keep();
        }

        _phase = Phase.Done;
        show(null);
    }

    public async Task ApproveAsync()
    {
        if (_phase != Phase.Open || !_armed)
        {
            return;
        }

        _phase = Phase.Processing;
        _status = Texts.T("파일을 다시 확인하고 있습니다…", "Checking the file again…");
        Refresh();
        ApprovalResult? result = null;
        try
        {
            result = await approve();
        }
        catch (Exception)
        {
            // Not expected. Nothing is claimed about the file.
        }

        if (_closed)
        {
            return;
        }

        _phase = Phase.Done;
        _status = result is { } known ? Texts.ForResult(known) : Texts.UnknownResult;
        _secondsLeft = result is { State: CandidateState.Recycled } ? CloseAfterSeconds : -1;
        Refresh();
    }
}

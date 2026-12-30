using AfterClean.Core.Approval;

namespace AfterClean.Core.Storage;

/// <summary>Keeps the state in memory and writes every change. Safe to call from any thread.</summary>
public sealed class StateStore(JsonFile<AppState> file)
{
    private readonly Lock _gate = new();
    private AppState _state = AppState.Sanitize(file.Load());

    public AppState Current
    {
        get
        {
            lock (_gate)
            {
                return _state;
            }
        }
    }

    public bool AddHistory(HistoryItem item)
    {
        lock (_gate)
        {
            _state = _state.Add(item);
            return file.TrySave(_state);
        }
    }

    public bool SetSuggested(IReadOnlyList<SuggestedFile> files)
    {
        lock (_gate)
        {
            _state = _state with { Suggested = files };
            return file.TrySave(_state);
        }
    }
}

namespace AfterClean.Core.Candidates;

/// <summary>
/// Shared by all observers. After events were lost (watcher or queue overflow, pause), a
/// contradicting event may be missing, so every candidate observed before that point ends.
/// </summary>
public sealed class ObservationEpoch
{
    private readonly Lock _gate = new();
    private readonly HashSet<object> _suspendedBy = [];
    private long _current;

    /// <summary>
    /// Take the stamp when an event is received, before it is queued, and keep it with the
    /// event. A stamp taken when the event is processed could hide a loss in between.
    /// While any observer is suspended the stamp is never current.
    /// </summary>
    public EpochStamp Stamp()
    {
        lock (_gate)
        {
            return _suspendedBy.Count > 0 ? default : new(this, _current);
        }
    }

    public void Invalidate()
    {
        lock (_gate)
        {
            _current++;
        }
    }

    /// <summary>For an observer that stopped working, or a pause. Nothing can start until all resume.</summary>
    public void Suspend(object owner)
    {
        lock (_gate)
        {
            _suspendedBy.Add(owner);
            _current++;
        }
    }

    public void Resume(object owner)
    {
        lock (_gate)
        {
            _suspendedBy.Remove(owner);
        }
    }

    internal bool IsCurrent(long value)
    {
        lock (_gate)
        {
            return _current == value;
        }
    }
}

/// <summary>When something was observed. The default value is never current.</summary>
public readonly struct EpochStamp
{
    private readonly ObservationEpoch? _epoch;
    private readonly long _value;

    internal EpochStamp(ObservationEpoch epoch, long value) => (_epoch, _value) = (epoch, value);

    public bool IsCurrent => _epoch is not null && _epoch.IsCurrent(_value);
}

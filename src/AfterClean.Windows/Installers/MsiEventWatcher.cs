using System.Diagnostics.Eventing.Reader;
using System.Security.Principal;
using AfterClean.Core.Candidates;
using AfterClean.Core.Installers;
using AfterClean.Core.Monitoring;
using AfterClean.Core.Observation;

namespace AfterClean.Windows.Installers;

/// <summary>
/// Subscribes to new Windows Installer events in the Application log. Needs no elevation and
/// ignores history: installs that happened while the app was not running are not inferred.
/// </summary>
public sealed class MsiEventWatcher : IMsiEventSource, IDisposable
{
    private const string Query = "*[System[Provider[@Name='MsiInstaller']]]";

    private readonly ObservationEpoch _epoch;
    private readonly ObservationQueue<MsiEvent> _queue;
    private readonly SecurityIdentifier? _user;
    private readonly Lock _gate = new();
    private EventLogWatcher? _watcher;
    private EventLogWatcher? _failed;
    private bool _disposed;

    public MsiEventWatcher(ObservationEpoch epoch, ObservationQueue<MsiEvent> queue)
    {
        (_epoch, _queue) = (epoch, queue);
        using var identity = WindowsIdentity.GetCurrent();
        _user = identity.User;
    }

    /// <summary>True after the subscription failed. Nothing is suggested until it restarts.</summary>
    public bool IsDown { get; private set; }

    /// <summary>Starts, or restarts after a failure. Returns false if that is not possible now.</summary>
    public bool TryStart()
    {
        if (Detach())
        {
            _queue.ReportLoss(); // Events in the gap are missed.
        }

        try
        {
            var watcher = new EventLogWatcher(new EventLogQuery("Application", PathType.LogName, Query));
            watcher.EventRecordWritten += (_, e) => Receive(watcher, e);
            lock (_gate)
            {
                if (_disposed)
                {
                    watcher.Dispose();
                    return false;
                }

                _watcher = watcher;
            }

            watcher.Enabled = true;
            lock (_gate)
            {
                if (_failed == watcher)
                {
                    return false; // It failed again right away.
                }

                if (IsDown)
                {
                    IsDown = false;
                    _epoch.Resume(this);
                    _queue.ReportLoss();
                }
            }

            return true;
        }
        catch (Exception)
        {
            lock (_gate)
            {
                Fail();
            }

            return false;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
        }

        Detach();
    }

    /// <summary>
    /// Disposes outside the lock: that can wait for a callback, which may itself want the lock.
    /// </summary>
    private bool Detach()
    {
        EventLogWatcher? old;
        lock (_gate)
        {
            old = _watcher;
            _watcher = null;
        }

        old?.Dispose();
        return old is not null;
    }

    private void Receive(EventLogWatcher source, EventRecordWrittenEventArgs e)
    {
        try
        {
            using var record = e.EventRecord;
            if (e.EventException is null && record is { RecordId: { } recordId, TimeCreated: { } time })
            {
                _queue.TryPublish(MsiEventParser.Parse(
                    record.Id,
                    recordId,
                    time,
                    _user is not null && record.UserId == _user,
                    _epoch.Stamp(),
                    [.. record.Properties.Select(p => p.Value)]));
                return;
            }
        }
        catch (Exception)
        {
            // Nothing may escape on this callback thread; treated as a failure below.
        }

        lock (_gate)
        {
            if (_watcher == source)
            {
                _failed = source;
                Fail();
            }
        }
    }

    private void Fail()
    {
        IsDown = true;
        _epoch.Suspend(this);
        _queue.ReportLoss();
    }
}

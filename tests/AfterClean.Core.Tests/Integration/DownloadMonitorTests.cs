using System.Runtime.CompilerServices;
using AfterClean.App;
using AfterClean.Core.Approval;
using AfterClean.Core.Archives;
using AfterClean.Core.Candidates;
using AfterClean.Core.Evidence;
using AfterClean.Core.Files;
using AfterClean.Core.Installers;
using AfterClean.Core.Monitoring;
using AfterClean.Core.Observation;
using AfterClean.Core.Storage;
using AfterClean.Core.Tests.Fakes;
using AfterClean.Core.Tests.Windows;
using AfterClean.Windows.Archives;
using AfterClean.Windows.Files;
using AfterClean.Windows.Recycling;

namespace AfterClean.Core.Tests.Integration;

/// <summary>The loops with sources that fail.</summary>
public class DownloadMonitorTests
{
    private sealed class FailingSource : IDownloadSource
    {
        public int Scans { get; private set; }
        public Action BeforeFailure { get; init; } = () => { };

        public bool IsDown => false;

        public void Start()
        {
        }

        public bool TryRestart() => true;

        public void CheckFolder()
        {
        }

        public IReadOnlyList<string> Scan() => ++Scans == 2 ? Fail() : [];

        private IReadOnlyList<string> Fail()
        {
            BeforeFailure();
            throw new IOException();
        }
    }

    private sealed class NoMsi : IMsiEventSource
    {
        public bool IsDown => false;

        public bool TryStart() => true;
    }

    [Fact]
    public async Task A12_error_in_a_loop_invalidates_everything_and_the_loop_goes_on()
    {
        var clock = new OffsetClock();
        var epoch = new ObservationEpoch();
        EpochStamp stamp = default;
        var source = new FailingSource { BeforeFailure = () => stamp = epoch.Stamp() };
        var events = new ObservationQueue<DownloadEvent>(epoch);
        var inspector = new FakeInspector();
        var downloads = new DownloadTracker(clock, inspector, new NoSnapshots());
        var errors = 0;
        await using var monitor = new DownloadMonitor(
            epoch, source, events, new NoMsi(), new(epoch), downloads,
            new(clock, downloads, null!, null!, _ => { }),
            new(clock, downloads, new NoSnapshots(), null!, null!, _ => { }),
            _ => { },
            _ => Interlocked.Increment(ref errors),
            TimeSpan.FromSeconds(1));
        monitor.Start();
        events.ReportLoss();
        await Until(() => errors == 1);
        Assert.False(stamp.IsCurrent); // Only the error handling can have ended it.

        // Losses in quick succession cause one scan.
        for (var i = 0; i < 5; i++)
        {
            events.ReportLoss();
            await Task.Delay(50);
        }

        await Until(() => source.Scans == 3);
        await Task.Delay(1500);
        Assert.Equal(3, source.Scans);
        Assert.Equal(1, errors);
    }

    private static async Task Until(Func<bool> condition)
    {
        for (var i = 0; i < 100 && !condition(); i++)
        {
            await Task.Delay(100);
        }

        Assert.True(condition());
    }

    private sealed class NoSnapshots : IFileSnapshotReader
    {
        public FileSnapshot? TryRead(string path) => null;
    }
}

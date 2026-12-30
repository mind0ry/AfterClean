using AfterClean.Core.Candidates;
using AfterClean.Core.Observation;
using AfterClean.Windows.Files;

namespace AfterClean.Core.Tests.Windows;

public sealed class DownloadWatcherTests : IDisposable
{
    private readonly TempDownloads _temp = new();
    private readonly ObservationEpoch _epoch = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public async Task A01_rename_after_download_is_reported_as_removed_and_created()
    {
        var queue = new ObservationQueue<DownloadEvent>(_epoch);
        using var watcher = new DownloadWatcher(_temp.Root, _epoch, queue);
        watcher.Start();
        var partial = _temp.Write("sub/app.msi.part");
        var final = _temp.PathOf(@"sub\app.msi");
        File.Move(partial, final);

        var seen = new List<(DownloadEventKind, string)>();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (!seen.Contains((DownloadEventKind.Created, final)) && await queue.WaitAsync(limit.Token))
        {
            while (queue.TryRead(out var e))
            {
                seen.Add((e.Kind, e.Path));
                Assert.True(e.Stamp.IsCurrent);
            }
        }

        Assert.Contains((DownloadEventKind.Removed, _temp.PathOf(@"sub\app.msi.part")), seen);
    }

    [Fact]
    public async Task A12_event_burst_is_reported_as_a_loss()
    {
        var queue = new ObservationQueue<DownloadEvent>(_epoch, capacity: 4);
        using var watcher = new DownloadWatcher(_temp.Root, _epoch, queue);
        var before = _epoch.Stamp();
        watcher.Start();
        for (var i = 0; i < 50; i++)
        {
            _temp.Write($"{i}.zip");
        }

        for (var i = 0; i < 200 && before.IsCurrent; i++)
        {
            await Task.Delay(50);
        }

        Assert.False(before.IsCurrent);
        Assert.True(queue.TakeLoss());
        Assert.Equal(50, watcher.Scan().Count);
    }

    [Fact]
    public void Scan_lists_archives_everywhere_and_installers_directly_in_the_root()
    {
        var wanted = _temp.Write("a.7z");
        _temp.Write("b.txt");
        var copy = _temp.Write("sub/deep/c.zip");
        _temp.Write("sub/d.msi");
        var installer = _temp.Write("e.msi");
        using var watcher = new DownloadWatcher(_temp.Root, _epoch, new(_epoch));

        Assert.Equal(new[] { wanted, copy, installer }.Order(), watcher.Scan().Order());
    }

    [Fact]
    public async Task A12_failed_watcher_blocks_observation_until_it_restarts()
    {
        var queue = new ObservationQueue<DownloadEvent>(_epoch);
        using var watcher = new DownloadWatcher(_temp.Root, _epoch, queue);
        watcher.Start();

        watcher.HandleError(new InternalBufferOverflowException());
        Assert.False(watcher.IsDown);
        Assert.True(_epoch.Stamp().IsCurrent);

        watcher.HandleError(new System.ComponentModel.Win32Exception(5));
        Assert.True(watcher.IsDown);
        Assert.False(_epoch.Stamp().IsCurrent);
        queue.TakeLoss();

        Assert.True(watcher.TryRestart());
        Assert.False(watcher.IsDown);
        Assert.True(_epoch.Stamp().IsCurrent);
        Assert.True(queue.TakeLoss());

        var path = _temp.Write("after.zip");
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        DownloadEvent e;
        while (!queue.TryRead(out e))
        {
            Assert.True(await queue.WaitAsync(limit.Token));
        }

        Assert.Equal(path, e.Path);
    }

    [Fact]
    public async Task A10_renaming_a_subfolder_is_reported_for_the_folder()
    {
        _temp.Write("sub/app.msi");
        var queue = new ObservationQueue<DownloadEvent>(_epoch);
        using var watcher = new DownloadWatcher(_temp.Root, _epoch, queue);
        watcher.Start();
        Directory.Move(_temp.PathOf("sub"), _temp.PathOf("moved"));

        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var seen = new List<(DownloadEventKind, string)>();
        while (!seen.Contains((DownloadEventKind.Removed, _temp.PathOf("sub"))) && await queue.WaitAsync(limit.Token))
        {
            while (queue.TryRead(out var e))
            {
                seen.Add((e.Kind, e.Path));
            }
        }
    }

    [Fact]
    public void A12_failure_during_the_restart_keeps_observation_blocked()
    {
        using var watcher = new DownloadWatcher(_temp.Root, _epoch, new(_epoch));
        watcher.Start();
        var error = new System.ComponentModel.Win32Exception(5);
        watcher.HandleError(error);

        watcher.AfterRestart = () => watcher.HandleError(error);
        Assert.False(watcher.TryRestart());
        Assert.True(watcher.IsDown);
        Assert.False(_epoch.Stamp().IsCurrent);

        watcher.AfterRestart = null;
        Assert.True(watcher.TryRestart());
        Assert.True(_epoch.Stamp().IsCurrent);
    }

    [Fact]
    public void A12_replaced_folder_blocks_observation()
    {
        using var watcher = new DownloadWatcher(_temp.Root, _epoch, new(_epoch));
        watcher.Start();
        watcher.CheckFolder();
        Assert.False(watcher.IsDown);

        Directory.Move(_temp.Root.Path, Path.Combine(_temp.Outside, "moved"));
        Directory.CreateDirectory(_temp.Root.Path);
        watcher.CheckFolder();

        Assert.True(watcher.IsDown);
        Assert.False(_epoch.Stamp().IsCurrent);
        Assert.False(watcher.TryRestart());
    }
}

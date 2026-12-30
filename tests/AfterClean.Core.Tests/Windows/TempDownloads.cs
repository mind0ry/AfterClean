using System.Diagnostics;
using System.Runtime.InteropServices;
using AfterClean.Windows.Files;
using Microsoft.Win32.SafeHandles;

namespace AfterClean.Core.Tests.Windows;

/// <summary>A throwaway folder that stands in for Downloads. Never touches the real one.</summary>
internal sealed class TempDownloads : IDisposable
{
    private readonly string _base = Directory.CreateTempSubdirectory("AfterCleanTests-").FullName;

    public TempDownloads()
    {
        Directory.CreateDirectory(Path.Combine(_base, "Downloads"));
        Outside = Directory.CreateDirectory(Path.Combine(_base, "Outside")).FullName;
        Root = WatchedFolder.TryOpen(Path.Combine(_base, "Downloads"), out var status)
            ?? throw new InvalidOperationException($"Temporary folder is not usable: {status}");
    }

    /// <summary>A second watched folder.</summary>
    public WatchedFolder OpenOutside() => WatchedFolder.TryOpen(Outside, out _)!;

    public WatchedFolder Root { get; }
    public string Outside { get; }

    public string PathOf(string relative) => Path.Combine(Root.Path, relative.Replace('/', '\\'));

    public string Write(string relative, string content = "content")
    {
        var path = PathOf(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    /// <summary>Junctions, unlike symbolic links, need no special rights.</summary>
    public static void CreateJunction(string link, string target)
    {
        using var process = Process.Start(new ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", link, target])
        {
            CreateNoWindow = true,
            RedirectStandardOutput = true,
        })!;
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
    }

    public static void CreateHardLink(string link, string existing) =>
        Assert.True(CreateHardLinkW(link, existing, 0));

    /// <summary>Makes a file look as if it had been downloaded earlier.</summary>
    public static unsafe void SetChangeTime(string path, DateTimeOffset time)
    {
        using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Write);
        var info = stackalloc long[5]; // FILE_BASIC_INFO; zero leaves a field unchanged
        info[3] = time.ToFileTime();
        Assert.True(SetFileInformationByHandle(handle, 0, info, 40));
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern unsafe bool SetFileInformationByHandle(SafeFileHandle file, int type, void* info, uint size);

    public void Dispose()
    {
        // Remove junctions themselves first, so that nothing behind them is touched.
        foreach (var link in new DirectoryInfo(_base).EnumerateDirectories("*", SearchOption.AllDirectories)
            .Where(d => d.Attributes.HasFlag(FileAttributes.ReparsePoint)).ToList())
        {
            link.Delete();
        }

        Directory.Delete(_base, recursive: true);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLinkW(string link, string existing, nint security);
}

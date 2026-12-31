using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using AfterClean.Mac.Files;

namespace AfterClean.Mac.Tests;

/// <summary>A watched folder and a pretended Trash in the temporary folder.</summary>
internal sealed class TempFolder : IDisposable
{
    private readonly string _base = Directory.CreateTempSubdirectory("AfterClean-").FullName;

    public TempFolder()
    {
        if (_base.StartsWith("/var/", StringComparison.Ordinal))
        {
            _base = "/private" + _base; // /var is a link
        }

        Root = Directory.CreateDirectory(_base + "/watched").FullName;
        Outside = Directory.CreateDirectory(_base + "/outside").FullName;
        Trash = Directory.CreateDirectory(_base + "/trash").FullName;
        Folder = MacFolder.TryOpen(Root, out _)!;
        Scope = new([Folder]);
    }

    public string Root { get; }
    public string Outside { get; }
    public string Trash { get; }
    public MacFolder Folder { get; }
    public MacScope Scope { get; }

    public string Write(string relative, string content = "content")
    {
        var path = Path.Combine(Root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    public string Zip(string name, params (string Name, string Content)[] files) => Zip(name, null, files);

    public string Zip(string name, Encoding? names, params (string Name, string Content)[] files)
    {
        var path = Path.Combine(Root, name);
        using var file = File.Create(path);
        using var zip = new ZipArchive(file, ZipArchiveMode.Create, false, names);
        foreach (var (entry, content) in files)
        {
            using var stream = zip.CreateEntry(entry).Open();
            stream.Write(Encoding.UTF8.GetBytes(content));
        }

        return path;
    }

    public static void Run(string program, params string[] arguments)
    {
        using var process = Process.Start(new ProcessStartInfo(program, arguments) { RedirectStandardOutput = true })!;
        process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
    }

    public void Dispose() => Directory.Delete(_base, recursive: true);
}

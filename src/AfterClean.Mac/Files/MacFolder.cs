using AfterClean.Core.Files;

namespace AfterClean.Mac.Files;

/// <summary>
/// A watched folder, bound to the identity it had when it was opened. Must be a plain folder
/// below the home folder and on the same local disk.
/// </summary>
internal sealed class MacFolder
{
    private readonly (ulong Volume, UInt128 Id) _identity;

    private MacFolder(string path, (ulong, UInt128) identity) => (Path, _identity) = (path, identity);

    public ulong Volume => _identity.Volume;

    /// <summary>Full path in composed form, without a trailing separator.</summary>
    public string Path { get; }

    public static string Home { get; } = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).Normalize();

    public static IReadOnlyList<string> GetDefaults() => [Home + "/Downloads", Home + "/Desktop", Home + "/Documents"];

    /// <summary>Returns null, with the reason, when the folder is not supported.</summary>
    public static MacFolder? TryOpen(string path, out FileStatus status)
    {
        try
        {
            if (!System.IO.Path.IsPathFullyQualified(path))
            {
                status = FileStatus.UnsupportedType;
                return null;
            }

            var full = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(path)).Normalize();
            using var handle = Native.Open(full);
            var facts = Native.Read(handle);
            status = !facts.IsFolder ? FileStatus.UnsupportedType
                : !Native.IsLocalVolume(handle) || facts.Snapshot.VolumeSerial != Native.Read(Home).Snapshot.VolumeSerial
                    ? FileStatus.UnsupportedVolume
                : FileStatus.Verified;

            // The path as it is on disk, because letter case usually does not matter.
            return status == FileStatus.Verified
                ? new(Native.GetPath(handle), (facts.Snapshot.VolumeSerial, facts.Snapshot.FileId)) : null;
        }
        catch (Exception e)
        {
            status = Native.ToStatus(e);
            return null;
        }
    }

    /// <summary>
    /// Only folders strictly below the home folder, without the Library, Applications
    /// and hidden folders, where programs keep their files (and where the Trash is).
    /// </summary>
    public static bool IsSuitable(string path) =>
        path.StartsWith(Home + '/', StringComparison.OrdinalIgnoreCase)
        && path[(Home.Length + 1)..].Split('/') is [{ Length: > 0 } top, ..] parts
        && !top.Equals("Library", StringComparison.OrdinalIgnoreCase)
        && !top.Equals("Applications", StringComparison.OrdinalIgnoreCase)
        && !parts.Any(p => p.StartsWith('.'))
        && !IsInsideApp(path + '/');

    /// <summary>True for anything that belongs to a program, wherever it lies.</summary>
    public static bool IsInsideApp(string path) => path.Contains(".app/", StringComparison.OrdinalIgnoreCase);

    /// <summary>A folder inside another one is left out, because its events would arrive twice.</summary>
    public static IReadOnlyList<MacFolder> OpenAll(IEnumerable<string> paths) => OpenAll(paths, IsSuitable);

    internal static IReadOnlyList<MacFolder> OpenAll(IEnumerable<string> paths, Func<string, bool> isSuitable)
    {
        var opened = paths.Select(p => TryOpen(p, out _)).OfType<MacFolder>()
            .Where(f => isSuitable(f.Path))
            .DistinctBy(f => f.Path, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return [.. opened.Where(f => !opened.Any(o => o.Contains(f.Path)))];
    }

    /// <summary>True if the path is strictly below this folder, in normal form.</summary>
    public bool Contains(string path) =>
        path.Length > Path.Length + 1
        && path.StartsWith(Path + '/', StringComparison.OrdinalIgnoreCase)
        && System.IO.Path.GetFullPath(path) == path
        && path[^1] != '/';

    /// <summary>True if the path still leads to the folder that was opened.</summary>
    public bool IsUnchanged()
    {
        try
        {
            using var handle = Native.Open(Path);
            var now = Native.Read(handle).Snapshot;
            return (now.VolumeSerial, now.FileId) == _identity;
        }
        catch (Exception)
        {
            return false;
        }
    }
}

/// <summary>Where files may be read and offered: the watched folders and nothing else.</summary>
internal sealed class MacScope(IReadOnlyList<MacFolder> folders)
{
    public bool Contains(string path) => folders.Any(f => f.Contains(path));

    /// <summary>False for a disk or network share that is mounted inside a watched folder.</summary>
    public bool IsOnVolume(FileFacts facts) => folders.Any(f => f.Volume == facts.Snapshot.VolumeSerial);

    /// <summary>
    /// By path, and that its watched folder is still the same one. Links are refused by
    /// <see cref="Native.Open"/>, which every reader uses after this.
    /// </summary>
    public FileStatus CheckLocation(string path) =>
        folders.FirstOrDefault(f => f.Contains(path)) is not { } folder ? FileStatus.OutsideRoot
        : folder.IsUnchanged() ? FileStatus.Verified : FileStatus.RootChanged;

    /// <summary>For a folder of extracted files, which may be a watched folder itself.</summary>
    public bool IsFolderInScope(string path)
    {
        if (folders.FirstOrDefault(f => f.Path.Equals(path, StringComparison.OrdinalIgnoreCase)) is { } root)
        {
            return root.IsUnchanged();
        }

        if (CheckLocation(path) != FileStatus.Verified)
        {
            return false;
        }

        try
        {
            using var handle = Native.Open(path);
            return Native.Read(handle) is { IsFolder: true, IsPlaceholder: false } facts && IsOnVolume(facts);
        }
        catch (Exception)
        {
            return false;
        }
    }
}

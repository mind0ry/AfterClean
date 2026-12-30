using AfterClean.Core.Files;

namespace AfterClean.Windows.Files;

/// <summary>
/// The observed folder, bound to the identity it had when it was opened. Rejects anything that
/// is not a plain folder on a local fixed NTFS volume.
/// </summary>
public sealed class WatchedFolder : IFileScope
{
    private readonly (ulong Volume, UInt128 Id) _identity;

    private WatchedFolder(string path, (ulong, UInt128) identity) => (Path, _identity) = (path, identity);

    /// <summary>Full path without a trailing separator.</summary>
    public string Path { get; }

    /// <summary>Returns null, with the reason, when the folder is not supported.</summary>
    public static WatchedFolder? TryOpen(string path, out FileStatus status)
    {
        try
        {
            if (!System.IO.Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal))
            {
                status = FileStatus.UnsupportedVolume;
                return null;
            }

            var full = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(path));
            if (!LocalDrive.IsSupported(full))
            {
                status = FileStatus.UnsupportedVolume;
                return null;
            }

            using var handle = NativeMethods.OpenForMetadata(full);
            var attributes = File.GetAttributes(handle);
            if (!attributes.HasFlag(FileAttributes.Directory)
                || System.IO.Path.GetPathRoot(full) == full
                || PathChecks.HasReparsePoint(full))
            {
                status = attributes.HasFlag(FileAttributes.Directory)
                    ? FileStatus.LinkInPath : FileStatus.UnsupportedType;
                return null;
            }

            status = FileStatus.Verified;

            // The final path also expands short (8.3) names.
            return new(NativeMethods.GetFinalPath(handle), NativeMethods.GetFileId(handle));
        }
        catch (Exception e)
        {
            status = PathChecks.ToStatus(e);
            return null;
        }
    }

    /// <summary>
    /// False for folders that belong to Windows, to installed programs or to application data,
    /// for any folder that contains one of them, such as the whole user profile, and for the
    /// profiles of other users.
    /// </summary>
    public static bool IsSuitable(string path)
    {
        // The same folders on any drive, for example programs installed on D:.
        string[] reserved =
        [
            "System Volume Information", "Recovery", "Config.Msi", "MSOCache", "Windows",
            "Windows.old", "WindowsApps", "Program Files", "Program Files (x86)", "ProgramData",
        ];
        if (path.Split('\\') is [_, var top, ..]
            && (top.StartsWith('$') || reserved.Contains(top, StringComparer.OrdinalIgnoreCase)))
        {
            return false;
        }

        Environment.SpecialFolder[] excluded =
        [
            Environment.SpecialFolder.Windows,
            Environment.SpecialFolder.ProgramFiles,
            Environment.SpecialFolder.ProgramFilesX86,
            Environment.SpecialFolder.CommonApplicationData,
            Environment.SpecialFolder.ApplicationData,
            Environment.SpecialFolder.LocalApplicationData,
        ];
        var own = System.IO.Path.TrimEndingDirectorySeparator(path) + '\\';
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (own.StartsWith(System.IO.Path.GetDirectoryName(profile) + '\\', StringComparison.OrdinalIgnoreCase)
            && !own.StartsWith(profile + '\\', StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return excluded
            .Select(Environment.GetFolderPath)
            .Append(profile + @"\AppData") // also covers LocalLow
            .Where(f => f.Length > 0)
            .Select(f => f + '\\')
            .All(f => !own.StartsWith(f, StringComparison.OrdinalIgnoreCase)
                && !f.StartsWith(own, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>True if the path is strictly below the root by path component, in normal form.</summary>
    public bool Contains(string path) =>
        System.IO.Path.IsPathFullyQualified(path)
        && string.Equals(System.IO.Path.GetFullPath(path), path, StringComparison.OrdinalIgnoreCase)
        && path.StartsWith(Path + '\\', StringComparison.OrdinalIgnoreCase)
        && path.Length > Path.Length + 1
        && path.IndexOf(':', 2) < 0;

    /// <summary>
    /// Verified when the path is in the root, the root is still the same folder, and no part of
    /// the path from the drive down is a reparse point.
    /// </summary>
    public FileStatus CheckLocation(string path)
    {
        if (!Contains(path))
        {
            return FileStatus.OutsideRoot;
        }

        return !IsUnchanged() ? FileStatus.RootChanged
            : PathChecks.HasReparsePoint(path) ? FileStatus.LinkInPath : FileStatus.Verified;
    }

    public bool IsFolderInScope(string folder) =>
        string.Equals(folder, Path, StringComparison.OrdinalIgnoreCase)
            ? IsUnchanged() && !PathChecks.HasReparsePoint(folder)
            : CheckLocation(folder) == FileStatus.Verified;

    /// <summary>
    /// Opens the folders that can be watched. A folder inside another one is left out, because
    /// its events would arrive twice.
    /// </summary>
    public static IReadOnlyList<WatchedFolder> OpenAll(IEnumerable<string> paths) => OpenAll(paths, IsSuitable);

    internal static IReadOnlyList<WatchedFolder> OpenAll(IEnumerable<string> paths, Func<string, bool> isSuitable)
    {
        var opened = paths.Select(p => TryOpen(p, out _)).OfType<WatchedFolder>()
            .Where(f => isSuitable(f.Path))
            .DistinctBy(f => f.Path, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return [.. opened.Where(f => !opened.Any(o => o.Contains(f.Path)))];
    }

    /// <summary>True if the path still leads to the folder that was opened. May throw.</summary>
    public bool IsUnchanged()
    {
        using var handle = NativeMethods.OpenForMetadata(Path);
        return NativeMethods.GetFileId(handle) == _identity;
    }
}

using AfterClean.Core.Files;

namespace AfterClean.Windows.Files;

/// <summary>Where files may be read and offered.</summary>
public interface IFileScope
{
    /// <summary>By the path alone, in normal form.</summary>
    bool Contains(string path);

    /// <summary>Verified when the path is in scope and no part of it is a link. May throw.</summary>
    FileStatus CheckLocation(string path);

    /// <summary>For the folder of extracted files, which may be a watched folder itself. May throw.</summary>
    bool IsFolderInScope(string folder);
}

/// <summary>
/// Archives and extracted files must be in a watched folder. Installers may be anywhere on a
/// local fixed NTFS drive, except in folders of Windows, programs, application data and other
/// users, because Windows itself reports their exact path.
/// </summary>
public sealed class FileScope : IFileScope
{
    private readonly IReadOnlyList<WatchedFolder> _folders;
    private readonly Func<string, bool> _isSuitable;

    public FileScope(IReadOnlyList<WatchedFolder> folders)
        : this(folders, WatchedFolder.IsSuitable)
    {
    }

    /// <summary>For tests, whose temporary folder is inside the application data.</summary>
    internal FileScope(IReadOnlyList<WatchedFolder> folders, Func<string, bool> isSuitable) =>
        (_folders, _isSuitable) = (folders, isSuitable);

    public bool Contains(string path) => FindFolder(path) is not null || IsLocalInstaller(path);

    public FileStatus CheckLocation(string path)
    {
        if (FindFolder(path) is { } folder)
        {
            return folder.CheckLocation(path);
        }

        if (!IsLocalInstaller(path))
        {
            return FileStatus.OutsideRoot;
        }

        return !LocalDrive.IsSupported(path) ? FileStatus.UnsupportedVolume
            : PathChecks.HasReparsePoint(path) ? FileStatus.LinkInPath : FileStatus.Verified;
    }

    public bool IsFolderInScope(string folder) => _folders.Any(f => f.IsFolderInScope(folder));

    private WatchedFolder? FindFolder(string path) => _folders.FirstOrDefault(f => f.Contains(path));

    private bool IsLocalInstaller(string path) =>
        Path.GetExtension(path).Equals(".msi", StringComparison.OrdinalIgnoreCase)
        && Path.IsPathFullyQualified(path)
        && !path.StartsWith(@"\\", StringComparison.Ordinal)
        && string.Equals(Path.GetFullPath(path), path, StringComparison.OrdinalIgnoreCase)
        && path.IndexOf(':', 2) < 0
        && Path.GetDirectoryName(path) is { } folder
        && (folder == Path.GetPathRoot(path) || _isSuitable(folder));
}

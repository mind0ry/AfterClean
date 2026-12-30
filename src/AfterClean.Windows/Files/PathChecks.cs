using System.ComponentModel;
using AfterClean.Core.Files;

namespace AfterClean.Windows.Files;

internal static class PathChecks
{
    /// <summary>
    /// Links, and cloud files whose content is not on disk. Windows can hide the reparse
    /// attribute of the latter, but not the recall ones.
    /// </summary>
    public static bool IsLinkOrPlaceholder(FileAttributes attributes)
    {
        const FileAttributes recallOnOpen = (FileAttributes)0x40000;
        const FileAttributes recallOnDataAccess = (FileAttributes)0x400000;
        return (attributes
            & (FileAttributes.ReparsePoint | FileAttributes.Offline | recallOnOpen | recallOnDataAccess)) != 0;
    }

    public static bool HasReparsePoint(string path)
    {
        for (var current = path; current is not null; current = Path.GetDirectoryName(current))
        {
            using var handle = NativeMethods.OpenForMetadata(current);
            if (IsLinkOrPlaceholder(File.GetAttributes(handle)))
            {
                return true;
            }
        }

        return false;
    }

    public static FileStatus ToStatus(Exception e) => e switch
    {
        FileNotFoundException or DirectoryNotFoundException => FileStatus.Missing,
        UnauthorizedAccessException => FileStatus.AccessDenied,
        IOException { HResult: unchecked((int)0x80070020) or unchecked((int)0x80070021) } => FileStatus.InUse,
        Win32Exception { NativeErrorCode: 32 or 33 } => FileStatus.InUse,
        _ => FileStatus.Error,
    };
}

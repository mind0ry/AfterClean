using System.Runtime.InteropServices;

namespace AfterClean.Windows.Files;

public static class KnownFolders
{
    private static readonly Guid Downloads = new("374DE290-123F-4565-9164-39C4925E467B");

    /// <summary>Downloads, Desktop and Documents as set in Windows, as far as they exist.</summary>
    public static IReadOnlyList<string> GetDefaults() =>
    [
        .. new[]
        {
            GetDownloads(),
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        }.OfType<string>().Where(p => p.Length > 0),
    ];

    private static string? GetDownloads()
    {
        var result = SHGetKnownFolderPath(Downloads, 0, 0, out var path);
        try
        {
            return result == 0 ? Marshal.PtrToStringUni(path) : null;
        }
        finally
        {
            Marshal.FreeCoTaskMem(path);
        }
    }

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHGetKnownFolderPath(in Guid id, uint flags, nint token, out nint path);
}

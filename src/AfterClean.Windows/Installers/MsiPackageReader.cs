using System.Runtime.InteropServices;
using AfterClean.Core.Installers;
using AfterClean.Windows.Files;

namespace AfterClean.Windows.Installers;

/// <summary>Reads the Property table through a read-only database handle. Never installs.</summary>
public sealed class MsiPackageReader(IFileScope scope) : IMsiPackageReader
{
    private const uint Success = 0;

    public Task<MsiPackage?> TryReadAsync(string path, CancellationToken cancellationToken) =>
        Task.Run(() => TryRead(path), cancellationToken);

    private MsiPackage? TryRead(string path)
    {
        // Held open so that the path cannot be pointed at another file while it is parsed.
        using var file = VerifiedFile.TryOpen(scope, path, out _);
        if (file is null)
        {
            return null;
        }

        uint database = 0;
        try
        {
            return MsiOpenDatabaseW(path, 0 /* MSIDBOPEN_READONLY */, out database) == Success
                && Guid.TryParseExact(ReadProperty(database, "ProductCode"), "B", out var code)
                ? new(file.Snapshot, code, ReadProperty(database, "ProductName")) : null;
        }
        finally
        {
            Close(database);
        }
    }

    /// <summary>The name is always one of the constants above, never input.</summary>
    private static string? ReadProperty(uint database, string name)
    {
        uint view = 0, record = 0;
        try
        {
            if (MsiDatabaseOpenViewW(
                    database, $"SELECT `Value` FROM `Property` WHERE `Property`='{name}'", out view) != Success
                || MsiViewExecute(view, 0) != Success
                || MsiViewFetch(view, out record) != Success)
            {
                return null;
            }

            var buffer = new char[256];
            var length = (uint)buffer.Length;
            return MsiRecordGetStringW(record, 1, buffer, ref length) == Success
                ? new(buffer, 0, (int)length) : null;
        }
        finally
        {
            Close(record);
            Close(view);
        }
    }

    private static void Close(uint handle)
    {
        if (handle != 0)
        {
            _ = MsiCloseHandle(handle);
        }
    }

    [DllImport("msi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint MsiOpenDatabaseW(string path, nint persist, out uint database);

    [DllImport("msi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint MsiDatabaseOpenViewW(uint database, string query, out uint view);

    [DllImport("msi.dll", ExactSpelling = true)]
    private static extern uint MsiViewExecute(uint view, uint record);

    [DllImport("msi.dll", ExactSpelling = true)]
    private static extern uint MsiViewFetch(uint view, out uint record);

    [DllImport("msi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint MsiRecordGetStringW(uint record, uint field, [Out] char[] value, ref uint length);

    [DllImport("msi.dll", ExactSpelling = true)]
    private static extern uint MsiCloseHandle(uint handle);
}

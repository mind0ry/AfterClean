using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace AfterClean.Windows.Files;

/// <summary>Read-only file metadata calls.</summary>
internal static class NativeMethods
{
    private const uint ShareAll = 0x7; // read | write | delete
    private const uint OpenExisting = 3;
    private const uint BackupSemantics = 0x02000000; // required to open directories
    private const uint OpenReparsePoint = 0x00200000; // open the link itself, not its target
    private const uint ReadAttributes = 0x80;
    private const uint DeleteAccess = 0x10000;

    /// <summary>Opens a file or folder for metadata only, without following a final link.</summary>
    public static SafeFileHandle OpenForMetadata(string path)
    {
        var handle = CreateFileW(
            path.StartsWith(@"\\", StringComparison.Ordinal) ? path : @"\\?\" + path, // allows long paths
            ReadAttributes, ShareAll, 0, OpenExisting, BackupSemantics | OpenReparsePoint, 0);
        if (handle.IsInvalid)
        {
            var error = Marshal.GetLastPInvokeError();
            handle.Dispose();
            throw error switch
            {
                2 or 3 => new FileNotFoundException(null, path),
                5 => new UnauthorizedAccessException(),
                _ => new Win32Exception(error),
            };
        }

        return handle;
    }

    /// <summary>
    /// True if another program has the file open without letting it be moved. Asks for the right to
    /// delete, but does not delete anything.
    /// </summary>
    public static bool IsMoveBlocked(string path)
    {
        using var handle = CreateFileW(
            path.StartsWith(@"\\", StringComparison.Ordinal) ? path : @"\\?\" + path,
            DeleteAccess, ShareAll, 0, OpenExisting, OpenReparsePoint, 0);
        return handle.IsInvalid && Marshal.GetLastPInvokeError() == 32; // ERROR_SHARING_VIOLATION
    }

    public static (ulong Volume, UInt128 Id) GetFileId(SafeFileHandle handle)
    {
        Span<byte> info = stackalloc byte[24]; // FILE_ID_INFO: ULONGLONG + FILE_ID_128
        Query(handle, 18, info);
        return (BinaryPrimitives.ReadUInt64LittleEndian(info), BinaryPrimitives.ReadUInt128LittleEndian(info[8..]));
    }

    /// <summary>Changes with any write, rename or metadata change; programs cannot easily set it.</summary>
    public static DateTimeOffset GetChangeTime(SafeFileHandle handle)
    {
        Span<byte> info = stackalloc byte[40]; // FILE_BASIC_INFO: 4 * LARGE_INTEGER + DWORD, padded
        Query(handle, 0, info);
        return DateTimeOffset.FromFileTime(BinaryPrimitives.ReadInt64LittleEndian(info[24..])).ToUniversalTime();
    }

    public static uint GetLinkCount(SafeFileHandle handle)
    {
        Span<byte> info = stackalloc byte[24]; // FILE_STANDARD_INFO: 2 * LARGE_INTEGER + DWORD + 2 * BOOLEAN
        Query(handle, 1, info);
        return BinaryPrimitives.ReadUInt32LittleEndian(info[16..]);
    }

    public static string GetFinalPath(SafeFileHandle handle)
    {
        var buffer = new char[32768];
        var length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Length, 0);
        if (length == 0 || length >= buffer.Length)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }

        var path = new string(buffer, 0, (int)length);
        return path.StartsWith(@"\\?\", StringComparison.Ordinal)
            && !path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase) ? path[4..] : path;
    }

    private static unsafe void Query(SafeFileHandle handle, int infoClass, Span<byte> info)
    {
        fixed (byte* p = info)
        {
            if (!GetFileInformationByHandleEx(handle, infoClass, p, (uint)info.Length))
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            }
        }
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern SafeFileHandle CreateFileW(
        string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern unsafe bool GetFileInformationByHandleEx(
        SafeFileHandle file, int infoClass, byte* info, uint size);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint GetFinalPathNameByHandleW(
        SafeFileHandle file, [Out] char[] path, uint length, uint flags);
}

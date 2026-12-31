using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using AfterClean.Core.Files;
using Microsoft.Win32.SafeHandles;

namespace AfterClean.Mac.Files;

/// <summary>What the file system says about one file.</summary>
/// <param name="ChangedAt">Set by the system on every change, also of attributes only.</param>
internal sealed record FileFacts(
    FileSnapshot Snapshot, ushort Type, ushort Links, uint Flags, DateTimeOffset ChangedAt)
{
    /// <summary>The content is in iCloud only; reading the file would download it.</summary>
    private const uint Dataless = 0x40000000;

    public bool IsFile => Type == 0x8000;
    public bool IsFolder => Type == 0x4000;
    public bool IsLink => Type == 0xA000;
    public bool IsPlaceholder => (Flags & Dataless) != 0;
}

/// <summary>System calls, for 64-bit ARM only (the layouts and the variadic call depend on it).</summary>
internal static unsafe partial class Native
{
    private const int StatSize = 144;
    private const int StatfsSize = 2168;
    private const int PathMax = 1024;

    // O_RDONLY | O_NONBLOCK | O_CLOEXEC | O_NOFOLLOW_ANY: refuses a link anywhere in the path.
    private const int OpenFlags = 0x4 | 0x1000000 | 0x20000000;
    private const int GetPathCommand = 50;
    private const uint LocalVolume = 0x1000;

    /// <summary>Opens a file or folder for reading. Fails if any part of the path is a link.</summary>
    public static SafeFileHandle Open(string path)
    {
        var fd = open(path, OpenFlags);
        return fd >= 0 ? new(fd, ownsHandle: true) : throw LastError();
    }

    public static FileFacts Read(SafeFileHandle handle)
    {
        var buffer = stackalloc byte[StatSize];
        return fstat(handle, buffer) == 0 ? Parse(new(buffer, StatSize)) : throw LastError();
    }

    /// <summary>Of the link itself, if the path leads to one.</summary>
    public static FileFacts Read(string path)
    {
        var buffer = stackalloc byte[StatSize];
        return lstat(path, buffer) == 0 ? Parse(new(buffer, StatSize)) : throw LastError();
    }

    public static byte[] ReadLink(string path)
    {
        var buffer = stackalloc byte[PathMax];
        var length = readlink(path, buffer, PathMax);
        return length is >= 0 and < PathMax ? new ReadOnlySpan<byte>(buffer, (int)length).ToArray() : throw LastError();
    }

    /// <summary>Where the open file is now, also after it was moved.</summary>
    public static string GetPath(SafeFileHandle handle)
    {
        var buffer = stackalloc byte[PathMax];

        // Variadic arguments are on the stack on Apple ARM, so the registers are filled up first.
        return fcntl(handle, GetPathCommand, 0, 0, 0, 0, 0, 0, buffer) == 0
            ? Encoding.UTF8.GetString(MemoryMarshal.CreateReadOnlySpanFromNullTerminated(buffer)).Normalize()
            : throw LastError();
    }

    /// <summary>When the file came into its folder. Programs cannot set it, unlike the write time.</summary>
    public static DateTimeOffset? GetAddedTime(SafeFileHandle handle) => GetAddedTime(handle, null);

    /// <summary>Of the link itself, if the path leads to one.</summary>
    public static DateTimeOffset? GetAddedTime(string path) => GetAddedTime(null, path);

    private static DateTimeOffset? GetAddedTime(SafeFileHandle? handle, string? path)
    {
        const uint noFollow = 1;
        Span<byte> request = stackalloc byte[24];
        request.Clear();
        BinaryPrimitives.WriteUInt16LittleEndian(request, 5); // ATTR_BIT_MAP_COUNT
        BinaryPrimitives.WriteUInt32LittleEndian(request[4..], 0x10000000); // ATTR_CMN_ADDEDTIME
        Span<byte> reply = stackalloc byte[20];
        reply.Clear();
        fixed (byte* list = request, data = reply)
        {
            var result = handle is not null
                ? fgetattrlist(handle, list, data, (nuint)reply.Length, 0)
                : getattrlist(path!, list, data, (nuint)reply.Length, noFollow);
            return result == 0
                && BinaryPrimitives.ReadUInt32LittleEndian(reply) == reply.Length ? ToTime(reply[4..]) : null;
        }
    }

    /// <summary>A local APFS or HFS+ volume.</summary>
    public static bool IsLocalVolume(SafeFileHandle handle)
    {
        var buffer = stackalloc byte[StatfsSize];
        if (fstatfs(handle, buffer) != 0)
        {
            throw LastError();
        }

        var data = new ReadOnlySpan<byte>(buffer, StatfsSize);
        var type = data.Slice(72, 16);
        return (BinaryPrimitives.ReadUInt32LittleEndian(data[64..]) & LocalVolume) != 0
            && (type.StartsWith("apfs\0"u8) || type.StartsWith("hfs\0"u8));
    }

    public static FileStatus ToStatus(Exception e) => e switch
    {
        FileNotFoundException or DirectoryNotFoundException => FileStatus.Missing,
        UnauthorizedAccessException => FileStatus.AccessDenied,
        Win32Exception { NativeErrorCode: 2 or 20 } => FileStatus.Missing, // ENOENT, ENOTDIR
        Win32Exception { NativeErrorCode: 1 or 13 } => FileStatus.AccessDenied, // EPERM, EACCES
        Win32Exception { NativeErrorCode: 62 } => FileStatus.LinkInPath, // ELOOP
        _ => FileStatus.Error,
    };

    private static FileFacts Parse(ReadOnlySpan<byte> s) => new(
        new(
            BinaryPrimitives.ReadUInt32LittleEndian(s),
            BinaryPrimitives.ReadUInt64LittleEndian(s[8..]),
            BinaryPrimitives.ReadInt64LittleEndian(s[96..]),
            ToTime(s[48..])),
        (ushort)(BinaryPrimitives.ReadUInt16LittleEndian(s[4..]) & 0xF000),
        BinaryPrimitives.ReadUInt16LittleEndian(s[6..]),
        BinaryPrimitives.ReadUInt32LittleEndian(s[116..]),
        ToTime(s[64..]));

    private static DateTimeOffset ToTime(ReadOnlySpan<byte> time) =>
        DateTimeOffset.UnixEpoch.AddTicks(
            (BinaryPrimitives.ReadInt64LittleEndian(time) * TimeSpan.TicksPerSecond)
            + (BinaryPrimitives.ReadInt64LittleEndian(time[8..]) / 100));

    private static Win32Exception LastError() => new(Marshal.GetLastPInvokeError());

    [LibraryImport("libSystem", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int open(string path, int flags);

    [LibraryImport("libSystem", SetLastError = true)]
    private static partial int fstat(SafeFileHandle fd, byte* buffer);

    [LibraryImport("libSystem", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int lstat(string path, byte* buffer);

    [LibraryImport("libSystem", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint readlink(string path, byte* buffer, nuint size);

    [LibraryImport("libSystem", SetLastError = true)]
    private static partial int fcntl(
        SafeFileHandle fd, int command, nint r2, nint r3, nint r4, nint r5, nint r6, nint r7, byte* argument);

    [LibraryImport("libSystem", SetLastError = true)]
    private static partial int fgetattrlist(SafeFileHandle fd, byte* list, byte* buffer, nuint size, uint options);

    [LibraryImport("libSystem", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int getattrlist(string path, byte* list, byte* buffer, nuint size, uint options);

    [LibraryImport("libSystem", SetLastError = true)]
    private static partial int fstatfs(SafeFileHandle fd, byte* buffer);
}

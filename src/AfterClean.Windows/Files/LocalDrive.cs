using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace AfterClean.Windows.Files;

internal static class LocalDrive
{
    /// <summary>
    /// True for an NTFS volume on a drive inside the PC. Windows calls external hard disks fixed
    /// too, so the connection is asked for; if it is not known, the drive is not supported.
    /// </summary>
    public static bool IsSupported(string path)
    {
        var drive = new DriveInfo(path[..1]);
        return drive.DriveType == DriveType.Fixed && drive.DriveFormat == "NTFS"
            && GetBusType(path[0]) is { } bus && IsInternal(bus);
    }

    /// <summary>
    /// SCSI (virtual machines), ATA, RAID, SAS, SATA, MMC, Storage Spaces, NVMe and UFS. Not USB,
    /// networks or virtual disks, whose file may be anywhere.
    /// </summary>
    internal static bool IsInternal(uint busType) => busType is 1 or 3 or 8 or 10 or 11 or 13 or 16 or 17 or 19;

    private static unsafe uint? GetBusType(char letter)
    {
        // No access rights are needed, or asked for, to read the properties.
        using var volume = CreateFileW($@"\\.\{letter}:", 0, 3 /* share read, write */, 0, 3 /* existing */, 0, 0);
        if (volume.IsInvalid)
        {
            return null;
        }

        var query = stackalloc byte[12]; // STORAGE_PROPERTY_QUERY; zeros ask for the device descriptor
        new Span<byte>(query, 12).Clear();
        var descriptor = stackalloc byte[1024]; // STORAGE_DEVICE_DESCRIPTOR; the bus type is at 28
        return DeviceIoControl(volume, 0x2D1400, query, 12, descriptor, 1024, out var returned, 0) && returned >= 32
            ? BinaryPrimitives.ReadUInt32LittleEndian(new ReadOnlySpan<byte>(descriptor + 28, 4)) : null;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern SafeFileHandle CreateFileW(
        string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern unsafe bool DeviceIoControl(
        SafeFileHandle device, uint code, void* input, uint inputSize, void* output, uint outputSize,
        out uint returned, nint overlapped);
}

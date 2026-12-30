using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace AfterClean.Windows.Recycling;

internal interface IRecycleBinSettings
{
    /// <summary>True only if the bin is known to be on for this volume and large enough.</summary>
    bool CanHold(string path, long size);
}

/// <summary>
/// Reads (never writes) the current user's Recycle Bin settings. The documentation does not say
/// what the shell does when the bin is off or too small, so that is ruled out beforehand.
/// </summary>
internal sealed class RecycleBinSettings : IRecycleBinSettings
{
    private const string Bin = @"Software\Microsoft\Windows\CurrentVersion\Explorer\BitBucket";
    private const string Policy = @"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer";

    public bool CanHold(string path, long size)
    {
        try
        {
            var volume = new char[64];
            if (!GetVolumeNameForVolumeMountPointW(Path.GetPathRoot(path)!, volume, (uint)volume.Length))
            {
                return false;
            }

            // \\?\Volume{guid}\ -> {guid}
            var name = new string(volume).TrimEnd('\0');
            var id = name[name.IndexOf('{')..(name.IndexOf('}') + 1)];
            using var global = Registry.CurrentUser.OpenSubKey(Bin);
            using var settings = Registry.CurrentUser.OpenSubKey($@"{Bin}\Volume\{id}");
            return Allows(
                settings?.GetValue("NukeOnDelete"),
                settings?.GetValue("MaxCapacity"),
                global?.GetValue("NukeOnDelete"),
                IsPolicySet(Registry.CurrentUser) || IsPolicySet(Registry.LocalMachine),
                size);
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Missing settings are not assumed to be the defaults.</summary>
    internal static bool Allows(
        object? nukeOnDelete, object? maxCapacityMegabytes, object? globalNukeOnDelete, bool disabledByPolicy, long size) =>
        !disabledByPolicy
        && nukeOnDelete is 0
        && globalNukeOnDelete is null or 0
        && maxCapacityMegabytes is int megabytes
        && size < (uint)megabytes * 1024L * 1024L;

    private static bool IsPolicySet(RegistryKey hive)
    {
        using var key = hive.OpenSubKey(Policy);
        return key?.GetValue("NoRecycleFiles") is not (null or 0);
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumeNameForVolumeMountPointW(string mountPoint, [Out] char[] name, uint length);
}

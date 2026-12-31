using System.Diagnostics.CodeAnalysis;

namespace AfterClean.Core.Archives;

/// <summary>Turns an untrusted entry name into a safe relative path, or refuses it.</summary>
public static class ArchiveEntryPath
{
    public const int MaxLength = 1000;
    public const int MaxParts = 64;

    public static bool TryNormalize(string? entryName, [NotNullWhen(true)] out string? relativePath)
    {
        relativePath = null;
        if (string.IsNullOrEmpty(entryName) || entryName.Length > MaxLength)
        {
            return false;
        }

        if (OperatingSystem.IsMacOS())
        {
            return TryNormalizeMac(entryName, out relativePath);
        }

        // An empty part covers absolute, UNC, doubled and trailing separators.
        var parts = entryName.Split('/', '\\');
        if (parts.Length > MaxParts || !parts.All(IsSafeName))
        {
            return false;
        }

        relativePath = string.Join('\\', parts);
        return true;
    }

    /// <summary>
    /// macOS allows more names, but a backslash or colon means something else to other programs.
    /// Accented and Korean letters have two forms there, so all names are compared in one.
    /// </summary>
    private static bool TryNormalizeMac(string entryName, [NotNullWhen(true)] out string? relativePath)
    {
        relativePath = null;
        var parts = entryName.Split('/');
        if (parts.Length > MaxParts
            || parts.Any(p => p.Length is 0 or > 255 || p is "." or ".." || p.Any(c => char.IsControl(c) || c is '\\' or ':')))
        {
            return false;
        }

        try
        {
            relativePath = entryName.Normalize();
            return true;
        }
        catch (ArgumentException)
        {
            return false; // not valid Unicode
        }
    }

    private static bool IsSafeName(string name)
    {
        // The trailing dot rule also refuses "." and "..".
        if (name.Length is 0 or > 255 || name[^1] is '.' or ' ')
        {
            return false;
        }

        if (name.Any(c => c < ' ' || c is ':' or '*' or '?' or '"' or '<' or '>' or '|'))
        {
            return false;
        }

        var stem = name.Split('.')[0].TrimEnd(' ').ToUpperInvariant();
        return !(stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$"
            || (stem.Length == 4
                && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal))
                && stem[3] is (>= '0' and <= '9') or '\u00B9' or '\u00B2' or '\u00B3'));
    }
}

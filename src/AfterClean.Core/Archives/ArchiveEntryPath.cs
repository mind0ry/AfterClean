using System.Diagnostics.CodeAnalysis;

namespace AfterClean.Core.Archives;

/// <summary>Turns an untrusted entry name into a safe relative Windows path, or refuses it.</summary>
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

        // An empty part covers absolute, UNC, doubled and trailing separators.
        var parts = entryName.Split('/', '\\');
        if (parts.Length > MaxParts || !parts.All(IsSafeName))
        {
            return false;
        }

        relativePath = string.Join('\\', parts);
        return true;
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

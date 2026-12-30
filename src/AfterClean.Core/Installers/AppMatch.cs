using System.Text.RegularExpressions;

namespace AfterClean.Core.Installers;

/// <summary>Compares what an EXE says about itself with an entry of the installed apps.</summary>
public static partial class AppMatch
{
    // Words that say nothing about which product it is.
    private static readonly HashSet<string> Generic = new(StringComparer.OrdinalIgnoreCase)
    {
        "setup", "install", "installer", "installation", "wizard", "bootstrapper", "web", "online", "offline",
        "update", "updater", "launcher", "application", "app", "software", "program", "version", "the", "for", "and",
        "desktop", "client", "uninstall", "uninstaller", "tools", "utility", "service", "helper", "module", "stub", "file",
        "windows", "win", "x64", "x86", "amd64", "bit", "64bit", "32bit", "user", "machine", "sfx", "self", "extracting",
        "package", "bundle", "설치", "프로그램", "설치프로그램", "설치관리자", "버전", "비트", "용",
    };

    private static readonly HashSet<string> LegalForms = new(StringComparer.OrdinalIgnoreCase)
    {
        "inc", "llc", "ltd", "limited", "corp", "corporation", "co", "company", "gmbh", "ag", "sa", "srl", "bv", "ab",
        "oy", "kg", "plc", "pty", "the", "주", "주식회사", "유한회사",
    };

    /// <summary>
    /// A new entry fits by name, or by publisher if the EXE names no product of its own. A changed
    /// version needs the name, because large publishers update other products at any time.
    /// </summary>
    public static bool Fits(ExeInfo info, InstalledApp app, bool isNew) =>
        FitsName(info, app)
        || (isNew && !string.IsNullOrWhiteSpace(app.Name) && !NamesProduct(info) && FitsPublisher(info.Company, app.Publisher));

    public static bool FitsName(ExeInfo info, InstalledApp app) =>
        !string.IsNullOrWhiteSpace(app.Name)
        && (FitsName(info.ProductName, info.Company, app, 1) || FitsName(info.Description, info.Company, app, 2));

    /// <summary>"Process Explorer" by Microsoft does, "Google Installer" by Google does not.</summary>
    private static bool NamesProduct(ExeInfo info)
    {
        var company = Words(info.Company, LegalForms);
        return !Words(info.ProductName, Generic).IsSubsetOf(company) || !Words(info.Description, Generic).IsSubsetOf(company);
    }

    /// <param name="minWords">Descriptions often have a single common word, so they need more.</param>
    private static bool FitsName(string? name, string? company, InstalledApp app, int minWords)
    {
        var words = Words(name, Generic);
        if (words.Sum(w => w.Length) < 2)
        {
            return false;
        }

        if (words.SetEquals(Words(app.Name, Generic)))
        {
            return true;
        }

        // Only the maker's name, as in "Google Installer", does not say which product.
        return words.Count >= minWords
            && !words.IsSubsetOf(Words(company, LegalForms))
            && !words.IsSubsetOf(Words(app.Publisher, LegalForms))
            && words.IsSubsetOf(Words(app.Name, []));
    }

    private static bool FitsPublisher(string? company, string? publisher) =>
        Words(company, LegalForms) is { Count: > 0 } own && own.SetEquals(Words(publisher, LegalForms));

    /// <summary>Words with letters; version numbers are left out.</summary>
    private static HashSet<string> Words(string? text, HashSet<string> ignored) =>
        text is null ? [] : Word().Matches(text.Length > 200 ? text[..200] : text)
            .Select(m => m.Value)
            .Where(w => w.Any(char.IsLetter) && !VersionNumber().IsMatch(w) && !ignored.Contains(w))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    [GeneratedRegex(@"[\p{L}\p{N}+#]+")]
    private static partial Regex Word();

    [GeneratedRegex(@"^[vr]?\d+$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex VersionNumber();
}

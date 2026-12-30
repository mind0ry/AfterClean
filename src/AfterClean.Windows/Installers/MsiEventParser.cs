using System.Text;
using AfterClean.Core.Candidates;
using AfterClean.Core.Installers;

namespace AfterClean.Windows.Installers;

/// <summary>
/// Reads the fields described in decision D07. The layout is observed, not documented, so a
/// field that does not look exactly as expected stays null and leads to Unknown.
/// </summary>
internal static class MsiEventParser
{
    public static MsiEvent Parse(
        int id, long recordId, DateTimeOffset time, bool byCurrentUser, EpochStamp stamp, IReadOnlyList<object?> fields)
    {
        var e = new MsiEvent(id, recordId, time, byCurrentUser, stamp);
        return id switch
        {
            MsiEvent.TransactionBegin or MsiEvent.TransactionEnd => e with
            {
                PackagePath = fields.ElementAtOrDefault(0) as string,
                ClientProcessId = ParseNumber(fields.ElementAtOrDefault(1)),
            },
            MsiEvent.InstallCompleted => e with
            {
                Status = ParseNumber(fields.ElementAtOrDefault(3)),
                ProductCode = ParseProductCode(fields),
            },
            _ => e with { ProductCode = ParseProductCode(fields) },
        };
    }

    private static int? ParseNumber(object? field) =>
        field is string text
        && int.TryParse(text, System.Globalization.NumberStyles.None, null, out var number) ? number : null;

    /// <summary>The binary data starts with the ProductCode as ASCII text in braces.</summary>
    private static Guid? ParseProductCode(IReadOnlyList<object?> fields) =>
        fields.LastOrDefault() is byte[] { Length: >= 38 } data
        && Guid.TryParseExact(Encoding.ASCII.GetString(data, 0, 38), "B", out var code) ? code : null;
}

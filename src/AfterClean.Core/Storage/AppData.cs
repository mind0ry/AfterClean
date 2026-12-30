using AfterClean.Core.Approval;
using AfterClean.Core.Candidates;
using AfterClean.Core.Evidence;

namespace AfterClean.Core.Storage;

/// <param name="Folders">Null means Downloads, Desktop and Documents.</param>
/// <param name="DownloadsPath">Set by earlier versions, which had one folder. Used while Folders is null.</param>
/// <param name="Language">"ko", "en", or null for the language of Windows.</param>
public sealed record AppSettings(
    IReadOnlyList<string>? Folders = null,
    bool NotifyInstallers = true,
    bool NotifyArchives = true,
    bool SetupDone = false,
    string? DownloadsPath = null,
    string? Language = null);

/// <summary>One line of the recent results. Has the file name only, never a full path.</summary>
public sealed record HistoryItem(
    DateTimeOffset At, CandidateKind Kind, string FileName, CandidateState State, ReasonCode Reason);

public sealed record AppState(IReadOnlyList<SuggestedFile> Suggested, IReadOnlyList<HistoryItem> History)
{
    public const int MaxHistory = 100;

    public static AppState Empty { get; } = new([], []);

    public AppState Add(HistoryItem item) => this with { History = [item, .. History.Take(MaxHistory - 1)] };

    /// <summary>Drops anything that a damaged or edited file may contain.</summary>
    public static AppState Sanitize(AppState state) => new(
        [
            .. (state.Suggested ?? [])
                .Where(s => s is { Fingerprint: { Length: 64 } f } && f.All(char.IsAsciiHexDigitUpper))
                .Take(SuggestionCoordinator.MaxRemembered),
        ],
        [
            .. (state.History ?? [])
                .Where(h => h is { FileName: { Length: > 0 and <= 255 } }
                    && Enum.IsDefined(h.Kind) && Enum.IsDefined(h.State) && Enum.IsDefined(h.Reason))
                .Take(MaxHistory),
        ]);
}

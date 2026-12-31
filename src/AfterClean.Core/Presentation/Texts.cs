using System.Globalization;
using System.Text;
using AfterClean.Core.Approval;
using AfterClean.Core.Candidates;
using AfterClean.Core.Evidence;
using AfterClean.Core.Files;

namespace AfterClean.Core.Presentation;

/// <summary>Contents of one card.</summary>
public sealed record CardText(string Title, IReadOnlyList<(string Label, string Value)> Lines);

/// <summary>Korean and English texts for the user. Names from files are cleaned before they are shown.</summary>
public static class Texts
{
    public const string AppName = "AfterClean";

    /// <summary>For the whole app. Set at start and when the setting changes.</summary>
    public static bool IsEnglish { get; private set; }

    private static string Bin => OperatingSystem.IsMacOS() ? "Trash" : "Recycle Bin";

    public static string Keep => T("유지", "Keep");
    public static string Recycle => T("휴지통으로 이동", $"Move to {Bin}");

    public static string UnknownResult => Describe(ReasonCode.RecycleOutcomeUnknown);

    /// <param name="setting">"ko", "en" or null.</param>
    /// <param name="windows">Language of Windows, used if there is no valid setting.</param>
    public static void SetLanguage(string? setting, CultureInfo windows) =>
        IsEnglish = (setting is "ko" or "en" ? setting : windows.TwoLetterISOLanguageName) != "ko";

    /// <summary>Picks the text in the current language.</summary>
    public static string T(string korean, string english) => IsEnglish ? english : korean;

    public static CardText ForCard(Suggestion suggestion)
    {
        var lines = new List<(string, string)>();
        if (suggestion.Kind == CandidateKind.Installer && !string.IsNullOrWhiteSpace(suggestion.ProductName))
        {
            lines.Add((T("제품", "Product"), Clean(suggestion.ProductName)));
        }

        lines.Add((
            suggestion.Kind == CandidateKind.Archive ? T("원본 파일", "Original file") : T("파일", "File"),
            Clean(Path.GetFileName(suggestion.Path))));
        lines.Add((T("용량", "Size"), FormatSize(suggestion.Size)));
        lines.Add((
            suggestion.Kind == CandidateKind.Archive ? T("원본 위치", "Original folder") : T("위치", "Folder"),
            Clean(Path.GetDirectoryName(suggestion.Path) ?? "")));
        if (suggestion.Kind == CandidateKind.Archive)
        {
            lines.Add((T("압축 해제 경로", "Extracted to"), Clean(suggestion.Destination ?? "")));
        }

        return new(
            suggestion.Kind == CandidateKind.Archive ? T("압축 해제가 완료되었습니다", "Extraction is complete")
            : suggestion.IsProbable ? T("설치된 것으로 보입니다. 원본을 정리할까요?", "This seems to be installed. Clean up the original?") : T("설치가 완료되었습니다", "Installation is complete"), lines);
    }

    public static string ForResult(ApprovalResult result) => result switch
    {
        { Accepted: false } => T("이미 처리되었거나 만료된 알림입니다. 파일은 옮기지 않았습니다.", "This notification was already handled or has expired. The file was not moved."),
        { State: CandidateState.Recycled } => T("휴지통으로 옮겼습니다.", $"Moved to the {Bin}."),
        { State: CandidateState.RecycleOutcomeUnknown } => Describe(ReasonCode.RecycleOutcomeUnknown),
        { FileStatus: FileStatus.InUse } => T("다른 프로그램이 사용 중이라 파일을 그대로 두었습니다.", "The file was kept because another program is using it."),
        { FileStatus: FileStatus.Missing } => T("파일이 원래 위치에 없습니다.", "The file is no longer in its original folder."),
        _ => T($"파일을 그대로 두었습니다. {Describe(result.Reason)}", $"The file was kept. {Describe(result.Reason)}"),
    };

    public static string Describe(ReasonCode reason) => reason switch
    {
        ReasonCode.FileNotEligible => T("정리 대상이 아닌 파일입니다.", "This file is not one that can be cleaned up."),
        ReasonCode.InstallNotLinked => T("이 파일로 설치했는지 확인할 수 없습니다.", "Could not confirm that this file did the installation."),
        ReasonCode.OutcomeUnknown => T("설치 성공 여부를 확인할 수 없습니다.", "Could not confirm that the installation succeeded."),
        ReasonCode.InstallFailed => T("설치가 실패했습니다.", "The installation failed."),
        ReasonCode.InstallCancelled => T("설치가 취소되었습니다.", "The installation was cancelled."),
        ReasonCode.RebootRequired => T("다시 시작해야 설치가 끝납니다.", "A restart is needed to finish the installation."),
        ReasonCode.ConflictingEvidence => T("서로 맞지 않는 기록이 있어 판단할 수 없습니다.", "The records contradict each other, so nothing can be concluded."),
        ReasonCode.VerifiedInstall => T("설치 성공을 확인했습니다.", "The installation was confirmed."),
        ReasonCode.TrackingExpired => T("제한 시간 안에 결과를 확인하지 못했습니다.", "The result could not be confirmed in time."),
        ReasonCode.PromptExpired => T("응답이 없어 그대로 두었습니다.", "There was no answer, so the file was kept."),
        ReasonCode.KeptByUser => T("사용자가 유지를 선택했습니다.", "You chose to keep the file."),
        ReasonCode.AlreadySuggested => T("이미 알린 파일입니다.", "You were already asked about this file."),
        ReasonCode.PromptQueueFull => T("대기 중인 알림이 너무 많습니다.", "Too many notifications are waiting."),
        ReasonCode.FileChanged => T("파일이 바뀌거나 옮겨졌습니다.", "The file was changed or moved."),
        ReasonCode.FileNotVerifiable => T("파일을 안전하게 확인할 수 없습니다.", "The file could not be checked safely."),
        ReasonCode.OperationStillActive => T("설치나 압축 해제가 아직 진행 중입니다.", "The installation or extraction is still running."),
        ReasonCode.ResultMissing => T("설치된 제품이나 압축을 푼 파일이 없거나 바뀌었습니다.", "The installed product or the extracted files are missing or have changed."),
        ReasonCode.RevalidationError => T("이동 전 확인 중에 오류가 발생했습니다.", "An error occurred during the check before moving."),
        ReasonCode.RecycleSucceeded => T("휴지통으로 옮겼습니다.", $"Moved to the {Bin}."),
        ReasonCode.RecycleFailed => T("휴지통으로 옮기지 못했습니다.", $"Could not move the file to the {Bin}."),
        ReasonCode.RecycleCancelled => T("휴지통 이동이 취소되었습니다.", $"Moving to the {Bin} was cancelled."),
        ReasonCode.RecycleUnavailable => T("이 드라이브의 휴지통을 사용할 수 없거나 파일이 너무 큽니다.", $"The {Bin} of this drive is not available, or the file is too large."),
        ReasonCode.RecycleOutcomeUnknown =>
            T("이동 결과를 확인하지 못했습니다. 휴지통과 원래 폴더를 직접 확인해 주세요.", $"The result of the move could not be confirmed. Please check the {Bin} and the original folder."),
        ReasonCode.ObservationLost => T("감시가 잠시 끊겨 판단할 수 없습니다.", "Watching was interrupted, so nothing can be concluded."),
        ReasonCode.ApprovalTimedOut => T("이동 전 확인이 제한 시간을 넘겼습니다.", "The check before moving took too long."),
        ReasonCode.ApprovalCancelled => T("앱이 종료되어 이동을 취소했습니다.", "The move was cancelled because the app was closing."),
        ReasonCode.NotificationsDisabled => T("이 유형의 알림이 꺼져 있습니다.", "Notifications of this type are turned off."),
        ReasonCode.EvidenceError => T("기록을 해석하지 못했습니다.", "The records could not be read."),
        ReasonCode.VerifiedExtraction => T("전체 압축 해제를 확인했습니다.", "The complete extraction was confirmed."),
        ReasonCode.ArchiveNotVerifiable => T("내용을 확인할 수 없는 압축 파일입니다.", "The contents of this archive cannot be checked."),
        ReasonCode.ExtractionNotLinked => T("이 압축 파일에서 새로 푼 파일인지 확인할 수 없습니다.", "Could not confirm that the files were newly extracted from this archive."),
        ReasonCode.DestinationOutOfScope => T("압축을 푼 위치가 지원 범위 밖입니다.", "The files were extracted to a folder that is not supported."),
        ReasonCode.ExtractionNotSettled => T("압축을 푼 파일이 아직 변경되고 있습니다.", "The extracted files are still changing."),
        ReasonCode.ExtractionIncomplete => T("일부 파일만 압축이 풀렸습니다.", "Only some of the files were extracted."),
        ReasonCode.ExtractionMismatch => T("압축을 푼 파일이 원본과 다릅니다.", "The extracted files differ from the archive."),
        ReasonCode.ProbableInstall => T("설치된 것으로 보입니다.", "This seems to be installed."),
        ReasonCode.InstalledAppNotFound => T("이 파일과 맞는 새 프로그램이 설치된 앱 목록에 없습니다.", "The list of installed apps has no new program that fits this file."),
        ReasonCode.FileInUse => T("다른 프로그램이 파일을 사용하고 있습니다.", "Another program is using the file."),
        _ => T("이유를 알 수 없습니다.", "The reason is not known."),
    };

    /// <summary>Why a folder cannot be watched.</summary>
    public static string DescribeFolder(FileStatus status) => status switch
    {
        FileStatus.Missing => T("폴더가 없습니다.", "The folder does not exist."),
        FileStatus.UnsupportedVolume => OperatingSystem.IsMacOS()
            ? T("홈 폴더와 같은 디스크의 폴더만 지원합니다.", "Only folders on the disk that holds your home folder are supported.")
            : T("PC에 내장된 NTFS 드라이브의 폴더만 지원합니다.", "Only folders on internal NTFS drives are supported."),
        FileStatus.LinkInPath => T("드라이브 전체나 링크로 연결된 폴더는 지원하지 않습니다.", "Whole drives and linked folders are not supported."),
        _ => T("이 폴더를 열 수 없습니다.", "This folder cannot be opened."),
    };

    public static string Describe(CandidateState state) => state switch
    {
        CandidateState.Recycled => T("휴지통으로 이동", $"Moved to {Bin}"),
        CandidateState.RecycleOutcomeUnknown => T("결과 확인 필요", "Please check"),
        CandidateState.Unknown or CandidateState.Excluded => T("판단 불가 (유지)", "Unclear (kept)"),
        CandidateState.RetainedError => T("이동 안 함 (유지)", "Not moved (kept)"),
        CandidateState.Failed => T("실패 (유지)", "Failed (kept)"),
        CandidateState.PendingReboot => T("재시작 필요 (유지)", "Restart needed (kept)"),
        CandidateState.Expired => T("만료 (유지)", "Expired (kept)"),
        _ => Keep,
    };

    /// <summary>
    /// Removes control and formatting characters. Some of them reverse the text direction and
    /// could make a name look like a different one.
    /// </summary>
    public static string Clean(string text) => string.Concat(text.EnumerateRunes().Where(r =>
        Rune.GetUnicodeCategory(r) is not (UnicodeCategory.Control or UnicodeCategory.Format
            or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)));

    public static string FormatSize(long bytes)
    {
        string[] units = [T("바이트", "bytes"), "KB", "MB", "GB", "TB"];
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return string.Create(CultureInfo.InvariantCulture, $"{value:#,0.#} {units[unit]}");
    }
}

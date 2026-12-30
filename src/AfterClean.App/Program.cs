using System.Globalization;
using AfterClean.Core.Presentation;
using AfterClean.Core.Storage;

namespace AfterClean.App;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        var language = CultureInfo.CurrentUICulture;
        var chosen = GetLanguage(args);
        Texts.SetLanguage(chosen, language);
        using var instance = new Mutex(initiallyOwned: true, @"Local\AfterClean.App", out var isFirst);
        if (!isFirst)
        {
            MessageBox.Show(
                Texts.T("이미 실행 중입니다. 알림 영역의 아이콘을 확인해 주세요.", "AfterClean is already running. Look for its icon in the notification area."),
                Texts.AppName,
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

        var data = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AfterClean");
        var log = new DiagnosticLog(data, TimeProvider.System);
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => log.Write(e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception error)
            {
                log.Write(error);
            }
        };
        using var context = new TrayContext(data, log, language, chosen);
        Application.Run(context);
    }

    /// <summary>The setup wizard passes on the language that the user chose there.</summary>
    internal static string? GetLanguage(string[] args) => args is ["--language", "ko" or "en"] ? args[1] : null;
}

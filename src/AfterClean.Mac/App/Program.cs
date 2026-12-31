using System.Globalization;
using AfterClean.Core.Presentation;
using AfterClean.Core.Storage;

namespace AfterClean.Mac.App;

internal static class Program
{
    private static int Main()
    {
        var language = GetCulture(SwiftUi.GetLanguage());
        Texts.SetLanguage(null, language);
        var data = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create),
            "AfterClean");
        Directory.CreateDirectory(data);
        FileStream instance;
        try
        {
            instance = new(Path.Combine(data, "lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException)
        {
            SwiftUi.Alert(Texts.T(
                "이미 실행 중입니다. 메뉴 막대의 아이콘을 확인해 주세요.",
                "AfterClean is already running. Look for its icon in the menu bar."));
            return 1;
        }

        using (instance)
        {
            var log = new DiagnosticLog(data, TimeProvider.System);
            AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            {
                if (e.ExceptionObject is Exception error)
                {
                    log.Write(error);
                }
            };
            var ui = new SwiftUi();
            MacApp? app = null;
            SwiftUi.Run(
                async e =>
                {
                    try
                    {
                        app ??= new(data, ui, ui, ui, log, language);
                        await app.HandleAsync(e);
                    }
                    catch (Exception error)
                    {
                        log.Write(error);
                    }
                },
                log.Write);
        }

        return 0;
    }

    private static CultureInfo GetCulture(string name)
    {
        try
        {
            return CultureInfo.GetCultureInfo(name);
        }
        catch (CultureNotFoundException)
        {
            return CultureInfo.CurrentUICulture;
        }
    }
}

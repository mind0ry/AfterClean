using System.Diagnostics;
using System.Globalization;

namespace AfterClean.Core.Storage;

/// <summary>
/// Local log with a fixed maximum size. Callers pass file names, never full paths or command
/// lines. Failing to write is ignored: logging must not affect anything else.
/// </summary>
public sealed class DiagnosticLog(string folder, TimeProvider clock, int maxBytes = 1024 * 1024)
{
    public const int Files = 3;

    private readonly Lock _gate = new();

    public void Write(string message)
    {
        lock (_gate)
        {
            try
            {
                Directory.CreateDirectory(folder);
                var current = PathOf(0);
                if (File.Exists(current) && new FileInfo(current).Length >= maxBytes)
                {
                    for (var i = Files - 1; i > 0; i--)
                    {
                        if (File.Exists(PathOf(i - 1)))
                        {
                            File.Move(PathOf(i - 1), PathOf(i), overwrite: true);
                        }
                    }
                }

                var time = clock.GetLocalNow().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
                File.AppendAllText(current, $"{time} {message.ReplaceLineEndings(" ")}{Environment.NewLine}");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>Leaves out the message and file names, which can contain full paths.</summary>
    public void Write(Exception error)
    {
        var method = new StackTrace(error, fNeedFileInfo: false).GetFrame(0)?.GetMethod();
        Write($"Error {error.GetType().Name} 0x{error.HResult:X8} in {method?.DeclaringType?.Name}.{method?.Name}");
    }

    private string PathOf(int index) => Path.Combine(folder, index == 0 ? "log.txt" : $"log.{index}.txt");
}

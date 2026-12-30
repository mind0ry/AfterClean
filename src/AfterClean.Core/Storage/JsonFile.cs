using System.Text.Json;
using System.Text.Json.Serialization;

namespace AfterClean.Core.Storage;

/// <summary>
/// A small JSON file that is replaced as a whole. A missing, damaged or oversized file gives the
/// default, never an error.
/// </summary>
public sealed class JsonFile<T>(string path, T defaultValue) where T : class
{
    public const int MaxBytes = 1024 * 1024;

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly Lock _gate = new();

    public T Load()
    {
        lock (_gate)
        {
            try
            {
                using var file = File.OpenRead(path);
                return file.Length > MaxBytes ? defaultValue
                    : JsonSerializer.Deserialize<T>(file, Options) ?? defaultValue;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException
                or NotSupportedException)
            {
                return defaultValue;
            }
        }
    }

    /// <summary>Returns false, leaving the old file as it was, if it cannot be written.</summary>
    public bool TrySave(T value)
    {
        lock (_gate)
        {
            var temporary = path + ".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using (var file = File.Create(temporary))
                {
                    JsonSerializer.Serialize(file, value, Options);
                    file.Flush(flushToDisk: true);
                }

                File.Move(temporary, path, overwrite: true);
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }
    }
}

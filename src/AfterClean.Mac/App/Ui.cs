using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using AfterClean.Core.Storage;
using AfterClean.Mac.Recycling;

namespace AfterClean.Mac.App;

/// <summary>What the user did. Only the fields of that action are set.</summary>
internal sealed record UiEvent(
    string Type, string? Path = null, int Index = -1, bool Startup = false, int Language = 0);

/// <summary>The windows. A null view closes the window.</summary>
internal interface IUi
{
    void Show(string window, object? view);

    void Quit();
}

/// <summary>
/// Calls AfterCleanUi.dylib (Ui/AfterCleanUi.swift), which only draws and reports clicks. Views
/// and events are JSON.
/// </summary>
internal sealed unsafe partial class SwiftUi : IUi, ITrash, IStartupRegistration
{
    private const string Library = "AfterCleanUi";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly ConcurrentQueue<(SendOrPostCallback Callback, object? State)> Posted = new();
    private static Action<UiEvent>? _onEvent;
    private static Action<Exception>? _onError;

    static SwiftUi() => NativeLibrary.SetDllImportResolver(Assembly.GetExecutingAssembly(), (name, _, _) =>
        name == Library
            ? NativeLibrary.Load(Path.Combine(AppContext.BaseDirectory, "..", "Frameworks", "AfterCleanUi.dylib")) : 0);

    /// <summary>The language the user prefers in macOS, such as "ko-KR".</summary>
    public static string GetLanguage()
    {
        var buffer = stackalloc byte[64];
        ac_language(buffer, 64);
        return Marshal.PtrToStringUTF8((nint)buffer) ?? "";
    }

    /// <summary>Runs the app until <see cref="Quit"/>. Must be called on the main thread.</summary>
    public static void Run(Action<UiEvent> onEvent, Action<Exception> onError)
    {
        (_onEvent, _onError) = (onEvent, onError);
        SynchronizationContext.SetSynchronizationContext(new MainThread());
        ac_run(&HandleEvent, &RunPosted);
    }

    public static void Alert(string text) => ac_alert(text);

    public void Show(string window, object? view) => ac_show(window, JsonSerializer.Serialize(view, Json));

    public void Quit() => ac_quit();

    public bool TryMove(string path) => ac_trash(path) == 1;

    public bool IsEnabled() => ac_login(-1) == 1;

    public bool IsUsedByOther() => false; // macOS keeps one entry for each app itself

    public bool TrySet(bool enabled) => ac_login(enabled ? 1 : 0) == (enabled ? 1 : 0);

    /// <summary>Continues asynchronous work on the main thread.</summary>
    internal sealed class MainThread : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state)
        {
            Posted.Enqueue((d, state));
            ac_wake();
        }

        public override SynchronizationContext CreateCopy() => this;
    }

    [UnmanagedCallersOnly]
    private static void HandleEvent(byte* json)
    {
        try
        {
            if (JsonSerializer.Deserialize<UiEvent>(Marshal.PtrToStringUTF8((nint)json)!, Json) is { } e)
            {
                _onEvent!(e);
            }
        }
        catch (Exception e)
        {
            _onError!(e);
        }
    }

    [UnmanagedCallersOnly]
    private static void RunPosted()
    {
        while (Posted.TryDequeue(out var item))
        {
            try
            {
                item.Callback(item.State);
            }
            catch (Exception e)
            {
                _onError!(e);
            }
        }
    }

    [LibraryImport(Library)]
    private static partial void ac_run(delegate* unmanaged<byte*, void> onEvent, delegate* unmanaged<void> onWake);

    [LibraryImport(Library)]
    private static partial void ac_wake();

    [LibraryImport(Library)]
    private static partial void ac_quit();

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    private static partial void ac_show(string window, string json);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    private static partial void ac_alert(string text);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int ac_trash(string path);

    [LibraryImport(Library)]
    private static partial int ac_login(int change);

    [LibraryImport(Library)]
    private static partial void ac_language(byte* buffer, int size);
}

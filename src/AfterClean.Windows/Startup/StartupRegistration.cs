using AfterClean.Core.Storage;
using Microsoft.Win32;

namespace AfterClean.Windows.Startup;

internal interface IRunValue
{
    string? Get();

    void Set(string command);

    void Delete();
}

/// <summary>
/// One value under the current user's Run key. Removes it only if it points to this program.
/// Turning it on replaces another copy's entry, for which the caller asks first.
/// </summary>
public sealed class StartupRegistration : IStartupRegistration
{
    private readonly string _command;
    private readonly IRunValue _value;

    public StartupRegistration(string executablePath)
        : this(executablePath, new RunValue())
    {
    }

    internal StartupRegistration(string executablePath, IRunValue value) =>
        (_command, _value) = ($"\"{executablePath}\"", value);

    public bool IsEnabled()
    {
        try
        {
            return string.Equals(_value.Get(), _command, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception)
        {
            return false;
        }
    }

    public bool IsUsedByOther()
    {
        try
        {
            return _value.Get() is not null && !IsEnabled();
        }
        catch (Exception)
        {
            return false;
        }
    }

    public bool TrySet(bool enabled)
    {
        try
        {
            if (enabled)
            {
                _value.Set(_command);
            }
            else if (IsEnabled())
            {
                _value.Delete();
            }

            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private sealed class RunValue : IRunValue
    {
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string Name = "AfterClean";

        public string? Get()
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(Name) as string;
        }

        public void Set(string command)
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            key.SetValue(Name, command, RegistryValueKind.String);
        }

        public void Delete()
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            key?.DeleteValue(Name, throwOnMissingValue: false);
        }
    }
}

namespace AfterClean.Core.Storage;

/// <summary>Starting with Windows. Off unless the user turned it on.</summary>
public interface IStartupRegistration
{
    /// <summary>True if this very program is registered.</summary>
    bool IsEnabled();

    /// <summary>True if another program or copy uses the entry. Ask before replacing it.</summary>
    bool IsUsedByOther();

    /// <summary>Returns false if nothing could be changed.</summary>
    bool TrySet(bool enabled);
}

public static class StartupOption
{
    /// <summary>Changes the registration only if the user's choice differs from what it is.</summary>
    public static bool Apply(IStartupRegistration registration, bool wanted) =>
        registration.IsEnabled() == wanted || registration.TrySet(wanted);
}

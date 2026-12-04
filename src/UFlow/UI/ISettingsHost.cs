using UFlow.Core;
using UFlow.Core.Hooking;

namespace UFlow.UI;

/// <summary>
/// What the Settings page needs from the app: the current settings, a way to
/// change them, and the hotkey listener (for recording and the Test lamp).
/// <see cref="AppServices"/> is the real one; the window falls back to
/// <see cref="MemorySettingsHost"/> when it is hosted without the agent
/// (headless UI tests).
/// </summary>
public interface ISettingsHost
{
    Settings Settings { get; }

    /// <summary>Saves a change and applies what it affects. UI thread.</summary>
    void UpdateSettings(Func<Settings, Settings> change);

    /// <summary>Raised on the UI thread after every change.</summary>
    event Action<Settings>? SettingsChanged;

    /// <summary>Null when no keyboard listener is running.</summary>
    HotkeyService? Hotkey { get; }

    /// <summary>The on-device clean-up model; null when it isn't available (headless
    /// tests), and Settings then leaves the Clean-up module out.</summary>
    UFlow.Core.Cleanup.CleanupService? Cleanup => null;
}

/// <summary>Settings kept in memory only, with no hotkey listener.</summary>
public sealed class MemorySettingsHost : ISettingsHost
{
    public MemorySettingsHost(Settings? initial = null) => Settings = initial ?? new Settings();

    public Settings Settings { get; private set; }

    public void UpdateSettings(Func<Settings, Settings> change)
    {
        Settings = change(Settings);
        SettingsChanged?.Invoke(Settings);
    }

    public event Action<Settings>? SettingsChanged;

    public HotkeyService? Hotkey => null;
}

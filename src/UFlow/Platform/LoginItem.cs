using Microsoft.Win32;
using UFlow.Core;

namespace UFlow.Platform;

/// <summary>
/// Open at login. Windows: the classic HKCU Run key. Linux: an XDG autostart
/// entry (~/.config/autostart/uflow.desktop), which GNOME, KDE, XFCE and
/// Cinnamon all honour. UFLOW_NO_AUTOSTART=1 keeps dev runs from registering.
/// </summary>
public static class LoginItem
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "UFlow";

    /// <summary>An AppImage runs from a temporary mount: register the image itself.</summary>
    private static string Executable =>
        Environment.GetEnvironmentVariable("APPIMAGE") is { Length: > 0 } img ? img : Environment.ProcessPath ?? "UFlow";

    private static string AutostartFile => Path.Combine(
        Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } x
            ? x : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config"),
        "autostart", "uflow.desktop");

    public static bool IsEnabled()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath);
                return !string.IsNullOrEmpty(key?.GetValue(ValueName) as string);
            }
            return File.Exists(AutostartFile);
        }
        catch (Exception ex)
        {
            Log.Warn("login", $"IsEnabled failed: {ex.GetType().Name}");
            return false;
        }
    }

    public static void Set(bool enabled)
    {
        if (Environment.GetEnvironmentVariable("UFLOW_NO_AUTOSTART") == "1")
        {
            Log.Info("login", "autostart change suppressed by environment");
            return;
        }
        try
        {
            if (OperatingSystem.IsWindows()) SetWindows(enabled);
            else if (OperatingSystem.IsLinux()) SetLinux(enabled);
        }
        catch (Exception ex)
        {
            Log.Warn("login", $"set({enabled}) failed: {ex.GetType().Name}");
        }
    }

    private static void SetWindows(bool enabled)
    {
        if (!OperatingSystem.IsWindows()) return;
        if (enabled)
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
            key.SetValue(ValueName, WindowsCommand, RegistryValueKind.String);
            Log.Info("login", "enabled");
        }
        else
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            if (key?.GetValue(ValueName) is not null) key.DeleteValue(ValueName);
            Log.Info("login", "disabled");
        }
    }

    private static void SetLinux(bool enabled)
    {
        if (!enabled)
        {
            if (File.Exists(AutostartFile)) File.Delete(AutostartFile);
            Log.Info("login", "disabled");
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(AutostartFile)!);
        File.WriteAllText(AutostartFile, $"""
            [Desktop Entry]
            Type=Application
            Name=UFlow
            Comment=Dictation that types where your cursor is
            Exec="{Executable}" --autostart
            Icon=uflow
            Terminal=false
            X-GNOME-Autostart-enabled=true
            """ + "\n");
        Log.Info("login", "enabled");
    }

    /// <summary>Makes the system match the setting, once per launch.</summary>
    public static void Apply(bool wanted)
    {
        if (IsEnabled() != wanted) Set(wanted);
        // Windows: UFlow.exe moved (out of Downloads, say) since the entry was
        // written. Point it at this copy, or nothing starts at login.
        else if (wanted && OperatingSystem.IsWindows() && !WindowsEntryIsThisCopy()) Set(true);
    }

    private static bool WindowsEntryIsThisCopy()
    {
        if (!OperatingSystem.IsWindows()) return true;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath);
            return string.Equals(key?.GetValue(ValueName) as string, WindowsCommand, StringComparison.OrdinalIgnoreCase);
        }
        catch { return true; }
    }

    private static string WindowsCommand => $"\"{Executable}\" --autostart";
}

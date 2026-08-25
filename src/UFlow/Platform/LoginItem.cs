using Microsoft.Win32;
using UFlow.Core;

namespace UFlow.Platform;

/// <summary>
/// Launch-at-login via the classic HKCU Run key (no startup-task COM needed).
/// The contract wants this ON by default; UFLOW_NO_AUTOSTART=1 is a dev escape
/// hatch so test runs don't fight the registry.
/// </summary>
public static class LoginItem
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "UFlow";

    private static string Command =>
        $"\"{Environment.ProcessPath}\" {(Environment.GetEnvironmentVariable("UFLOW_DEV_ARGS") ?? string.Empty)}".Trim();

    public static bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath);
            var value = key?.GetValue(ValueName) as string;
            return !string.IsNullOrEmpty(value);
        }
        catch (Exception ex)
        {
            Log.Warn("login", $"IsEnabled failed: {ex.GetType().Name}");
            return false;
        }
    }

    public static void Enable()
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
            key.SetValue(ValueName, Command, RegistryValueKind.String);
            Log.Info("login", "enabled");
        }
        catch (Exception ex)
        {
            Log.Warn("login", $"enable failed: {ex.GetType().Name}");
        }
    }

    public static void Disable()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            if (key is not null && key.GetValue(ValueName) is not null)
            {
                key.DeleteValue(ValueName);
                Log.Info("login", "disabled");
            }
        }
        catch (Exception ex)
        {
            Log.Warn("login", $"disable failed: {ex.GetType().Name}");
        }
    }

    /// <summary>Idempotent enable-on-start unless explicitly suppressed.</summary>
    public static void EnsureEnabledForThisInstall()
    {
        if (!OperatingSystem.IsWindows())
            return;
        if (Environment.GetEnvironmentVariable("UFLOW_NO_AUTOSTART") == "1")
        {
            Log.Info("login", "autostart suppressed by environment");
            return;
        }
        Enable();
    }
}

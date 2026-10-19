using System.Runtime.Versioning;
using Microsoft.Win32;
using UFlow.Core;

namespace UFlow.Platform;

/// <summary>
/// Launch-at-login: the classic HKCU Run key on Windows (no startup-task COM
/// needed), an XDG autostart entry on Linux. The contract wants this ON by
/// default; UFLOW_NO_AUTOSTART=1 is a dev escape hatch so test runs don't
/// fight the registry / ~/.config.
/// </summary>
public static class LoginItem
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "UFlow";

    private static string Command =>
        $"\"{Environment.ProcessPath}\" --autostart".Trim();

    [SupportedOSPlatform("windows")]
    private static void Enable()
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

    /// <summary>Idempotent enable-on-start unless explicitly suppressed.</summary>
    public static void EnsureEnabledForThisInstall()
    {
        if (Environment.GetEnvironmentVariable("UFLOW_NO_AUTOSTART") == "1")
        {
            Log.Info("login", "autostart suppressed by environment");
            return;
        }
        if (OperatingSystem.IsWindows())
            Enable();
        else if (OperatingSystem.IsLinux())
            InstallLinuxDesktopEntries();
    }

    /// <summary>
    /// Writes ~/.config/autostart/uflow.desktop (login launch) and the same
    /// entry under ~/.local/share/applications (so a downloaded binary shows
    /// up in the app menu), pointing at wherever this binary lives now —
    /// rewritten every launch, so moving the file heals itself. An AppImage
    /// runs from a temporary mount; $APPIMAGE is its real, stable path.
    /// </summary>
    private static void InstallLinuxDesktopEntries()
    {
        try
        {
            var exe = Environment.GetEnvironmentVariable("APPIMAGE") is { Length: > 0 } appImage
                ? appImage
                : Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe)) return;

            var data = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var config = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } x
                ? x
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");

            var icon = Path.Combine(data, "UFlow", "uflow.png");
            using (var src = Avalonia.Platform.AssetLoader.Open(new Uri("avares://UFlow/Assets/icon.png")))
            using (var dst = File.Create(icon))
                src.CopyTo(dst);

            // Desktop Entry spec: quote the path, escaping \ " ` $ inside it.
            var quoted = "\"" + exe.Replace("\\", "\\\\").Replace("\"", "\\\"")
                .Replace("`", "\\`").Replace("$", "\\$") + "\"";
            string Entry(string args) =>
                "[Desktop Entry]\nType=Application\nName=UFlow\n" +
                "Comment=Offline dictation: Right-Ctrl+Y, talk, Right-Ctrl+Y\n" +
                $"Exec={quoted}{args}\nIcon={icon}\nTerminal=false\nCategories=Utility;Accessibility;\n" +
                "StartupNotify=false\nX-GNOME-Autostart-enabled=true\n";

            Write(Path.Combine(config, "autostart", "uflow.desktop"), Entry(" --autostart"));
            Write(Path.Combine(data, "applications", "uflow.desktop"), Entry(""));
            Log.Info("login", "enabled (xdg autostart)");
        }
        catch (Exception ex)
        {
            Log.Warn("login", $"enable failed: {ex.GetType().Name}");
        }

        static void Write(string path, string content)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content);
        }
    }
}

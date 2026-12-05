using Microsoft.Win32;
using UFlow.Core;
using UFlow.Core.Audio;

namespace UFlow.Platform;

/// <summary>
/// Lists UFlow under Explorer's "Open with" for audio files (the Mac's Finder
/// "Open With → UFlow" on a voice note), per user, without making it the
/// default for anything. Linux gets the same from the .desktop entry's
/// MimeType and %F, written by the installer.
/// </summary>
public static class OpenWith
{
    public static void Register()
    {
        if (!OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("UFLOW_NO_AUTOSTART") == "1") return;
        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe)) return;
            using var app = Registry.CurrentUser.CreateSubKey(@"Software\Classes\Applications\UFlow.exe");
            app.SetValue("FriendlyAppName", "UFlow (transcribe)");
            using (var cmd = app.CreateSubKey(@"shell\open\command"))
                cmd.SetValue("", $"\"{exe}\" \"%1\"");
            using var types = app.CreateSubKey("SupportedTypes");
            foreach (var ext in AudioFileDecoder.Extensions) types.SetValue("." + ext, "");
            foreach (var ext in AudioFileDecoder.Extensions)
            {
                using var list = Registry.CurrentUser.CreateSubKey($@"Software\Classes\.{ext}\OpenWithList\UFlow.exe");
            }
        }
        catch (Exception ex) { Log.Warn("openwith", $"register failed: {ex.GetType().Name}"); }
    }

    /// <summary>Audio files UFlow was opened with ("Open with UFlow" on a
    /// voice note, or a file dropped on the program): full paths.</summary>
    public static IReadOnlyList<string> AudioArgs(IEnumerable<string> args) => args
        .Where(a => !a.StartsWith("--"))
        .Select(a => a.StartsWith("file://") ? new Uri(a).LocalPath : a)
        .Where(UFlow.Core.Audio.AudioFileDecoder.IsAudioFile)
        .Select(Path.GetFullPath)
        .Where(File.Exists)
        .ToList();
}

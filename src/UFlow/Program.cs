using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Win32;
using UFlow.Core;
using UFlow.Platform;
using UFlow.Win32;

namespace UFlow;

internal static class Program
{
    private static readonly string LogPath = Path.Combine(
        AppPaths.CreateDefault().Root, "logs", "uflow.log");

    [STAThread]
    public static int Main(string[] args)
    {
        // Earliest possible breadcrumb: distinguishes "exe never ran"
        // (blocked/quarantined) from "ran and crashed".
        try
        {
            AppPaths.CreateDefault().EnsureDirectories();
            Log.Init(AppPaths.CreateDefault());
            Log.Info("app", $"process start v{typeof(Program).Assembly.GetName().Version} args=[{string.Join(' ', args)}]");
        }
        catch { /* even logging must never block startup */ }

        // Surface otherwise-invisible crashes: log + native dialog.
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            ReportFatal("Unhandled exception", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Log.Error("app", $"unobserved task exception: {e.Exception?.GetBaseException().Message}");
            e.SetObserved();
        };

        try
        {
            // Pure-logic battery (any OS), then Windows-side diagnostics.
            if (args.Contains("--self-check"))
            {
                AttachParentConsole();
                var coreOk = SelfCheck.Run() == 0;
                // Captured as well as printed: the log is the artifact users
                // are asked to send, so the report has to survive in it.
                var report = new StringWriter();
                var winOk = OperatingSystem.IsWindows()
                    ? WindowsDiagnostics.Run(report)
                    : LinuxDiagnostics.Run(report);
                var os = OperatingSystem.IsWindows() ? "Windows" : "Linux";
                report.WriteLine(winOk ? $"{os} diagnostics: OK" : $"{os} diagnostics: problems found");
                Console.WriteLine(report.ToString());
                Log.Info("selfcheck", "\n" + report);
                return coreOk && winOk ? 0 : 1;
            }

            var tl = Array.IndexOf(args, "--transcribe-lang");
            if (tl >= 0)
            {
                AttachParentConsole();
                return DevCommands.TranscribeLangAsync(args.Skip(tl + 1).ToList()).GetAwaiter().GetResult();
            }
            var ti = Array.IndexOf(args, "--transcribe");
            if (ti >= 0)
            {
                AttachParentConsole();
                return DevCommands.TranscribeAsync(args.Skip(ti + 1)).GetAwaiter().GetResult();
            }
            var si = Array.IndexOf(args, "--simulate");
            if (si >= 0 && si + 1 < args.Length)
            {
                AttachParentConsole();
                return DevCommands.SimulateAsync(args[si + 1]).GetAwaiter().GetResult();
            }
            var ri = Array.IndexOf(args, "--record-test");
            if (ri >= 0)
            {
                AttachParentConsole();
                var secs = ri + 1 < args.Length && double.TryParse(args[ri + 1], out var v) ? v : 5;
                return DevCommands.RecordTestAsync(secs).GetAwaiter().GetResult();
            }

            if (args.Contains("--version"))
            {
                AttachParentConsole();
                Console.WriteLine(Platform.Updater.CurrentVersion);
                return 0;
            }

            var instance = args.Contains("--after-update")
                ? SingleInstance.AcquireAfterUpdate(TimeSpan.FromSeconds(10))
                : SingleInstance.AcquireOrSignal(AudioArgs(args));
            Platform.Updater.CleanUpAfterUpdate();
            if (!instance.IsPrimary)
                return 0; // second launch already signaled the primary

            App.Instance = instance;
            App.StartupArgs = args;
            Log.Info("app", "single-instance acquired");

            // Open at login follows the setting (on by default, like the Mac).
            LoginItem.Apply(Settings.Load(AppPaths.CreateDefault().SettingsFile).OpenAtLogin);
            OpenWith.Register();
            Log.Info("app", "login item applied");

            return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        catch (Exception ex)
        {
            ReportFatal("UFlow failed to start", ex);
            return 1;
        }
    }

    /// <summary>
    /// Reattaches stdout to the shell that launched us. Without this a WinExe
    /// writes --self-check into the void, which is exactly when you need it.
    /// </summary>
    private static void AttachParentConsole()
    {
        try
        {
            if (!OperatingSystem.IsWindows()) return;
            if (!NativeMethods.AttachConsole(NativeMethods.AttachParentProcess)) return;
            var stdout = new StreamWriter(Console.OpenStandardOutput()) { AutoFlush = true };
            Console.SetOut(stdout);
        }
        catch { /* no console is survivable; the log still has everything */ }
    }

    private static int _fatalShown;

    private static void ReportFatal(string headline, Exception? ex)
    {
        var detail = ex is null ? "unknown" : $"{ex.GetType().Name}: {ex.Message}\n{ex.StackTrace}";
        Log.Error("app", $"FATAL {headline}: {detail}");

        // Put the diagnosis ON the dialog: OS + exception + first stack frames.
        var frames = string.Join("\n", (ex?.StackTrace ?? "")
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Take(4));
        // One dialog per process. A crash in a repeating callback (hook proc,
        // timer, render tick) would otherwise stack modals until the user
        // force-kills the app — exactly what v0.3.2 did.
        if (Interlocked.Exchange(ref _fatalShown, 1) != 0) return;

        if (!OperatingSystem.IsWindows())
        {
            Console.Error.WriteLine($"UFlow: {headline}: {ex?.GetType().Name}: {ex?.Message}\nLog: {LogPath}");
            return;
        }
        FatalErrorDialog.Show(headline,
            $"{ex?.GetType().Name ?? "Error"}: {ex?.Message}\n\n" +
            $"Windows: {Environment.OSVersion.VersionString}\n\n" +
            $"{frames}\n\n" +
            $"Please send this screenshot and the file:\n{LogPath}");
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

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            // Software rendering only: a tray agent + HUD need no GPU, and
            // this sidesteps ANGLE/OpenGL driver issues on some machines
            // (EntryPointNotFoundException at startup). Revisit for the
            // Phase-4 boombox if heavy visuals ever demand it.
            .With(new Win32PlatformOptions
            {
                RenderingMode = new[] { Win32RenderingMode.Software },
            })
            .With(new X11PlatformOptions
            {
                RenderingMode = new[] { X11RenderingMode.Software },
                // Tray via StatusNotifierItem (GNOME's AppIndicator extension, KDE).
                UseDBusMenu = true,
                WmClass = "uflow",
            })
            .LogToTrace();
}

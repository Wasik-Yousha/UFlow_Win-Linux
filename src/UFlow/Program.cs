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
                var coreOk = SelfCheck.Run() == 0;
                var winOk = WindowsDiagnostics.Run(Console.Out);
                Console.WriteLine(winOk ? "\nWindows diagnostics: OK" : "\nWindows diagnostics: problems found");
                return coreOk && winOk ? 0 : 1;
            }

            var instance = SingleInstance.AcquireOrSignal();
            if (!instance.IsPrimary)
                return 0; // second launch already signaled the primary

            App.Instance = instance;
            App.StartupArgs = args;
            Log.Info("app", "single-instance acquired");

            // Contract: runs at login silently. Dev escape hatch via env var.
            if (OperatingSystem.IsWindows())
                LoginItem.EnsureEnabledForThisInstall();
            Log.Info("app", "login item ensured");

            return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        catch (Exception ex)
        {
            ReportFatal("UFlow failed to start", ex);
            return 1;
        }
    }

    private static void ReportFatal(string headline, Exception? ex)
    {
        var detail = ex is null ? "unknown" : $"{ex.GetType().Name}: {ex.Message}\n{ex.StackTrace}";
        Log.Error("app", $"FATAL {headline}: {detail}");
        FatalErrorDialog.Show(headline,
            $"{ex?.GetType().Name ?? "Error"}\n\n{ex?.Message}\n\nFull details in:\n{LogPath}");
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            // Explicit rendering fallback chain: never let GPU/compositor
            // initialization kill startup — Software always works.
            .With(new Win32PlatformOptions
            {
                RenderingMode = new[] { Win32RenderingMode.AngleEgl, Win32RenderingMode.Software },
            })
            .LogToTrace();
}

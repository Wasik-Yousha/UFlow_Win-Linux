using Avalonia;
using Avalonia.Win32;
using UFlow.Core;
using UFlow.Platform;

namespace UFlow;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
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
        AppPaths.CreateDefault().EnsureDirectories();
        Log.Init(AppPaths.CreateDefault());

        // Contract: runs at login silently. Dev escape hatch via env var.
        if (OperatingSystem.IsWindows())
            LoginItem.EnsureEnabledForThisInstall();

        try
        {
            return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        catch (Exception ex)
        {
            Log.Error("app", $"fatal: {ex.GetType().Name}: {ex.Message}");
            return 1;
        }
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .With(new Win32PlatformOptions())
            .LogToTrace();
}

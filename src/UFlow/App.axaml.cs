using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using UFlow.Platform;

namespace UFlow;

public partial class App : Application
{
    /// <summary>Set by Program before the builder runs.</summary>
    public static SingleInstance Instance { get; set; } = null!;

    /// <summary>Original command line (detects --autostart launches).</summary>
    public static string[] StartupArgs { get; set; } = Array.Empty<string>();

    public static AppServices? Services { get; private set; }

    private static IClassicDesktopStyleApplicationLifetime? _lifetime;

    public App()
    {
        // Tray-only agent: no window at startup; shutdown is explicit (Quit).
        // The mode itself is applied to the lifetime once available.
    }

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            _lifetime = desktop;
        }

        // Program sets Instance before the builder runs. When it is absent the
        // app is being hosted rather than launched — the headless UI tests do
        // exactly this — so the agent must not start.
        if (Instance is not null)
        {
            Services = new AppServices(this, Instance);
            Services.Start();
        }
        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>Explicit quit path (tray menu).</summary>
    public static void Exit()
    {
        var l = _lifetime ?? Application.Current?.ApplicationLifetime
            as IClassicDesktopStyleApplicationLifetime;
        l?.Shutdown();
    }
}

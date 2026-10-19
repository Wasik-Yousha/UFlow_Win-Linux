using System.Threading;
using Avalonia.Threading;
using UFlow.Core;
using UFlow.Core.Hooking;
using UFlow.Core.Speech;
using UFlow.Platform;
using UFlow.UI;
using UFlow.UI.Hud;
using UFlow.UI.Tray;

namespace UFlow;

/// <summary>
/// Composition root: builds the agent from its parts and owns their lifetime.
/// Kept as a plain class (no DI framework) on purpose — the dependency graph
/// is small and explicit.
/// </summary>
public sealed class AppServices : IDisposable
{
    private readonly App _app;
    private readonly AppPaths _paths;
    private readonly ParakeetEngine _engine;
    private readonly DictionaryService _dictionary;
    private readonly HistoryStore _history;
    private Settings _settings;
    private readonly SessionController _session;
    private readonly TriggerStateMachine _machine; // Right-Ctrl + Y
    private readonly KeyboardHook _hook;
    private readonly TrayService _tray;
    private readonly HudWindow _hud;
    private MainWindow? _window; // built lazily: the agent must run windowless
    private readonly CancellationTokenSource _lifetimeCts = new();

    public AppServices(App app, SingleInstance instance)
    {
        _app = app;
        _paths = AppPaths.CreateDefault();
        _paths.EnsureDirectories();

        Log.Init(_paths);

        _engine = new ParakeetEngine(_paths.ParakeetDir);
        _dictionary = new DictionaryService(_paths.DictionaryFile);
        _history = new HistoryStore(_paths.HistoryFile);
        _settings = Settings.Load(_paths.SettingsFile);
        ApplyAppearance();
        _hud = new HudWindow(); // created hidden; shown only for hotkey sessions
        // Linux pastes through the toolkit clipboard; any live TopLevel owns it.
        _session = new SessionController(_engine, _dictionary, _history, clipboard: () => _hud.Clipboard);
        _machine = new TriggerStateMachine(mode: _settings.HotkeyMode);
        _hook = new KeyboardHook(_machine);
        _tray = new TrayService(_session, quit: () => Quit(), openWindow: ShowWindow);

        Instance = instance;
    }

    public SingleInstance Instance { get; }

    /// <summary>Call once on the UI thread after the framework is ready.</summary>
    public void Start()
    {
        // Each surface degrades independently: the hotkey→capture→decode→paste
        // core must survive any UI-layer problem.
        try { _tray.Attach(); Log.Info("app", "tray attached"); }
        catch (Exception ex) { Log.Error("app", $"tray attach failed (continuing): {ex.GetType().Name}: {ex.Message}"); }

        // Contract: runs at login silently. Dev escape hatch via env var.
        LoginItem.EnsureEnabledForThisInstall();

        if (!Instance.IsPrimary)
            _tray.ShowAlreadyRunningNotice();
        Instance.WatchRequests(command =>
        {
            if (command == SingleInstance.ToggleCommand)
                _session.ToggleNow(DictationSource.Hotkey);
            else if (OperatingSystem.IsWindows())
                _tray.ShowAlreadyRunningNotice();
            else
                ShowWindow(); // the tray may not exist (stock GNOME), the window always does
        });

        _session.AttachToHook(_hook);
        _hook.StartFailed += reason => Dispatcher.UIThread.Post(() =>
            _session.ReportHookFailure(reason));
        _hook.Start();
        Log.Info("app", "agent started; chord=RightCtrl+Y (toggle)");

        // Manual launch? Confirm life to the user (autostart stays silent).
        var isAutostart = App.StartupArgs.Contains("--autostart", StringComparer.OrdinalIgnoreCase);
        if (isAutostart) { }
        else if (OperatingSystem.IsLinux() && UFlow.Core.Injection.ClipboardPaster.IsWayland)
            _tray.ShowNotice(
                "Wayland session: Right-Ctrl + Y only works while an X11 app is focused.\n" +
                $"For a global shortcut, bind \"{Environment.GetEnvironmentVariable("APPIMAGE") ?? Environment.ProcessPath} --toggle\" " +
                "in your desktop's keyboard settings.");
        else
            _tray.ShowWelcome();
        // Stock GNOME has no tray, so a manual Linux launch shows the window
        // rather than appearing to do nothing.
        if (OperatingSystem.IsLinux() && !isAutostart)
            ShowWindow();

        // HUD follows session phases; mic levels marshal to the UI thread.
        try
        {
            _session.PhaseChanged += phase => Dispatcher.UIThread.Post(() =>
            {
                switch (phase)
                {
                    case DictationPhase.Recording:
                        _hud.ShowForRecording(_session.RecordingStartedAt ?? DateTimeOffset.UtcNow);
                        break;
                    case DictationPhase.Transcribing:
                        _hud.ShowTranscribing();
                        break;
                    default:
                        _hud.HideBar();
                        break;
                }
            });
            _session.MicLevel += level => Dispatcher.UIThread.Post(() => _hud.PushLevel(level));
            Log.Info("app", "hud wired");
        }
        catch (Exception ex) { Log.Error("app", $"hud wiring failed (continuing): {ex.GetType().Name}"); }

        _ = PreflightModelAsync();
    }

    /// <summary>
    /// Opens the boombox window, creating it on first use. A tray agent must be
    /// able to run its whole life without one, so it is never built at startup.
    /// </summary>
    public void ShowWindow() => Dispatcher.UIThread.Post(() =>
    {
        try
        {
            if (_window is null)
            {
                _window = new MainWindow(_session, _history, _dictionary, _paths);
                _window.AppearanceCycleRequested += CycleAppearance;
            }
            _window.Reveal();
        }
        catch (Exception ex)
        {
            // The window is a surface, not the product: a failure here must not
            // take the hotkey path down with it.
            Log.Error("app", $"window failed to open: {ex.GetType().Name}: {ex.Message}");
        }
    });

    /// <summary>Resolves the token palette from the saved preference.</summary>
    private void ApplyAppearance() =>
        Tok.IsDark = _settings.Appearance switch
        {
            Appearance.Light => false,
            Appearance.Dark => true,
            // "System" follows Windows' app theme; Avalonia reports it once the
            // platform settings are up, and defaults to light before then.
            _ => Avalonia.Application.Current?.ActualThemeVariant == Avalonia.Styling.ThemeVariant.Dark,
        };

    private void CycleAppearance()
    {
        _settings = _settings.NextAppearance();
        _settings.Save(_paths.SettingsFile);
        ApplyAppearance();
        Log.Info("app", $"appearance -> {_settings.Appearance}");

        // Recreate: token brushes are baked into controls at build time.
        var old = _window;
        _window = null;
        old?.CloseForQuit();
        ShowWindow();
    }

    /// <summary>
    /// Quiet first-run model download: starts immediately when artifacts are
    /// missing so the user's first dictation isn't slow. The recognizer itself
    /// still pages in lazily at first use (idle-RAM bar). No popups; progress
    /// lives only in the tray tooltip.
    /// </summary>
    private async Task PreflightModelAsync()
    {
        if (_engine.ModelOnDisk())
        {
            Log.Info("model", "artifacts already present");
            return;
        }
        try
        {
            var downloader = new FirstRunModelDownloader(_paths.ParakeetDir);
            downloader.Progress += p => _session.ReportDownloadProgress(p.Percent);
            Log.Info("model", $"first-run download started (~{ModelManifest.TotalBytes / 1_000_000} MB)");
            await downloader.EnsureModelAsync(_lifetimeCts.Token);
            _session.ReportDownloadProgress(100);
            Log.Info("model", "first-run download finished");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Log.Error("model", $"download failed: {ex.GetType().Name}: {ex.Message}");
            // Surfaced through status; retry happens automatically at next use.
        }
    }

    public void Quit()
    {
        Log.Info("app", "quit requested");
        try
        {
            _lifetimeCts.Cancel();
            _hook.Dispose();
            _session.Dispose();
            _engine.Dispose();
            _tray.Dispose();
            Dispatcher.UIThread.Post(() =>
            {
                _hud.Close();
                if (_window is { } w) w.CloseForQuit();
            });
            Dispose();
        }
        finally
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(App.Exit);
        }
    }

    public void Dispose()
    {
        _lifetimeCts.Dispose();
    }
}

using System.Threading;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using UFlow.Core;
using UFlow.Core.Audio;
using UFlow.Core.Cleanup;
using UFlow.Core.Bangla;
using UFlow.Core.Hooking;
using UFlow.Core.Injection;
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
public sealed class AppServices : ISettingsHost, IWindowHost, ILanguageHost, IDisposable
{
    private readonly App _app;
    private readonly AppPaths _paths;
    private readonly ParakeetEngine _engine;
    private readonly DictionaryService _dictionary;
    private readonly HistoryStore _history;
    private Settings _settings;
    private readonly SessionController _session;
    private readonly CleanupService _cleanup;
    private readonly HotkeyService _hotkey;
    private readonly Updater _updater = new();
    private readonly TrayService _tray;
    private readonly HudWindow _hud;
    private MainWindow? _window; // built lazily: the agent must run windowless
    private readonly LanguageTranscriber _languages;
    private readonly Action _refreshLanguageMenu;
    private CancellationTokenSource? _languageDownload;

    /// <summary>The HUD's mode caption (the Mac's REC-lamp label: "EN",
    /// "Banglish", "বাংলা"…), set at each recording. Wired to
    /// <c>HudWindow.SetModeLabel</c> where the HUD has it.</summary>
    public static Action<string?>? HudModeLabel { get; set; }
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
        Sounds.Enabled = _settings.Sounds;
        SoundKit.Install();
        ApplyAppearance();
        _hud = new HudWindow(); // created hidden; shown only for hotkey sessions
        var injector = PlatformServices.CreateInjector(
            clipboard: () => _hud.Clipboard, // any TopLevel's clipboard is the system one
            pasteKeys: () => _settings.PasteKeys);
        _session = new SessionController(_engine, _dictionary, _history,
            PlatformServices.CreateAudioCapture(), injector);
        _session.TextOptions = () => new UFlow.Core.Text.TextContext
        {
            DropPadding = _settings.DropPadding,
            FormatForApp = _settings.FormatForApp,
        };
        _session.KeepRecordings = () => _settings.KeepRecordings;
        _cleanup = new CleanupService(_paths.ModelsRoot, () => _settings);
        _session.Cleanup = _cleanup;
        // Bangla / Banglish (Settings → Language, tray → Language).
        _languages = new LanguageTranscriber(_engine, LanguageTranscriber.ModelDir(_paths));
        _session.Languages = _languages;
        _session.Language = () => _settings.Language;
        _session.ChunkBanglaWhileTalking = () => _settings.ChunkBanglaWhileTalking;
        _session.ModelNeeded += mode => DownloadModel(mode);
        foreach (var kind in new[] { WhisperModelKind.Bangla, WhisperModelKind.CodeSwitch })
        {
            var engine = _languages.Engine(kind);
            engine.StateChanged += _ => RaiseLanguageModelChanged();
            engine.DownloadProgress += p =>
            {
                RaiseLanguageModelChanged();
                if (_languages.EngineFor(_settings.Language) == engine) _session.ReportDownloadProgress(p.Percent);
            };
        }
        _hotkey = new HotkeyService(PlatformServices.CreateKeyboardSource(),
            _settings.EffectiveHotkey, _settings.HotkeyMode);
        _tray = new TrayService(_session, quit: () => Quit(), openWindow: ShowWindow);
        (_tray.LanguageItem, _refreshLanguageMenu) = UFlow.UI.Tray.LanguageMenu.Build(
            () => _settings.Language,
            mode => Dispatcher.UIThread.Post(() => UpdateSettings(x => x with { Language = mode })));

        Instance = instance;
    }

    public SingleInstance Instance { get; }

    public Settings Settings => _settings;
    public HotkeyService Hotkey => _hotkey;
    HotkeyService? ISettingsHost.Hotkey => _hotkey;

    public Updater Updater => _updater;

    /// <summary>The on-device clean-up model (Settings → Clean-up).</summary>
    public CleanupService Cleanup => _cleanup;

    /// <summary>File picker for voice notes (tray menu, window button).</summary>
    public async Task PickVoiceNotesAsync()
    {
        try
        {
            var files = await _hud.StorageProvider.OpenFilePickerAsync(new Avalonia.Platform.Storage.FilePickerOpenOptions
            {
                Title = "Transcribe Voice Note",
                AllowMultiple = true,
                FileTypeFilter = new[]
                {
                    new Avalonia.Platform.Storage.FilePickerFileType("Audio")
                    {
                        Patterns = UFlow.Core.Audio.AudioFileDecoder.Extensions.Select(e => "*." + e).ToArray(),
                    },
                },
            });
            var paths = files.Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
            if (paths.Count > 0) await TranscribeFilesAsync(paths);
        }
        catch (Exception ex) { Log.Warn("voicenote", $"picker failed: {ex.GetType().Name}"); }
    }

    /// <summary>Voice notes → history + clipboard, with progress in a toast.
    /// Also the window's drop target.</summary>
    public async Task TranscribeFilesAsync(IReadOnlyList<string> paths)
    {
        var progress = new Progress<string>(m => _tray.ShowMessage(m));
        string? last = null;
        foreach (var path in paths)
        {
            try
            {
                var entry = await Task.Run(() => _session.TranscribeFileAsync(path, progress, _lifetimeCts.Token));
                if (entry is not null) last = entry.Text;
            }
            catch (Exception ex)
            {
                Log.Warn("voicenote", $"failed: {ex.GetType().Name}");
                _tray.ShowMessage($"Couldn't transcribe {Path.GetFileName(path)}: {ex.Message}");
            }
        }
        if (last is null) return;
        try { if (_hud.Clipboard is { } cb) await cb.SetTextAsync(last); } catch { }
        _tray.ShowMessage("Transcribed. It's in Transcriptions and on the clipboard.");
    }

    /// <summary>One-click update; quits once the new copy has been started.</summary>
    public void InstallUpdate() => _ = _updater.InstallAsync(Quit);

    // The main window's update strip reads the updater through IWindowHost.
    string? IWindowHost.AvailableUpdate => _updater.Available;

    event Action<string>? IWindowHost.UpdateAvailable
    {
        add => _updater.UpdateAvailable += value;
        remove => _updater.UpdateAvailable -= value;
    }

    event Action<string>? IWindowHost.UpdateStatus
    {
        add => _updater.Status += value;
        remove => _updater.Status -= value;
    }

    /// <summary>Saves a settings change and applies what it affects right away.</summary>
    public void UpdateSettings(Func<Settings, Settings> change)
    {
        var old = _settings;
        _settings = change(_settings);
        _settings.Save(_paths.SettingsFile);
        if (!Equals(old.EffectiveHotkey, _settings.EffectiveHotkey) || old.HotkeyMode != _settings.HotkeyMode)
            _hotkey.SetTrigger(_settings.EffectiveHotkey, _settings.HotkeyMode);
        Sounds.Enabled = _settings.Sounds;
        _cleanup.ApplySettings(old, _settings);
        if (old.CheckForUpdates != _settings.CheckForUpdates)
            _updater.SetEnabled(_settings.CheckForUpdates);
        if (old.OpenAtLogin != _settings.OpenAtLogin)
            LoginItem.Set(_settings.OpenAtLogin);
        if (old.Language != _settings.Language) LanguageChanged(old.Language, _settings.Language);
        if (old.Appearance != _settings.Appearance)
        {
            ApplyAppearance();
            RebuildWindow();
        }
        SettingsChanged?.Invoke(_settings);
    }

    public event Action<Settings>? SettingsChanged;

    /// <summary>Call once on the UI thread after the framework is ready.</summary>
    public void Start()
    {
        // Each surface degrades independently: the hotkey→capture→decode→paste
        // core must survive any UI-layer problem.
        try { _tray.Attach(); Log.Info("app", "tray attached"); }
        catch (Exception ex) { Log.Error("app", $"tray attach failed (continuing): {ex.GetType().Name}: {ex.Message}"); }

        if (!Instance.IsPrimary)
            _tray.ShowAlreadyRunningNotice(_settings.EffectiveHotkey.DisplayName);
        // Opening UFlow again (menu, launcher, `uflow`) brings the window up,
        // as on the Mac; with audio files it transcribes them instead.
        Instance.WatchShowRequests(files =>
        {
            if (files.Count > 0) Dispatcher.UIThread.Post(async () => await TranscribeFilesAsync(files));
            else ShowWindow();
        });

        _session.AttachToHotkey(_hotkey);
        _hotkey.StartFailed += reason => Dispatcher.UIThread.Post(() =>
            _session.ReportHookFailure(reason));
        _hotkey.Start();
        Log.Info("app", $"agent started on {PlatformServices.Describe()}; hotkey={_hotkey.Trigger.DisplayName} ({_hotkey.Mode})");

        // Manual launch? Confirm life to the user (autostart stays silent).
        var isAutostart = App.StartupArgs.Contains("--autostart", StringComparer.OrdinalIgnoreCase);
        var opened = UFlow.Platform.OpenWith.AudioArgs(App.StartupArgs);
        if (opened.Count > 0)
            Dispatcher.UIThread.Post(async () => await TranscribeFilesAsync(opened));
        else if (!isAutostart)
        {
            // A manual launch opens the window, like opening the Mac app.
            ShowWindow();
            _tray.ShowWelcome(_settings.EffectiveHotkey.DisplayName);
        }

        // HUD follows session phases; mic levels marshal to the UI thread.
        try
        {
            _session.PhaseChanged += phase => Dispatcher.UIThread.Post(() =>
            {
                switch (phase)
                {
                    case DictationPhase.Recording:
                        // The Mac's REC-lamp caption names the language mode ("EN", "বাংলা"…).
                        _hud.SetModeLabel(_settings.Language.ShortLabel().ToUpperInvariant());
                        try { HudModeLabel?.Invoke(_settings.Language.ShortLabel()); } catch { }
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

        _tray.VoiceNoteRequested += () => Dispatcher.UIThread.Post(async () => await PickVoiceNotesAsync());
        _updater.UpdateAvailable += v => _tray.ShowUpdate(v, InstallUpdate);
        _updater.Status += msg => _tray.ShowMessage(msg);
        _updater.SetEnabled(_settings.CheckForUpdates);

        _ = PreflightModelAsync();
        // A Bangla mode chosen earlier whose model never finished: carry on.
        if (_settings.Language.UsesWhisper() && !_languages.IsInstalled(_settings.Language))
            DownloadModel(_settings.Language);
    }

    /// <summary>
    /// Opens the boombox window, creating it on first use. A tray agent must be
    /// able to run its whole life without one, so it is never built at startup.
    /// </summary>
    public void ShowWindow() => ShowWindow(null);

    private void ShowWindow(Action<MainWindow>? prepare) => Dispatcher.UIThread.Post(() =>
    {
        try
        {
            if (_window is null)
            {
                _window = new MainWindow(_session, _history, _dictionary, _paths, this, this);
                prepare?.Invoke(_window);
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

    private void RebuildWindow()
    {
        // Recreate: token brushes are baked into controls at build time. The
        // change came from Settings → More settings, so the new window opens
        // there, where the old one was and at its size.
        if (_window is null) return;
        var old = _window;
        _window = null;
        var (position, width, height, visible) = (old.Position, old.Width, old.Height, old.IsVisible);
        Log.Info("app", $"appearance -> {_settings.Appearance}");
        old.CloseForQuit();
        if (!visible) return; // built again, in the new palette, when next opened
        ShowWindow(w =>
        {
            w.WindowStartupLocation = Avalonia.Controls.WindowStartupLocation.Manual;
            w.Position = position;
            w.Width = width;
            w.Height = height;
            w.ShowSettings(expandMore: true);
        });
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

    // ---- Language modes ------------------------------------------------------

    LanguageTranscriber? ILanguageHost.Languages => _languages;

    public event Action? LanguageModelChanged;

    private void RaiseLanguageModelChanged()
    {
        try { LanguageModelChanged?.Invoke(); } catch (Exception ex) { Log.Warn("bangla", $"model-state handler: {ex.GetType().Name}"); }
    }

    /// <summary>A new mode: free the old model now (unless shared), and fetch
    /// the new one's right away, as the Mac does when the mode is picked.</summary>
    private void LanguageChanged(LanguageMode old, LanguageMode now)
    {
        Log.Info("bangla", $"language {old} -> {now}");
        _languages.ModeChanged(old, now);
        _refreshLanguageMenu();
        if (now.UsesWhisper() && !_languages.IsInstalled(now)) DownloadModel(now);
    }

    /// <summary>Downloads (resumable) and verifies the mode's model in the
    /// background; progress shows in Settings → Language and the tray tooltip.</summary>
    public void DownloadModel(LanguageMode mode)
    {
        if (_languages.EngineFor(mode) is not { } engine || engine.ModelOnDisk()) return;
        if (engine.State == UFlow.Core.Speech.EngineState.Downloading) return;
        engine.ResetFailure();
        var cts = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCts.Token);
        Interlocked.Exchange(ref _languageDownload, cts)?.Cancel();
        _ = Task.Run(async () =>
        {
            try
            {
                Log.Info("bangla", $"downloading {engine.Model.FileName}");
                await engine.InstallAsync(cts.Token);
                _tray.ShowMessage($"The {mode.Label()} model is ready. Hold your shortcut and talk.");
            }
            catch (OperationCanceledException) { Log.Info("bangla", "model download cancelled"); }
            catch (Exception ex)
            {
                Log.Warn("bangla", $"model download failed: {ex.GetType().Name}");
                _tray.ShowMessage($"Couldn't download the {mode.Label()} model: {ex.Message}");
            }
            finally { RaiseLanguageModelChanged(); }
        });
    }

    public void CancelModelDownload() => Interlocked.Exchange(ref _languageDownload, null)?.Cancel();

    public void Quit()
    {
        Log.Info("app", "quit requested");
        try
        {
            _lifetimeCts.Cancel();
            _hotkey.Dispose();
            _updater.Dispose();
            _session.Dispose();
            _cleanup.Dispose();
            _languages.Dispose();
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

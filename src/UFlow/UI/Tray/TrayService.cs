using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using UFlow.Core;
using UFlow.Core.Speech;

namespace UFlow.UI.Tray;

/// <summary>
/// The tray agent's only permanent face: mic glyph icon + contract menu
/// (Open UFlow / Settings / Check state / Quit). Open and Settings arrive
/// with their windows in later phases; they are visible placeholders now.
/// The icon bitmap is drawn in code at startup.
/// </summary>
public sealed class TrayService : IDisposable
{
    private readonly SessionController _session;
    private readonly Action _quit;
    private readonly Action _openWindow;
    private TrayIcon? _trayIcon;
    private TrayIcons? _icons;
    private StatusToast? _toast;
    private string? _lastShownError;
    private NativeMenuItem? _updateItem;

    public event Action? VoiceNoteRequested;

    /// <summary>Tray → Language (<see cref="LanguageMenu"/>); set before <see cref="Attach"/>.</summary>
    public NativeMenuItem? LanguageItem { get; set; }
    private Action? _installUpdate;

    /// <summary>A newer version is out: menu item + one notice, like the Mac.</summary>
    public void ShowUpdate(string version, Action install) => Dispatcher.UIThread.Post(() =>
    {
        _installUpdate = install;
        if (_updateItem is not null)
        {
            _updateItem.Header = $"Update to UFlow {version}";
            _updateItem.IsVisible = true;
        }
        _toast?.ShowMessage($"UFlow {version} is available. Tray menu → Update to UFlow {version}. Your settings stay.");
    });

    public void ShowMessage(string message) => Dispatcher.UIThread.Post(() => _toast?.ShowMessage(message));

    public TrayService(SessionController session, Action quit, Action openWindow)
    {
        _session = session;
        _quit = quit;
        _openWindow = openWindow;
    }

    /// <summary>Call once, on the UI thread, after Avalonia is up.</summary>
    public void Attach()
    {
        _toast = new StatusToast();

        var menu = new NativeMenu();
        var open = new NativeMenuItem("Open UFlow");
        open.Click += (_, _) => _openWindow();
        menu.Items.Add(open);
        var note = new NativeMenuItem("Transcribe Voice Note…");
        note.Click += (_, _) => VoiceNoteRequested?.Invoke();
        menu.Items.Add(note);
        var pasteLast = new NativeMenuItem("Paste Last Dictation (Ctrl+Alt+V)");
        pasteLast.Click += (_, _) => _ = _session.RepasteLastAsync();
        menu.Items.Add(pasteLast);
        if (LanguageItem is not null) menu.Items.Add(LanguageItem);
        var check = new NativeMenuItem("Check state");
        check.Click += (_, _) => ShowStatus();
        menu.Items.Add(check);
        _updateItem = new NativeMenuItem("Update now") { IsVisible = false };
        _updateItem.Click += (_, _) => _installUpdate?.Invoke();
        menu.Items.Add(_updateItem);
        menu.Items.Add(new NativeMenuItemSeparator());
        var quitItem = new NativeMenuItem("Quit");
        quitItem.Click += (_, _) => _quit();
        menu.Items.Add(quitItem);

        _trayIcon = new TrayIcon
        {
            Icon = Tok.AppIcon,
            ToolTipText = "UFlow — starting…",
            Menu = menu,
            IsVisible = true,
        };
        _trayIcon.Clicked += (_, _) => _openWindow();

        // Register via the attached-icons collection (Avalonia 11 pattern).
        var app = Application.Current;
        if (app is not null)
        {
            _icons = TrayIcon.GetIcons(app) ?? new TrayIcons();
            _icons.Add(_trayIcon);
            TrayIcon.SetIcons(app, _icons);
        }

        _session.StatusChanged += status => Dispatcher.UIThread.Post(() =>
        {
            if (_trayIcon is null) return;
            var tip = "UFlow";
            if (!status.ModelOnDisk && status.Engine == EngineState.Downloading)
                tip += $" — downloading speech model… {status.ModelDownloadPercent}%";
            else
                tip += $" — {status.Phase}";
            _trayIcon.ToolTipText = tip;

            if (status.LastError is not null && status.LastError != _lastShownError)
            {
                _lastShownError = status.LastError;
                _toast?.ShowMessage(status.LastError);
            }
        });

        Log.Info("tray", "attached");
    }

    private void ShowStatus()
    {
        var status = _session.Snapshot();
        var message = status.LastError ?? status.ToString();
        Dispatcher.UIThread.Post(() => _toast?.ShowMessage($"UFlow · {message}"));
    }

    public void ShowAlreadyRunningNotice(string hotkey)
    {
        Dispatcher.UIThread.Post(() =>
            _toast?.ShowMessage($"UFlow is already running — hold {hotkey} to dictate."));
    }

    /// <summary>
    /// One friendly cue on MANUAL launches (not login autostart): confirms the
    /// agent is alive, since a tray-only app otherwise looks like "nothing
    /// happened". Still non-activating; auto-dismisses.
    /// </summary>
    public void ShowWelcome(string hotkey)
    {
        Dispatcher.UIThread.Post(() => _toast?.ShowMessage(
            $"UFlow is running — hold {hotkey} anywhere to dictate.\n" +
            "First launch downloads the speech model quietly (see tray tooltip)."));
    }

    public void Dispose()
    {
        if (_trayIcon is not null)
        {
            _icons?.Remove(_trayIcon);
            _trayIcon.Dispose();
            _trayIcon = null;
        }
        _toast?.Dispose();
    }
}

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
    private TrayIcon? _trayIcon;
    private TrayIcons? _icons;
    private StatusToast? _toast;
    private string? _lastShownError;

    public TrayService(SessionController session, Action quit)
    {
        _session = session;
        _quit = quit;
    }

    /// <summary>Call once, on the UI thread, after Avalonia is up.</summary>
    public void Attach()
    {
        _toast = new StatusToast();

        var menu = new NativeMenu();
        menu.Items.Add(new NativeMenuItem("Open UFlow") { IsEnabled = false, ToolTip = "Arrives with the boombox window (Phase 4)" });
        menu.Items.Add(new NativeMenuItem("Settings") { IsEnabled = false, ToolTip = "Arrives with settings page (Phase 3)" });
        var check = new NativeMenuItem("Check state");
        check.Click += (_, _) => ShowStatus();
        menu.Items.Add(check);
        menu.Items.Add(new NativeMenuItemSeparator());
        var quitItem = new NativeMenuItem("Quit");
        quitItem.Click += (_, _) => _quit();
        menu.Items.Add(quitItem);

        _trayIcon = new TrayIcon
        {
            Icon = DrawMicGlyph(),
            ToolTipText = "UFlow — starting…",
            Menu = menu,
            IsVisible = true,
        };
        _trayIcon.Clicked += (_, _) => ShowStatus();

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

    public void ShowAlreadyRunningNotice()
    {
        Dispatcher.UIThread.Post(() =>
            _toast?.ShowMessage("UFlow is already running — press Right-Ctrl + Y to dictate."));
    }

    /// <summary>
    /// One friendly cue on MANUAL launches (not login autostart): confirms the
    /// agent is alive, since a tray-only app otherwise looks like "nothing
    /// happened". Still non-activating; auto-dismisses.
    /// </summary>
    public void ShowWelcome()
    {
        Dispatcher.UIThread.Post(() => _toast?.ShowMessage(
            "UFlow is running — press Right-Ctrl + Y anywhere to dictate.\n" +
            "First launch downloads the speech model quietly (see tray tooltip)."));
    }

    /// <summary>Vintage-mic glyph drawn at runtime; placeholder palette until Phase 2.</summary>
    private static WindowIcon DrawMicGlyph()
    {
        const double size = 64;
        var rtb = new RenderTargetBitmap(new PixelSize(64, 64), new Vector(96, 96));
        using (var dc = rtb.CreateDrawingContext())
        {
            var bg = new SolidColorBrush(Color.Parse("#1D1D1F"));
            var cream = new SolidColorBrush(Color.Parse("#EFE7D2"));
            dc.FillRectangle(bg, new Rect(0, 0, size, size), 14);

            // Capsule body.
            dc.FillRectangle(cream, new Rect(25, 11, 14, 24), 7);
            // Cradle arc under the capsule.
            var arc = new StreamGeometry();
            using (var ctx = arc.Open())
            {
                ctx.BeginFigure(new Point(17, 31), isFilled: false);
                ctx.ArcTo(new Point(47, 31), new Size(15, 15),
                    rotationAngle: 0, isLargeArc: false,
                    SweepDirection.CounterClockwise);
                ctx.EndFigure(false);
            }
            dc.DrawGeometry(null, new Pen(cream, 3, lineCap: PenLineCap.Round), arc);
            // Stem and base.
            dc.DrawLine(new Pen(cream, 3, lineCap: PenLineCap.Round),
                new Point(32, 45), new Point(32, 51));
            dc.DrawLine(new Pen(cream, 3, lineCap: PenLineCap.Round),
                new Point(23, 52), new Point(41, 52));
        }
        return new WindowIcon(rtb);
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

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Media;
using Avalonia.Threading;
using UFlow.Core;
using UFlow.Win32;

namespace UFlow.UI.Hud;

/// <summary>
/// Phase-2 recorder bar. Contract rules:
///  - Appears ONLY for hotkey-started sessions (all sessions are, today).
///  - NEVER activates: ShowActivated=false + WS_EX_NOACTIVATE |
///    WS_EX_TOOLWINDOW re-applied on every show; never appears in Alt-Tab.
///  - Topmost over the app being dictated into, bottom-center of the
///    monitor that contains the foreground window (per-monitor DPI aware).
///  - Recording: blinking REC lamp + live RMS waveform + MM:SS counter.
///    Transcribing: amber steady lamp + frozen waveform + status text.
///
/// Styling is deliberately functional placeholder until the Phase-4 tokens.
/// </summary>
public sealed class HudWindow : Window
{
    private readonly WaveformControl _waveform = new();
    private readonly SevenSegmentClock _clock = new() { Text = "00:00" };
    private readonly Ellipse _lamp = MakeLamp(Color.Parse("#FF453A"));
    private readonly TextBlock _stateText = new()
    {
        Text = string.Empty,
        FontSize = 12,
        Foreground = new SolidColorBrush(Color.Parse("#B9B4A6")),
        VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
        MinWidth = 86,
        TextAlignment = TextAlignment.Right,
    };
    private readonly DispatcherTimer _tick;
    private DateTimeOffset? _startedAt;
    private DictationPhase _phase = DictationPhase.Idle;
    private int _blink;

    public HudWindow()
    {
        SystemDecorations = SystemDecorations.None;
        TransparencyBackgroundFallback = Brushes.Transparent;
        Background = new SolidColorBrush(Color.FromArgb(242, 18, 18, 20));
        CanResize = false;
        ShowInTaskbar = false;      // never in taskbar...
        Topmost = true;
        ShowActivated = false;      // ...never focused/activated on show...
        Focusable = false;          // ...or at all
        Title = "UFlowHUD";         // hidden toolwindow anyway
        SizeToContent = SizeToContent.WidthAndHeight;

        Content = new Border
        {
            CornerRadius = new CornerRadius(14),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.Parse("#2AEFE7D2")),
            Padding = new Thickness(18, 12),
            Child = new StackPanel
            {
                Orientation = Avalonia.Layout.Orientation.Horizontal,
                Spacing = 12,
                Children =
                {
                    new StackPanel
                    {
                        VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                        Children = { _lamp },
                    },
                    _waveform,
                    _clock,
                    _stateText,
                },
            },
        };

        _tick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        _tick.Tick += OnTick;
    }

    /// <summary>Re-place once the first real layout pass has measured us.</summary>
    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        PlaceNearForegroundScreenBottom();
        ApplyNonActivatingStyles();
    }

    private static Ellipse MakeLamp(Color color) => new()
    {
        Width = 14,
        Height = 14,
        Fill = new SolidColorBrush(color),
        Stroke = new SolidColorBrush(Color.Parse("#55FFFFFF")),
        StrokeThickness = 1,
        Opacity = 1,
    };

    /// <summary>Recording state: reset visuals and appear.</summary>
    public void ShowForRecording(DateTimeOffset startedAt)
    {
        _phase = DictationPhase.Recording;
        _startedAt = startedAt;
        _blink = 0;
        _clock.Text = "00:00";
        _waveform.Reset();
        SetLamp(Color.Parse("#FF453A"), opacity: 1);
        _stateText.Text = "REC";
        _stateText.Foreground = new SolidColorBrush(Color.Parse("#FF7B72"));

        if (!IsVisible)
        {
            PlaceNearForegroundScreenBottom();
            Show();
            ApplyNonActivatingStyles();
        }
        else
        {
            PlaceNearForegroundScreenBottom();
            ApplyNonActivatingStyles();
        }
        _tick.Start();
    }

    /// <summary>Transcribing variant: amber steady lamp, frozen trace.</summary>
    public void ShowTranscribing()
    {
        if (!IsVisible) return; // hotkey-only bar; nothing to morph otherwise
        _phase = DictationPhase.Transcribing;
        _tick.Stop();
        SetLamp(Color.Parse("#FFD60A"), opacity: 1);
        _stateText.Text = "transcribing…";
        _stateText.Foreground = new SolidColorBrush(Color.Parse("#FFD60A"));
        _clock.Text = Format(_startedAt is null ? TimeSpan.Zero : DateTimeOffset.UtcNow - _startedAt.Value);
    }

    public void HideBar()
    {
        _tick.Stop();
        _phase = DictationPhase.Idle;
        _startedAt = null;
        Hide();
    }

    /// <summary>Live mic level from the capture thread (already throttled).</summary>
    public void PushLevel(float level01)
    {
        if (_phase != DictationPhase.Recording || !IsVisible) return;
        _waveform.PushLevel(level01);
    }

    private void OnTick(object? sender, EventArgs e)
    {
        if (_phase == DictationPhase.Recording)
        {
            // Lamp blink + clock refresh in one cheap tick.
            _blink++;
            _lamp.Opacity = _blink % 2 == 0 ? 1 : 0.25;
            if (_startedAt is not null)
                _clock.Text = Format(DateTimeOffset.UtcNow - _startedAt.Value);
        }
    }

    private static string Format(TimeSpan t)
    {
        if (t < TimeSpan.Zero) t = TimeSpan.Zero;
        return $"{(int)t.TotalMinutes:00}:{t.Seconds:00}";
    }

    private void SetLamp(Color color, double opacity)
    {
        _lamp.Fill = new SolidColorBrush(color);
        _lamp.Opacity = opacity;
    }

    /// <summary>
    /// Bottom-center of the working area of the monitor containing the
    /// foreground window — the screen the user is looking at.
    /// </summary>
    private void PlaceNearForegroundScreenBottom()
    {
        var screens = Screens.All;
        var target = Screens.Primary ?? (screens.Count > 0 ? screens[0] : null);
        if (target is null) return;

        // Linux: primary screen. X11 has no cheap "monitor of the focused
        // window" query worth a second display connection for a HUD.
        var fg = OperatingSystem.IsWindows() ? NativeMethods.GetForegroundWindow() : IntPtr.Zero;
        if (fg != IntPtr.Zero && NativeMethods.GetWindowRect(fg, out var r))
        {
            var cx = r.Left + (r.Right - r.Left) / 2;
            var cy = r.Top + (r.Bottom - r.Top) / 2;
            foreach (var s in screens)
            {
                var b = s.Bounds;
                if (cx >= b.X && cx < b.X + b.Width && cy >= b.Y && cy < b.Y + b.Height)
                {
                    target = s;
                    break;
                }
            }
        }

        var wa = target.WorkingArea;
        var scale = target.Scaling;

        var wPx = double.IsFinite(Bounds.Width) && Bounds.Width > 0
            ? (int)(Bounds.Width * scale) : (int)(430 * scale);
        var hPx = double.IsFinite(Bounds.Height) && Bounds.Height > 0
            ? (int)(Bounds.Height * scale) : (int)(64 * scale);

        const int marginPx = 56; // clears most taskbars/docks
        Position = new PixelPoint(
            wa.X + Math.Max(marginPx, (wa.Width - wPx) / 2),
            wa.Y + wa.Height - hPx - marginPx);
    }

    /// <summary>
    /// Belt-and-braces NOACTIVATE enforcement: Avalonia's ShowActivated=false
    /// covers the show path; these Win32 ex-styles cover click-through focus
    /// behavior for the window's lifetime on screen.
    /// </summary>
    private void ApplyNonActivatingStyles()
    {
        if (!OperatingSystem.IsWindows()) return; // ShowActivated/Topmost cover X11
        try
        {
            var hwnd = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
            if (hwnd == IntPtr.Zero) return;
            var style = NativeMethods.GetWindowLongPtrW(hwnd, NativeMethods.GwlExStyle).ToInt64();
            style |= NativeMethods.WsExNoactivate | NativeMethods.WsExToolWindow | NativeMethods.WsExTopmost;
            NativeMethods.SetWindowLongPtrW(hwnd, NativeMethods.GwlExStyle, new IntPtr(style));
        }
        catch (Exception ex)
        {
            Log.Warn("hud", $"style apply failed: {ex.GetType().Name}");
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _tick.Stop();
        base.OnClosed(e);
    }
}

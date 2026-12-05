using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using UFlow.Core;
using UFlow.Platform.Linux;
using UFlow.Win32;

[assembly: InternalsVisibleTo("UFlow.Tests")]

namespace UFlow.UI.Hud;

/// <summary>
/// The floating recorder bar: a miniature deck (REC lamp, cream level well,
/// seven-segment counter) that floats over whatever the user is typing in.
/// A port of the Mac's HUDPanel.swift.
///
/// Focus-safety contract (the paste must land in the app the user was in):
///  - ShowActivated=false, Focusable=false, never Activate().
///  - Windows: WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW re-applied on every show,
///    so it never activates on click and never appears in Alt-Tab.
///  - X11 (and XWayland under GNOME): _NET_WM_WINDOW_TYPE_UTILITY, which
///    Mutter does not focus on map, plus Topmost and no taskbar entry.
///  - Clicks pass through: content is not hit-testable, and on X11 the
///    window has an empty input shape (the Mac's ignoresMouseEvents).
///
/// Placement: bottom-centre of the work area of the screen the foreground
/// window (Windows) or the pointer is on, 32 DIP above the taskbar or dock.
///
/// Cost: the lamp and counter tick only on their own boundaries (every
/// 0.55 s and 1 s). The level well repaints once per mic level (~30 Hz) and
/// is the only thing that does; the transcribing sweep runs a 30 Hz timer
/// that exists only in that phase.
/// </summary>
public sealed class HudWindow : Window
{
    private enum Phase { Idle, Recording, Transcribing }

    /// <summary>Room round the body for its drop shadow, when the window can
    /// be transparent. Covers Tok.Sh.Deck's blur and offset.</summary>
    private const double ShadowMargin = 16;

    /// <summary>Tests switch the fades off so a capture shows the settled bar.</summary>
    internal static bool AnimateFades { get; set; } = true;

    /// <summary>The wall clock. Tests pin it so lamp, counter and sweep are
    /// deterministic; everything time-based reads it.</summary>
    internal Func<DateTimeOffset> Now { get; set; } = () => DateTimeOffset.UtcNow;

    private readonly Border _body;
    private readonly Grid _row;
    private readonly Border _lamp;
    private readonly TextBlock _caption;
    private readonly HudWell _well = new();

    /// <summary>The level well, for tests.</summary>
    internal HudWell Well => _well;
    private readonly HudClock _clock = new();
    private readonly Border _counter;
    private readonly DispatcherTimer _tick = new();
    private readonly DispatcherTimer _scan = new() { Interval = TimeSpan.FromMilliseconds(1000.0 / 30) };

    private Phase _phase = Phase.Idle;
    private DateTimeOffset _startedAt;
    private DateTimeOffset _scanStartedAt;
    private string? _modeLabel;
    private bool? _builtDark;
    private bool _transparent;
    private bool? _lampLit;
    private int _shownSeconds = -1;
    private int _hideGeneration;
    private bool _hiding;
    private bool _clickThrough;

    public HudWindow()
    {
        SystemDecorations = SystemDecorations.None;
        CanResize = false;
        ShowInTaskbar = false;
        Topmost = true;
        ShowActivated = false;
        Focusable = false;
        Title = "UFlowHUD";
        SizeToContent = SizeToContent.Manual;
        TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent };
        TransparencyBackgroundFallback = Brushes.Transparent;
        Background = Brushes.Transparent;
        // A utility window: Mutter neither focuses it on map nor lists it.
        // Set before the first map, which is when the WM reads it.
        X11Properties.SetNetWmWindowType(this, Avalonia.Controls.Platform.X11NetWmWindowType.Utility);

        _lamp = new Border
        {
            Width = Tok.S.S8,
            Height = Tok.S.S8,
            CornerRadius = new CornerRadius(Tok.S.S8 / 2),
            BorderThickness = new Thickness(Tok.W.Hairline),
            VerticalAlignment = VerticalAlignment.Center,
        };
        _caption = Tok.Text("REC", Tok.T.HardwareSm);
        _caption.VerticalAlignment = VerticalAlignment.Center;

        var lampBlock = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = Tok.S.S6,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _lamp, _caption },
        };

        // The counter: the deck's COUNTER module in miniature, a black window
        // claiming exactly the width four digits and a colon need.
        _counter = new Border
        {
            CornerRadius = new CornerRadius(Tok.R.Panel),
            BorderThickness = new Thickness(Tok.W.Hairline),
            // Mac: .padding(v 4, h 6) outside the clock; the emboss hairline is
            // drawn over the edge, so it comes out of that padding here.
            Padding = new Thickness(Tok.S.S6 - Tok.W.Hairline, Tok.S.S4 - Tok.W.Hairline),
            VerticalAlignment = VerticalAlignment.Center,
            Child = _clock,
        };

        _row = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            ColumnSpacing = Tok.S.S8,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _row.Children.Add(lampBlock);
        Grid.SetColumn(_well, 1);
        _row.Children.Add(_well);
        Grid.SetColumn(_counter, 2);
        _row.Children.Add(_counter);

        _body = new Border
        {
            Height = Tok.L.HudHeight,
            MinWidth = Tok.L.HudWidth,
            BorderThickness = new Thickness(Tok.W.Hairline),
            // Mac: 12 pt sides with the emboss drawn over the edge.
            Padding = new Thickness(Tok.S.S12 - Tok.W.Hairline, Tok.S.S2 - Tok.W.Hairline),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            Opacity = 0,
            Child = _row,
        };
        Content = _body;
        IsHitTestVisible = false;

        _tick.Tick += (_, _) => OnClockTick();
        _scan.Tick += (_, _) => UpdateScan();
    }

    // ---------------------------------------------------------------------
    // Public surface used by AppServices
    // ---------------------------------------------------------------------

    /// <summary>Recording: reset the trace and counter and appear.</summary>
    public void ShowForRecording(DateTimeOffset startedAt)
    {
        _phase = Phase.Recording;
        _startedAt = startedAt;
        _scan.Stop();
        ResolveTheme();
        _well.Reset(Now());
        Grid.SetColumnSpan(_well, 1);
        _counter.IsVisible = true;
        ApplyCaption();
        _lampLit = null;
        _shownSeconds = -1;
        OnClockTick();
        Present();
    }

    /// <summary>Transcribing: the lamp parks dark, the counter comes off and
    /// a slow hump sweeps the well. Only morphs a bar that is already up, so
    /// voice-note transcription never brings it on screen.</summary>
    public void ShowTranscribing()
    {
        if (!IsVisible) return;
        // A repeat call keeps the sweep where it is.
        if (_phase != Phase.Transcribing) _scanStartedAt = Now();
        _phase = Phase.Transcribing;
        _tick.Stop();
        ResolveTheme();
        _counter.IsVisible = false;
        Grid.SetColumnSpan(_well, 2);
        ApplyCaption();
        SetLamp(false);
        UpdateScan();
        _scan.Start();
        Present();
    }

    public void HideBar()
    {
        _tick.Stop();
        _scan.Stop();
        _phase = Phase.Idle;
        if (!IsVisible || _hiding) return;
        var generation = ++_hideGeneration;
        if (!Fades)
        {
            Hide();
            return;
        }
        _hiding = true;
        _body.Opacity = 0;
        // Ordered out just after the fade, unless a show came in meanwhile.
        DispatcherTimer.RunOnce(() =>
        {
            if (generation != _hideGeneration || !_hiding) return;
            _hiding = false;
            Hide();
        }, TimeSpan.FromSeconds(Tok.M.HudFade + 0.01));
    }

    /// <summary>Live mic level (0..1, linear RMS with headroom) from the
    /// capture, already marshalled to the UI thread.</summary>
    public void PushLevel(float level01)
    {
        if (_phase != Phase.Recording || !IsVisible) return;
        _well.Push(level01, Now());
    }

    /// <summary>
    /// The dictation mode caption beside the lamp, e.g. "BANGLA", shown while
    /// recording; null restores "REC". Like the Mac, the blinking lamp already
    /// says "recording", so a mode name takes the caption's place.
    /// </summary>
    public void SetModeLabel(string? label)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => SetModeLabel(label));
            return;
        }
        _modeLabel = string.IsNullOrWhiteSpace(label) ? null : label.Trim();
        if (_phase != Phase.Recording) return;
        ApplyCaption();
        if (IsVisible) Fit();
    }

    // ---------------------------------------------------------------------
    // Show / hide
    // ---------------------------------------------------------------------

    private void Present()
    {
        _hideGeneration++;
        _hiding = false;
        Fit();
        if (!IsVisible)
        {
            _body.Opacity = 0;
            Show();
        }
        ApplyNonActivatingStyles();
        // A short fade runs alongside; it never delays recording start.
        _body.Opacity = 1;
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        ApplyNonActivatingStyles();
        // The compositor's answer is known only now, and a window manager may
        // have placed the window on map: size and place it again.
        Fit();
    }

    protected override void OnClosed(EventArgs e)
    {
        _tick.Stop();
        _scan.Stop();
        _hideGeneration++;
        base.OnClosed(e);
    }

    /// <summary>Sizes the window round the body (plus its shadow room) and
    /// places it.</summary>
    private void Fit()
    {
        UpdateSurface();
        _body.Width = double.NaN;
        _body.Measure(Size.Infinity);
        var bodyWidth = Math.Ceiling(Math.Max(Tok.L.HudWidth, _body.DesiredSize.Width));
        _body.Width = bodyWidth;
        var margin = _transparent ? ShadowMargin : 0;
        Width = bodyWidth + margin * 2;
        Height = Tok.L.HudHeight + margin * 2;
        PlaceOnActiveScreen(Width, margin);
    }

    /// <summary>
    /// Transparent where the platform composites (Windows, any X11 session
    /// with a compositor, which GNOME always has): rounded corners and a drop
    /// shadow. Without one the window is opaque, so the body fills it square
    /// in the chassis colour rather than showing black corners.
    /// Returns whether the mode changed.
    /// </summary>
    private bool UpdateSurface()
    {
        var transparent = ActualTransparencyLevel != WindowTransparencyLevel.None;
        if (transparent == _transparent) return false;
        _transparent = transparent;
        ApplySurface();
        return true;
    }

    /// <summary>Fades only where there is something to fade over: an opaque
    /// window would just flash its background first.</summary>
    private bool Fades => AnimateFades && _transparent;

    private void ApplySurface()
    {
        _body.Transitions = Fades
            ? new Transitions
            {
                new DoubleTransition
                {
                    Property = OpacityProperty,
                    Duration = TimeSpan.FromSeconds(Tok.M.HudFade),
                    Easing = new CubicEaseInOut(),
                },
            }
            : null;
        if (_transparent)
        {
            Background = Brushes.Transparent;
            _body.CornerRadius = new CornerRadius(Tok.R.Control);
            // Stands in for the NSPanel's system shadow.
            _body.BoxShadow = Tok.Sh.Deck.ToBoxShadows();
        }
        else
        {
            Background = Tok.Grad.Chassis;
            _body.CornerRadius = new CornerRadius(0);
            _body.BoxShadow = default;
        }
    }

    private void ResolveTheme()
    {
        // Tok brushes are read once per palette and cached by the parts, so
        // nothing allocates per frame. The bar outlives a theme change (only
        // the main window is rebuilt), so it re-reads them here.
        if (_builtDark == Tok.IsDark) return;
        _builtDark = Tok.IsDark;
        _body.Background = Tok.Grad.Chassis;
        _body.BorderBrush = Tok.Grad.Emboss;
        _counter.Background = Tok.C.LedWindow;
        _counter.BorderBrush = Tok.Grad.EmbossInset;
        _lamp.BorderBrush = Tok.C.RecordBezel;
        _well.ResolveBrushes();
        _clock.ResolveBrushes();
        _transparent = ActualTransparencyLevel != WindowTransparencyLevel.None;
        ApplySurface();
        _lampLit = null;
    }

    private void ApplyCaption()
    {
        var recording = _phase != Phase.Transcribing;
        var text = recording ? _modeLabel ?? "REC" : "Transcribing";
        _caption.Text = text.ToUpperInvariant();
        _caption.Foreground = recording ? Tok.C.Accent : Tok.C.TextSecondary;
    }

    // ---------------------------------------------------------------------
    // Lamp and counter
    // ---------------------------------------------------------------------

    /// <summary>
    /// The lamp is phase-locked to the take, so the first blink lands the
    /// instant the bar appears. It switches hard, like a tally lamp. The
    /// timer is rescheduled to the next half-blink or whole-second boundary,
    /// so neither the lamp nor the counter repaints more than it changes.
    /// </summary>
    private void OnClockTick()
    {
        _tick.Stop();
        if (_phase != Phase.Recording) return;
        var elapsed = Math.Max(0, (Now() - _startedAt).TotalSeconds);
        var half = Tok.M.LampBlink / 2;
        var halves = (long)Math.Floor(elapsed / half);
        SetLamp(halves % 2 == 0);

        var seconds = (int)Math.Floor(elapsed);
        if (seconds != _shownSeconds)
        {
            _shownSeconds = seconds;
            _clock.Seconds = seconds;
        }

        var nextLamp = (halves + 1) * half - elapsed;
        var nextSecond = seconds + 1 - elapsed;
        var wait = Math.Clamp(Math.Min(nextLamp, nextSecond) + 0.005, 0.01, 1.0);
        _tick.Interval = TimeSpan.FromSeconds(wait);
        _tick.Start();
    }

    private void SetLamp(bool lit)
    {
        if (_lampLit == lit) return;
        _lampLit = lit;
        _lamp.Background = lit ? Tok.C.LedLamp : Tok.C.LedLampOff;
        _lamp.BoxShadow = lit ? Tok.Sh.LedGlow : default;
    }

    // ---------------------------------------------------------------------
    // Transcribing sweep
    // ---------------------------------------------------------------------

    /// <summary>Width of the travelling hump, in bars.</summary>
    private const double ScanSpan = 6.0;

    private void UpdateScan()
    {
        if (_phase != Phase.Transcribing) { _scan.Stop(); return; }
        // One sweep takes two lamp blinks: slower than the recording trace,
        // so the bar visibly settles down.
        var period = Tok.M.LampBlink * 2;
        var t = Math.Max(0, (Now() - _scanStartedAt).TotalSeconds);
        _well.SetLevels(Hump(t % period / period));
    }

    /// <summary>A raised-cosine bump centred on <paramref name="progress"/>,
    /// entering and leaving off the ends of the scale so it never pops into
    /// existence mid-face. It peaks exactly at the 0 mark, so this calm phase
    /// can never flash red.</summary>
    internal static double[] Hump(double progress)
    {
        var count = Tok.L.HudBarCount;
        var centre = -ScanSpan + progress * (count - 1 + ScanSpan * 2);
        var levels = new double[count];
        for (var i = 0; i < count; i++)
        {
            var distance = Math.Abs(i - centre);
            if (distance < ScanSpan)
                levels[i] = (Math.Cos(distance / ScanSpan * Math.PI) + 1) / 2 * HudWell.OverloadPoint;
        }
        return levels;
    }

    /// <summary>
    /// The capture reports linear RMS ×4 (clipped at 1); the Mac's trace is
    /// RMS in dB over a 50 dB range. Converted here, not in the shared meter,
    /// because the deck's VU meter does its own dB mapping.
    /// </summary>
    internal static double ToMeterScale(float level01)
    {
        const double floorDb = -50;
        var rms = Math.Clamp(level01, 0f, 1f) / 4.0;
        var db = 20 * Math.Log10(Math.Max(rms, 1e-7));
        return Math.Clamp((db - floorDb) / -floorDb, 0, 1);
    }

    // ---------------------------------------------------------------------
    // Placement and platform styles
    // ---------------------------------------------------------------------

    /// <summary>Bottom-centre of the work area of the screen the user is on,
    /// with the body (not the shadow room) 32 DIP above the taskbar or dock.</summary>
    private void PlaceOnActiveScreen(double width, double margin)
    {
        var target = TargetScreen() ?? Screens.Primary ?? (Screens.All.Count > 0 ? Screens.All[0] : null);
        if (target is null) return;

        var wa = target.WorkingArea;
        var scale = target.Scaling;
        var wPx = (int)Math.Ceiling(width * scale);
        var bodyBottomPx = wa.Bottom - (int)Math.Round(Tok.L.HudBottomInset * scale);
        var topPx = bodyBottomPx - (int)Math.Ceiling((Tok.L.HudHeight + margin) * scale);
        Position = new PixelPoint(wa.X + (wa.Width - wPx) / 2, topPx);
    }

    /// <summary>The screen holding the foreground window's centre (Windows),
    /// else the one under the pointer.</summary>
    private Screen? TargetScreen()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                var fg = NativeMethods.GetForegroundWindow();
                // Skip tiny helper windows (menus, tooltips), as the Mac does.
                if (fg != IntPtr.Zero && NativeMethods.GetWindowRect(fg, out var r)
                    && r.Bottom - r.Top >= 40)
                {
                    var centre = new PixelPoint(r.Left + (r.Right - r.Left) / 2, r.Top + (r.Bottom - r.Top) / 2);
                    if (Screens.ScreenFromPoint(centre) is { } s) return s;
                }
                return NativeMethods.GetCursorPos(out var p)
                    ? Screens.ScreenFromPoint(new PixelPoint(p.X, p.Y))
                    : null;
            }
            // X11/XWayland: other clients' windows (and, under Wayland, the
            // focused app) are not visible to us, so the pointer decides.
            return X11Hud.QueryPointer() is { } pointer ? Screens.ScreenFromPoint(pointer) : null;
        }
        catch (Exception ex)
        {
            Log.Warn("hud", $"screen lookup failed: {ex.GetType().Name}");
            return null;
        }
    }

    /// <summary>
    /// Belt-and-braces NOACTIVATE enforcement: ShowActivated=false covers the
    /// show path; these ex-styles keep a click on the bar from activating it
    /// and keep it out of Alt-Tab for its whole time on screen.
    /// </summary>
    private void ApplyNonActivatingStyles()
    {
        if (!OperatingSystem.IsWindows())
        {
            // X11: utility type + ShowActivated=false, and no input region,
            // so a click goes to the window underneath and never focuses this.
            if (!_clickThrough && TryGetPlatformHandle() is { HandleDescriptor: "XID" } x)
                _clickThrough = X11Hud.MakeClickThrough(x.Handle);
            return;
        }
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
}

/// <summary>
/// The cream instrument face the trace is recessed into, and the trace:
/// 28 capsule bars, newest at the right, mirrored about the centre line. A
/// bar's tips turn red only where they cross into the overload band, the way
/// a real meter reddens a loud syllable instead of recolouring the trace.
/// </summary>
internal sealed class HudWell : Control
{
    /// <summary>Fraction of full scale where the red zone begins: the same "0"
    /// mark the deck's VU face turns red at.</summary>
    public const double OverloadPoint = 0.66;

    private const int Count = Tok.L.HudBarCount;
    private const double BarWidth = Tok.L.HudBarWidth;
    private const double BarGap = Tok.S.S2;
    private const double WaveHeight = Tok.L.HudWaveHeight;
    private const double TraceWidth = Count * BarWidth + (Count - 1) * BarGap;
    /// <summary>Height of one overload band, in from the top and the bottom.</summary>
    private const double Band = WaveHeight / 2 * (1 - OverloadPoint);

    /// <summary>SwiftUI's .easeOut, which the Mac animates each new trace with
    /// over Tok.M.Press.</summary>
    private static readonly SplineEasing EaseOut = new(0, 0, 0.58, 1);

    /// <summary>
    /// How often a new bar enters. The Mac pushes one per audio buffer and
    /// eases it in over 70 ms, which only reads as intended when buffers come
    /// further apart than that; macOS input taps commonly hand over about
    /// 100 ms at a time whatever size is asked for. (Inferred, not measured.)
    /// The capture here reports every ~33 ms, so three reports make a bar
    /// (their RMS combined, as one longer buffer would be) and the reports in
    /// between drive the ease. The trace then scrolls at the Mac's pace and
    /// still repaints no more often than levels arrive.
    /// </summary>
    internal const double BarInterval = 0.1;

    private readonly double[] _target = new double[Count];
    private readonly double[] _shown = new double[Count];
    private readonly double[] _from = new double[Count];
    private DateTimeOffset _barAt;     // when the newest bar landed (sets the cadence)
    private DateTimeOffset _easeFrom;  // when its ease is taken to have begun
    private DateTimeOffset _lastReport;
    private double _power;
    private int _samples;

    private IBrush _face = Brushes.Transparent, _sheen = Brushes.Transparent;
    private IBrush _ink = Brushes.Black, _danger = Brushes.Red;
    private IPen _bezel = new Pen(Brushes.Transparent), _emboss = new Pen(Brushes.Transparent);

    public void ResolveBrushes()
    {
        _face = Tok.Grad.Meter;
        _sheen = Tok.Grad.MeterSheen;
        _ink = Tok.C.MeterInk;
        _danger = Tok.C.MeterDanger;
        _bezel = new Pen(Tok.C.MeterBezel, Tok.W.Hairline);
        _emboss = new Pen(Tok.Grad.EmbossInset, Tok.W.Hairline);
        InvalidateVisual();
    }

    public void Reset(DateTimeOffset now)
    {
        Array.Clear(_target);
        Array.Clear(_shown);
        Array.Clear(_from);
        _barAt = _easeFrom = _lastReport = now;
        _power = 0;
        _samples = 0;
        InvalidateVisual();
    }

    /// <summary>
    /// Takes one capture level (linear, 0..1). Once a bar's worth has come in,
    /// shifts that bar in at the right; every bar slot then eases from what it
    /// showed to its new value along the Mac's 70 ms ease-out. The ease is
    /// taken to have started at the previous report, so the report that lands
    /// a bar already moves it (fully, if reports are 70 ms or more apart) and
    /// the trace never waits on a report that may not come.
    /// </summary>
    public void Push(float level, DateTimeOffset now)
    {
        _power += (double)level * level;
        _samples++;
        if ((now - _barAt).TotalSeconds >= BarInterval - 0.005)
        {
            Array.Copy(_shown, _from, Count);
            Array.Copy(_target, 1, _target, 0, Count - 1);
            _target[Count - 1] = HudWindow.ToMeterScale((float)Math.Sqrt(_power / _samples));
            _power = 0;
            _samples = 0;
            _barAt = now;
            _easeFrom = _lastReport;
        }
        _lastReport = now;

        var k = EaseOut.Ease(Math.Clamp((now - _easeFrom).TotalSeconds / Tok.M.Press, 0, 1));
        var changed = false;
        for (var i = 0; i < Count; i++)
        {
            var v = _from[i] + (_target[i] - _from[i]) * k;
            if (Math.Abs(v - _shown[i]) < 1e-4) continue;
            _shown[i] = v;
            changed = true;
        }
        if (changed) InvalidateVisual();
    }

    /// <summary>The bar heights as drawn (0..1), oldest first.</summary>
    internal IReadOnlyList<double> Shown => _shown;

    /// <summary>Shows these levels as they are (the transcribing sweep).</summary>
    public void SetLevels(double[] levels)
    {
        for (var i = 0; i < Count; i++) _target[i] = _shown[i] = levels[i];
        InvalidateVisual();
    }

    protected override Size MeasureOverride(Size availableSize) =>
        // The trace is inset 8 from the glass at each side: run flush to the
        // bezel and it reads as clipped.
        new(TraceWidth + Tok.S.S8 * 2, WaveHeight + Tok.S.S8);

    public override void Render(DrawingContext context)
    {
        var rect = new Rect(Bounds.Size);
        var r = Tok.R.Panel;

        using (context.PushClip(new RoundedRect(rect, r)))
        {
            context.FillRectangle(_face, rect);
            // Sheen across the top of the glass, as on the deck's VU meter.
            context.FillRectangle(_sheen, new Rect(0, 0, rect.Width, Tok.S.S8));
        }

        var left = Math.Round((rect.Width - TraceWidth) / 2 * 2) / 2;
        var top = (rect.Height - WaveHeight) / 2;
        var mid = top + WaveHeight / 2;
        var anyHot = false;
        for (var i = 0; i < Count; i++)
        {
            context.FillRectangle(_ink, Bar(i, left, mid), (float)(BarWidth / 2));
            anyHot |= _shown[i] > OverloadPoint + 1e-6;
        }
        if (anyHot)
        {
            DrawHot(context, new Rect(0, top, rect.Width, Band), left, mid);
            DrawHot(context, new Rect(0, top + WaveHeight - Band, rect.Width, Band), left, mid);
        }

        // Bezel hairline, then the inset emboss drawn over it.
        var edge = rect.Deflate(Tok.W.Hairline / 2);
        context.DrawRectangle(null, _bezel, edge, r - 0.5, r - 0.5);
        context.DrawRectangle(null, _emboss, edge, r - 0.5, r - 0.5);
    }

    private void DrawHot(DrawingContext context, Rect band, double left, double mid)
    {
        using (context.PushClip(band))
        {
            for (var i = 0; i < Count; i++)
                if (_shown[i] > OverloadPoint + 1e-6)
                    context.FillRectangle(_danger, Bar(i, left, mid), (float)(BarWidth / 2));
        }
    }

    /// <summary>One capsule. A silent sample collapses to a dot of the bar's
    /// own width, which keeps the baseline continuous instead of blank.</summary>
    private Rect Bar(int i, double left, double mid)
    {
        var h = Math.Max(BarWidth, _shown[i] * WaveHeight);
        return new Rect(left + i * (BarWidth + BarGap), mid - h / 2, BarWidth, h);
    }
}

/// <summary>
/// The four-digit MM:SS seven-segment readout, drawn as segments so the unlit
/// ones stay faintly visible: the ghost eights are most of what makes it read
/// as an LED. The Mac's own segment outlines, in a 20 × 34 digit box, scaled
/// to the bar's 18 pt wave height. (The deck's larger counter is a separate
/// control and is left alone.)
/// </summary>
internal sealed class HudClock : Control
{
    private const double UnitHeight = 40;
    private const double UnitWidth = 102; // 4 digits × 20 + 3 gaps × 4 + colon 10

    /// <summary>Which segments each digit lights: a top, b upper-right,
    /// c lower-right, d bottom, e lower-left, f upper-left, g middle.</summary>
    private static readonly string[] Lit =
    {
        "abcdef", "bc", "abged", "abgcd", "fgbc", "afgcd", "afgedc", "abc", "abcdefg", "afgbcd",
    };

    private static readonly (char Name, Geometry Shape)[] Segments =
    {
        ('a', Poly((3, 1), (17, 1), (14, 4), (6, 4))),
        ('d', Poly((3, 33), (17, 33), (14, 30), (6, 30))),
        ('g', Poly((3, 17), (6, 15), (14, 15), (17, 17), (14, 19), (6, 19))),
        ('f', Poly((1, 3), (4, 6), (4, 14), (1, 16))),
        ('b', Poly((19, 3), (16, 6), (16, 14), (19, 16))),
        ('e', Poly((1, 18), (4, 20), (4, 28), (1, 31))),
        ('c', Poly((19, 18), (16, 20), (16, 28), (19, 31))),
    };

    private static readonly Geometry Dot = new EllipseGeometry(new Rect(0, 0, 4, 4));

    private IBrush _on = Brushes.Red, _off = Brushes.Transparent;
    private int _seconds;

    public int Seconds
    {
        get => _seconds;
        set
        {
            if (_seconds == value) return;
            _seconds = value;
            InvalidateVisual();
        }
    }

    public void ResolveBrushes()
    {
        _on = Tok.C.LedOn;
        _off = Tok.C.LedOff;
        InvalidateVisual();
    }

    protected override Size MeasureOverride(Size availableSize) =>
        new(Tok.L.HudWaveHeight * UnitWidth / UnitHeight, Tok.L.HudWaveHeight);

    public override void Render(DrawingContext context)
    {
        var total = Math.Max(0, _seconds);
        var digits = new[] { total / 600 % 10, total / 60 % 10, total % 60 / 10, total % 10 };

        var size = Bounds.Size;
        var scale = size.Height / UnitHeight;
        var x = (size.Width - UnitWidth * scale) / 2;
        var y = (size.Height - 34 * scale) / 2;

        for (var index = 0; index < digits.Length; index++)
        {
            var lit = Lit[digits[index]];
            using (context.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(x, y)))
            {
                foreach (var (name, shape) in Segments)
                    context.DrawGeometry(lit.Contains(name) ? _on : _off, null, shape);
            }
            x += (20 + 4) * scale;
            if (index == 1)
            {
                // The colon: two dots centred in its 10-unit cell.
                foreach (var offset in new[] { 12.0, 24.0 })
                {
                    var at = Matrix.CreateScale(scale, scale)
                             * Matrix.CreateTranslation(x + 3 * scale, y + offset * scale);
                    using (context.PushTransform(at))
                        context.DrawGeometry(_on, null, Dot);
                }
                x += 10 * scale;
            }
        }
    }

    private static Geometry Poly(params (double X, double Y)[] points)
    {
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(new Point(points[0].X, points[0].Y), true);
            foreach (var (px, py) in points.Skip(1)) ctx.LineTo(new Point(px, py));
            ctx.EndFigure(true);
        }
        return g;
    }
}

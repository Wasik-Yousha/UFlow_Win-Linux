using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using UFlow.Core;
using UFlow.UI.Hud;

namespace UFlow.UI.Deck;

/// <summary>
/// The hardware deck: the chassis strip across the top of the window, with the
/// nameplate, TRANSPORT keys, LEVEL meter, COUNTER, and the mic plate.
/// </summary>
public sealed class DeckView : Border
{
    private readonly TransportButton _record = new(TransportButton.Kind.Record, "Record");
    private readonly TransportButton _stop = new(TransportButton.Kind.Stop, "Stop");
    private readonly VuMeter _meter = new();
    private readonly SevenSegmentClock _counter = new() { Text = "00:00" };
    private readonly Ellipse _recLamp;
    private readonly Ellipse _micLamp;
    private readonly DispatcherTimer _tick;

    private DateTimeOffset? _startedAt;
    private DictationPhase _phase = DictationPhase.Idle;
    private bool _blinkOn;

    /// <summary>RECORD / STOP pressed. The window decides what that means.</summary>
    public event Action? ToggleRequested;

    public DeckView()
    {
        Height = Tok.L.DeckHeight;
        Background = Tok.Grad.Chassis;
        CornerRadius = new CornerRadius(Tok.R.Deck);
        BorderThickness = new Thickness(Tok.W.Hairline);
        BorderBrush = Tok.C.ChassisEdgeHi;
        Padding = new Thickness(Tok.S.S12);

        _recLamp = new Ellipse { Width = 7, Height = 7, Fill = Tok.C.LedLampOff };
        _micLamp = new Ellipse { Width = 7, Height = 7, Fill = Tok.C.MicIdle };

        _record.Click += (_, _) => ToggleRequested?.Invoke();
        _stop.Click += (_, _) => ToggleRequested?.Invoke();

        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,1.35*,*,Auto"),
            ColumnSpacing = Tok.S.S8,
        };
        Add(grid, NamePlate(), 0);
        Add(grid, Module("Transport", Transport()), 1);
        Add(grid, Module("Level", _meter), 2);
        Add(grid, Module("Counter", Counter()), 3);
        Add(grid, MicPlate(), 4);
        Child = grid;

        _tick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        _tick.Tick += (_, _) => Tick();
        _tick.Start();

        SetPhase(DictationPhase.Idle, null);
    }

    private static void Add(Grid g, Control c, int column)
    {
        Grid.SetColumn(c, column);
        g.Children.Add(c);
    }

    /// <summary>A recessed module with its silkscreened label across the top.</summary>
    private static Control Module(string label, Control content) => new Border
    {
        Background = Tok.C.PanelFace,
        CornerRadius = new CornerRadius(Tok.R.Panel),
        BorderThickness = new Thickness(Tok.W.Hairline),
        BorderBrush = Tok.C.PanelRule,
        Padding = new Thickness(Tok.S.S12, Tok.S.S8),
        Child = new DockPanel
        {
            Children =
            {
                Dock(Centered(Tok.Text(label, Tok.T.Hardware, Tok.C.TextSecondary)),
                    Avalonia.Controls.Dock.Top),
                content,
            },
        },
    };

    private static Control Dock(Control c, Dock side)
    {
        DockPanel.SetDock(c, side);
        return c;
    }

    private static Control Centered(Control c)
    {
        c.HorizontalAlignment = HorizontalAlignment.Center;
        return c;
    }

    private Control Transport() => new StackPanel
    {
        Orientation = Orientation.Horizontal,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        Spacing = Tok.S.S8,
        Children =
        {
            new StackPanel
            {
                Spacing = Tok.S.S6,
                Children =
                {
                    _record,
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = Tok.S.S4,
                        VerticalAlignment = VerticalAlignment.Center,
                        Children = { _recLamp, Tok.Text("Rec", Tok.T.HardwareSm, Tok.C.TextSecondary) },
                    },
                },
            },
            _stop,
        },
    };

    private Control Counter() => new StackPanel
    {
        VerticalAlignment = VerticalAlignment.Center,
        Spacing = Tok.S.S4,
        Children =
        {
            // The LED window is black plastic with the digits behind it.
            new Border
            {
                Background = Tok.C.LedWindow,
                CornerRadius = new CornerRadius(Tok.R.Panel),
                Padding = new Thickness(Tok.S.S12, Tok.S.S6),
                HorizontalAlignment = HorizontalAlignment.Center,
                Child = _counter,
            },
            new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("*,*"),
                Children =
                {
                    Centered(Tok.Text("Min", Tok.T.HardwareSm, Tok.C.TextSecondary)),
                    ColumnAt(Centered(Tok.Text("Sec", Tok.T.HardwareSm, Tok.C.TextSecondary)), 1),
                },
            },
        },
    };

    private static Control ColumnAt(Control c, int column)
    {
        Grid.SetColumn(c, column);
        return c;
    }

    private Control NamePlate() => new StackPanel
    {
        Width = 120,
        Spacing = Tok.S.S8,
        Children =
        {
            // The badge: dark metal with the wordmark stamped on it.
            new Border
            {
                Height = Tok.L.NamePlateHeight,
                Background = Tok.C.LedWindow,
                CornerRadius = new CornerRadius(Tok.R.Panel),
                Padding = new Thickness(Tok.S.S12, 0),
                HorizontalAlignment = HorizontalAlignment.Left,
                Child = new TextBlock
                {
                    Text = "UFlow",
                    FontSize = 13,
                    FontWeight = FontWeight.SemiBold,
                    Foreground = Tok.C.TextOnAccent,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            },
            Tok.Text("UF-715S", Tok.T.Plate, Tok.C.TextSecondary),
            Tok.Text("On-Device", Tok.T.Plate, Tok.C.TextSecondary),
            Tok.Text("Speech Transcriber", Tok.T.Plate, Tok.C.TextSecondary),
        },
    };

    private Control MicPlate() => new StackPanel
    {
        Width = 108,
        Spacing = Tok.S.S8,
        Children =
        {
            new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = Tok.S.S4,
                Children = { Tok.Text("Mic", Tok.T.HardwareSm, Tok.C.TextSecondary), _micLamp },
            },
            // The logo plate. A drawn mark rather than a bitmap keeps the
            // single-file exe free of image assets.
            new Border
            {
                Width = Tok.L.LogoMarkSize,
                Height = Tok.L.LogoMarkSize,
                CornerRadius = new CornerRadius(Tok.R.Control),
                Background = new SolidColorBrush(Tok.Brand.Cream),
                Child = new Panel
                {
                    Children =
                    {
                        new Ellipse
                        {
                            Width = 44, Height = 44,
                            Fill = new SolidColorBrush(Tok.Brand.Teal),
                            HorizontalAlignment = HorizontalAlignment.Center,
                            VerticalAlignment = VerticalAlignment.Center,
                        },
                        new Ellipse
                        {
                            Width = 18, Height = 18,
                            Fill = new SolidColorBrush(Tok.Brand.Amber),
                            HorizontalAlignment = HorizontalAlignment.Right,
                            VerticalAlignment = VerticalAlignment.Bottom,
                            Margin = new Thickness(0, 0, 12, 12),
                        },
                    },
                },
            },
        },
    };

    // ---------------------------------------------------------------------

    /// <summary>Drives the deck from the session's phase.</summary>
    public void SetPhase(DictationPhase phase, DateTimeOffset? startedAt)
    {
        _phase = phase;
        _startedAt = startedAt;

        var recording = phase == DictationPhase.Recording;
        _record.SetEnabled(phase != DictationPhase.Transcribing);
        _record.SetActive(recording);
        _stop.SetEnabled(recording);
        _micLamp.Fill = recording ? Tok.C.MicLive : Tok.C.MicIdle;

        if (!recording)
        {
            _recLamp.Fill = phase == DictationPhase.Transcribing ? Tok.C.Corrected : Tok.C.LedLampOff;
            _meter.Rest();
            if (phase == DictationPhase.Idle) _counter.Text = "00:00";
        }
    }

    public void PushLevel(float level) => _meter.PushLevel(level);

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _tick.Stop();
        base.OnDetachedFromVisualTree(e);
    }

    private void Tick()
    {
        if (_phase == DictationPhase.Recording)
        {
            // Lamp blinks on a 1.1s period.
            _blinkOn = (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
                % (long)(Tok.M.LampBlink * 1000)) < (long)(Tok.M.LampBlink * 500);
            _recLamp.Fill = _blinkOn ? Tok.C.LedLamp : Tok.C.LedLampOff;

            if (_startedAt is { } t)
            {
                var elapsed = DateTimeOffset.UtcNow - t;
                _counter.Text = $"{(int)elapsed.TotalMinutes:00}:{elapsed.Seconds:00}";
            }
        }
    }
}

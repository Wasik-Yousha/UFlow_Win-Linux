using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using UFlow.Core;
using UFlow.Platform;

namespace UFlow.UI.Deck;

/// <summary>
/// The hardware deck: the chassis strip across the top of the window, with the
/// nameplate, TRANSPORT keys, LEVEL meter, COUNTER, and the mic/logo plate.
///
/// Column widths follow the Mac's proportions (the meter is the widest
/// instrument, the brand plate the narrowest), with floors under the plates
/// and keys so nothing clips at the minimum window width; the LEVEL meter is
/// what gives way.
/// </summary>
public sealed class DeckView : Border
{
    private readonly TransportButton _record = new(TransportButton.Kind.Record, "Record");
    private readonly TransportButton _stop = new(TransportButton.Kind.Stop, "Stop");
    private readonly VuMeter _meter = new();
    private readonly LedCounter _counter = new() { Text = "00:00" };
    private readonly Border _recLamp;
    private readonly TextBlock _recLabel;
    private readonly Border _micLamp;
    private readonly DispatcherTimer _tick;

    private DateTimeOffset? _startedAt;
    private DictationPhase _phase = DictationPhase.Idle;
    private bool _blinkOn;

    /// <summary>RECORD / STOP pressed. The window decides what that means.</summary>
    public event Action? ToggleRequested;

    public DeckView()
    {
        Height = Tok.L.DeckHeight + Tok.S.S12 * 2;
        Background = Tok.Grad.Chassis;
        CornerRadius = new CornerRadius(Tok.R.Deck);
        BorderThickness = new Thickness(Tok.W.Hairline);
        BorderBrush = Tok.Grad.Emboss;
        BoxShadow = Tok.Sh.Deck;
        Padding = new Thickness(Tok.S.S12);

        _recLamp = DeckParts.Lamp(false, 9);
        _recLabel = Tok.Text("Rec", Tok.T.HardwareSm, Tok.C.TextSecondary);
        _recLabel.VerticalAlignment = VerticalAlignment.Center;
        _micLamp = new Border
        {
            Width = 8,
            Height = 8,
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(Tok.W.Hairline),
            BorderBrush = Tok.Grad.EmbossInset,
            Background = Tok.C.MicIdle,
            HorizontalAlignment = HorizontalAlignment.Center,
        };

        _record.Name = "deck-record";
        _stop.Name = "deck-stop";
        _record.Click += (_, _) => ToggleRequested?.Invoke();
        _stop.Click += (_, _) => ToggleRequested?.Invoke();
        ToolTip.SetTip(_record, "Start recording");
        ToolTip.SetTip(_stop, "Stop and transcribe");

        var grid = new Grid { ColumnSpacing = Tok.S.S8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition(0.11, GridUnitType.Star) { MinWidth = 102 });
        grid.ColumnDefinitions.Add(new ColumnDefinition(0.235, GridUnitType.Star) { MinWidth = TransportWidth });
        grid.ColumnDefinitions.Add(new ColumnDefinition(0.315, GridUnitType.Star));
        grid.ColumnDefinitions.Add(new ColumnDefinition(0.175, GridUnitType.Star) { MinWidth = 140 });
        grid.ColumnDefinitions.Add(new ColumnDefinition(0.165, GridUnitType.Star) { MinWidth = 124 });
        Add(grid, BrandPlate(), 0);
        Add(grid, Named(Module("Transport", Transport()), "module-transport"), 1);
        Add(grid, Module("Level", _meter, fill: true), 2);
        Add(grid, Module("Counter", Counter()), 3);
        Add(grid, MicPlate(), 4);
        Child = grid;

        _tick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        _tick.Tick += (_, _) => Tick();
        _tick.Start();

        SetPhase(DictationPhase.Idle, null);
    }

    /// <summary>The narrowest TRANSPORT can be: both keys, the record bezel,
    /// and the module's own padding.</summary>
    private const double TransportWidth =
        TransportButton.RecordWidth + TransportButton.BezelOutset * 2 + KeyGap
        + TransportButton.StopWidth + Tok.S.S12 * 2 + 2;

    /// <summary>12 between the key faces, less the bezel standing out of RECORD.</summary>
    private const double KeyGap = Tok.S.S12 - TransportButton.BezelOutset;

    private static Control Named(Control c, string name)
    {
        c.Name = name;
        return c;
    }

    private static void Add(Grid g, Control c, int column)
    {
        Grid.SetColumn(c, column);
        g.Children.Add(c);
    }

    /// <summary>One recessed panel on the chassis: a silkscreened label over
    /// an instrument. Fixed-size content sits centred with its label; a
    /// <paramref name="fill"/> instrument takes all the height below it.</summary>
    private static Control Module(string label, Control content, bool fill = false)
    {
        var silk = DeckParts.SilkLabel(label);
        Control body;
        if (fill)
        {
            silk.Margin = new Thickness(0, 0, 0, Tok.S.S8);
            DockPanel.SetDock(silk, Dock.Top);
            body = new DockPanel { Children = { silk, content } };
        }
        else
        {
            body = new StackPanel
            {
                Spacing = Tok.S.S8,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { silk, content },
            };
        }
        return new Border
        {
            Background = Tok.C.PanelFace,
            CornerRadius = new CornerRadius(Tok.R.Panel),
            BorderThickness = new Thickness(Tok.W.Hairline),
            BorderBrush = Tok.Grad.Emboss,
            Padding = new Thickness(Tok.S.S12, Tok.S.S8, Tok.S.S12, Tok.S.S12),
            Child = body,
        };
    }

    private Control Transport()
    {
        _record.VerticalAlignment = VerticalAlignment.Center;
        _stop.VerticalAlignment = VerticalAlignment.Center;
        return new StackPanel
        {
            Spacing = Tok.S.S8,
            HorizontalAlignment = HorizontalAlignment.Center,
            Children =
            {
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = KeyGap,
                    Children = { _record, _stop },
                },
                // The lamp under the keys: blinks while recording.
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = Tok.S.S6,
                    Margin = new Thickness(TransportButton.BezelOutset + Tok.S.S4, 0, 0, 0),
                    Children = { _recLamp, _recLabel },
                },
            },
        };
    }

    private Control Counter()
    {
        var scale = new DockPanel { Margin = new Thickness(Tok.S.S20, 0) };
        var min = Tok.Text("Min", Tok.T.HardwareSm, Tok.C.TextSecondary);
        var sec = Tok.Text("Sec", Tok.T.HardwareSm, Tok.C.TextSecondary);
        DockPanel.SetDock(min, Dock.Left);
        DockPanel.SetDock(sec, Dock.Right);
        sec.HorizontalAlignment = HorizontalAlignment.Right;
        scale.Children.Add(min);
        scale.Children.Add(sec);

        return new StackPanel
        {
            Spacing = Tok.S.S6,
            Children =
            {
                // The LED window is black plastic with the digits behind it.
                new Border
                {
                    Height = Tok.T.LedDigitHeight + Tok.S.S16,
                    Background = Tok.C.LedWindow,
                    CornerRadius = new CornerRadius(Tok.R.Panel),
                    BorderThickness = new Thickness(Tok.W.Hairline),
                    BorderBrush = Tok.Grad.EmbossInset,
                    Padding = new Thickness(Tok.S.S2),
                    Child = _counter,
                },
                scale,
            },
        };
    }

    /// <summary>Where a cassette deck puts the manufacturer's badge and model number.</summary>
    private static Control BrandPlate()
    {
        var badge = new Image
        {
            Source = Tok.NamePlate,
            Stretch = Stretch.Uniform,
            Height = Tok.L.NamePlateHeight,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            // The badge carries its own margin: pull it out to the edge.
            RenderTransform = new TranslateTransform(Tok.L.NamePlateNudge, 0),
        };
        Avalonia.Automation.AutomationProperties.SetName(badge, "UFlow");
        RenderOptions.SetBitmapInterpolationMode(badge, Avalonia.Media.Imaging.BitmapInterpolationMode.HighQuality);

        return new StackPanel
        {
            Spacing = Tok.S.S8,
            Margin = new Thickness(Tok.S.S4, Tok.S.S8, 0, 0),
            Children =
            {
                badge,
                new StackPanel
                {
                    Spacing = Tok.S.S4,
                    Children =
                    {
                        // The model number is the running version, so the plate
                        // always says which release this is.
                        Fit(Tok.Text($"UF-{Updater.CurrentVersion}", Tok.T.Hardware, Tok.C.TextSecondary)),
                        Fit(Tok.Text("On-device", Tok.T.Plate, Tok.C.TextTertiary)),
                        Fit(Tok.Text("Speech transcriber", Tok.T.Plate, Tok.C.TextTertiary)),
                    },
                },
            },
        };
    }

    /// <summary>A plate line that shrinks rather than clips where the system's
    /// condensed face runs wider than the Mac's.</summary>
    private static Control Fit(Control line) => new Viewbox
    {
        Stretch = Stretch.Uniform,
        StretchDirection = StretchDirection.DownOnly,
        HorizontalAlignment = HorizontalAlignment.Left,
        Child = line,
    };

    /// <summary>The MIC hole with its moulded vent slots, and the logo badge.</summary>
    private Control MicPlate()
    {
        var mic = Tok.Text("Mic", Tok.T.HardwareSm, Tok.C.TextSecondary);
        mic.HorizontalAlignment = HorizontalAlignment.Center;
        var vents = new StackPanel { Spacing = 3, Margin = new Thickness(0, Tok.S.S4, 0, 0) };
        for (var i = 0; i < 6; i++)
            vents.Children.Add(new Border
            {
                Width = 30,
                Height = 3,
                CornerRadius = new CornerRadius(1.5),
                Background = Tok.C.PanelWell,
            });

        var micColumn = new StackPanel
        {
            Spacing = Tok.S.S6,
            Margin = new Thickness(0, Tok.S.S8, 0, 0),
            Children = { mic, _micLamp, vents },
        };

        var logoImage = new Image { Source = Tok.LogoMark, Stretch = Stretch.UniformToFill };
        RenderOptions.SetBitmapInterpolationMode(logoImage, Avalonia.Media.Imaging.BitmapInterpolationMode.HighQuality);
        var logo = new Border
        {
            Width = Tok.L.LogoMarkSize,
            Height = Tok.L.LogoMarkSize,
            CornerRadius = new CornerRadius(Tok.R.Deck),
            ClipToBounds = true,
            Margin = new Thickness(0, Tok.S.S8, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Child = logoImage,
        };
        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            ColumnSpacing = Tok.S.S12,
        };
        grid.Children.Add(micColumn);
        Add(grid, logo, 1);
        return grid;
    }

    // ---------------------------------------------------------------------

    /// <summary>Drives the deck from the session's phase.</summary>
    public void SetPhase(DictationPhase phase, DateTimeOffset? startedAt)
    {
        _phase = phase;
        _startedAt = startedAt;

        var recording = phase == DictationPhase.Recording;
        _record.SetEnabled(!recording && phase != DictationPhase.Transcribing);
        _record.SetActive(recording);
        _stop.SetEnabled(recording);
        _micLamp.Background = recording ? Tok.C.MicLive : Tok.C.MicIdle;
        _micLamp.BoxShadow = recording ? MicGlow : default;
        _recLabel.Foreground = recording ? Tok.C.Accent : Tok.C.TextSecondary;

        if (!recording)
        {
            DeckParts.SetLamp(_recLamp, false);
            if (phase == DictationPhase.Transcribing) _recLamp.Background = Tok.C.Corrected;
            _meter.Rest();
            if (phase == DictationPhase.Idle) _counter.Text = "00:00";
        }
    }

    private static BoxShadows MicGlow
    {
        get
        {
            var c = ((ISolidColorBrush)Tok.C.MicLive).Color;
            return new BoxShadows(new BoxShadow
            {
                Blur = Tok.Sh.LedGlowRadius,
                Color = Color.FromArgb((byte)(Tok.Sh.LedGlowOpacity * 255), c.R, c.G, c.B),
            });
        }
    }

    public void PushLevel(float level) => _meter.PushLevel(level);

    /// <summary>The deck mid-recording, frozen: lamp lit, needle at
    /// <paramref name="level"/>, counter at <paramref name="elapsed"/>. For
    /// still images (the Mac's snapshot preview); the live deck runs on
    /// <see cref="SetPhase"/> and <see cref="PushLevel"/>.</summary>
    public void ShowPreview(float level, TimeSpan elapsed)
    {
        SetPhase(DictationPhase.Recording, DateTimeOffset.UtcNow - elapsed);
        _tick.Stop();
        DeckParts.SetLamp(_recLamp, true);
        _counter.Text = $"{(int)elapsed.TotalMinutes % 100:00}:{elapsed.Seconds:00}";
        _meter.Snap(level);
    }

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
            DeckParts.SetLamp(_recLamp, _blinkOn);

            if (_startedAt is { } t)
            {
                var elapsed = DateTimeOffset.UtcNow - t;
                _counter.Text = $"{(int)elapsed.TotalMinutes % 100:00}:{elapsed.Seconds:00}";
            }
        }
    }
}

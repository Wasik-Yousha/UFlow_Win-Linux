using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Shapes;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using UFlow.Core.Audio;

namespace UFlow.UI.Deck;

/// <summary>
/// A button with no Fluent chrome at all: no hover fill, no pressed tint, no
/// focus border. Its look is entirely its content, built from <see cref="Tok"/>,
/// so it reads as a key on the deck rather than a desktop form control.
/// Clicks play the deck's tab-switch click (Settings → Sounds permitting).
/// </summary>
public class DeckButton : Button
{
    private static readonly FuncControlTemplate<DeckButton> Plain = new((b, _) => new ContentPresenter
    {
        // The standard part name, so the content joins the logical tree; the
        // Fluent styles that target it select on Button, which this is not.
        Name = "PART_ContentPresenter",
        Background = Brushes.Transparent,
        [~ContentPresenter.ContentProperty] = b[~ContentProperty],
    });

    public DeckButton()
    {
        Template = Plain;
        Background = Brushes.Transparent;
        BorderThickness = new Thickness(0);
        Padding = new Thickness(0);
        Cursor = new Cursor(StandardCursorType.Hand);
        // Out of the focus loop, like the Mac's plain buttons. On Linux the
        // keys of a shortcut also reach this window (they can't be swallowed),
        // and Space or Enter would press whichever deck key had focus.
        Focusable = false;
        PointerEntered += (_, _) => HoverChanged?.Invoke(true);
        PointerExited += (_, _) => HoverChanged?.Invoke(false);
    }

    /// <summary>Pointer entered (true) or left (false): restyle for hover.</summary>
    public event Action<bool>? HoverChanged;

    /// <summary>The click sound, or null for silence.</summary>
    public Sfx? Sound { get; set; } = Sfx.TabSwitch;

    protected override void OnClick()
    {
        if (Sound is { } s) Sounds.Play(s);
        base.OnClick();
    }
}

/// <summary>Small drawn pieces shared by the tab strip and the Settings page.</summary>
public static class DeckParts
{
    /// <summary>An LED indicator lamp, glowing when lit.</summary>
    public static Border Lamp(bool lit, double size = 8) => new()
    {
        Width = size,
        Height = size,
        CornerRadius = new CornerRadius(size / 2),
        Background = lit ? Tok.C.LedLamp : Tok.C.LedLampOff,
        BoxShadow = lit ? Tok.Sh.LedGlow : default,
        VerticalAlignment = VerticalAlignment.Center,
    };

    public static void SetLamp(Border lamp, bool lit)
    {
        lamp.Background = lit ? Tok.C.LedLamp : Tok.C.LedLampOff;
        lamp.BoxShadow = lit ? Tok.Sh.LedGlow : default;
    }

    /// <summary>
    /// A silkscreened module label with a hairline running out to each side,
    /// the way a deck prints "TRANSPORT" across the top of a section.
    /// </summary>
    public static Control SilkLabel(string text)
    {
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,*"), ColumnSpacing = Tok.S.S8 };
        g.Children.Add(Rule());
        var label = Tok.Text(text, Tok.T.Hardware, Tok.C.TextSecondary);
        Grid.SetColumn(label, 1);
        g.Children.Add(label);
        var right = Rule();
        Grid.SetColumn(right, 2);
        g.Children.Add(right);
        return g;

        static Control Rule() => new Rectangle
        {
            Height = Tok.W.MeterTick,
            Fill = Tok.C.PanelRule,
            VerticalAlignment = VerticalAlignment.Center,
        };
    }

    /// <summary>A gear, drawn so it needs no icon font: eight teeth round a hole.</summary>
    public static Geometry Gear(double size)
    {
        const int teeth = 8;
        var c = size / 2;
        var outer = size / 2;
        var root = outer * 0.74;
        var hole = outer * 0.32;
        var step = Math.PI * 2 / teeth;
        var points = new List<Point>();
        for (var i = 0; i < teeth; i++)
        {
            var a = i * step - Math.PI / 2;
            Point P(double r, double angle) => new(c + r * Math.Cos(angle), c + r * Math.Sin(angle));
            points.Add(P(root, a - step * 0.36));
            points.Add(P(outer, a - step * 0.2));
            points.Add(P(outer, a + step * 0.2));
            points.Add(P(root, a + step * 0.36));
        }
        var body = new PathGeometry
        {
            Figures = new PathFigures
            {
                new PathFigure
                {
                    StartPoint = points[0],
                    IsClosed = true,
                    IsFilled = true,
                    Segments = new PathSegments { new PolyLineSegment(points.Skip(1)) },
                },
            },
        };
        return new GeometryGroup
        {
            FillRule = FillRule.EvenOdd,
            Children = { body, new EllipseGeometry(new Rect(c - hole, c - hole, hole * 2, hole * 2)) },
        };
    }

    /// <summary>The small waveform mark beside the wordmark.</summary>
    public static Control Waveform(IBrush brush)
    {
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 1.6,
            VerticalAlignment = VerticalAlignment.Center,
        };
        foreach (var h in new[] { 4.0, 8, 13, 9, 11, 6, 3 })
            row.Children.Add(new Rectangle
            {
                Width = 1.6, Height = h, RadiusX = 0.8, RadiusY = 0.8,
                Fill = brush, VerticalAlignment = VerticalAlignment.Center,
            });
        return row;
    }

    /// <summary>The up/down chevron on a menu readout.</summary>
    public static Control MenuChevron() => new Avalonia.Controls.Shapes.Path
    {
        Data = Geometry.Parse("M0.5,4.5 L3.5,1.5 L6.5,4.5 M0.5,8.5 L3.5,11.5 L6.5,8.5"),
        Stroke = Tok.C.TextTertiary,
        StrokeThickness = Tok.W.Medium,
        StrokeLineCap = PenLineCap.Round,
        StrokeJoin = PenLineJoin.Round,
        Width = 7,
        Height = 13,
        VerticalAlignment = VerticalAlignment.Center,
    };

    /// <summary>The disclosure chevron of an expander, pointing down when open.</summary>
    public static Control Disclosure(bool open, IBrush brush) => new Avalonia.Controls.Shapes.Path
    {
        Data = Geometry.Parse("M1,1 L5,5 L1,9"),
        Stroke = brush,
        StrokeThickness = Tok.W.Bezel,
        StrokeLineCap = PenLineCap.Round,
        StrokeJoin = PenLineJoin.Round,
        Width = 6,
        Height = 10,
        VerticalAlignment = VerticalAlignment.Center,
        RenderTransform = open ? new RotateTransform(90) : null,
    };
}

using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace UFlow.UI.Deck;

/// <summary>
/// The deck's four-digit seven-segment COUNTER, drawn with the Mac's bevelled
/// segment outlines. The unlit segments stay faintly visible — the "ghost
/// eight" behind the numbers is most of what makes a real LED readout look
/// like one. Scales to fill its box. (The HUD keeps its own, smaller
/// <see cref="Hud.SevenSegmentClock"/>.)
/// </summary>
public sealed class LedCounter : Control
{
    public static readonly StyledProperty<string> TextProperty =
        AvaloniaProperty.Register<LedCounter, string>(nameof(Text), "00:00");

    static LedCounter() => AffectsRender<LedCounter>(TextProperty);

    /// <summary>"MM:SS".</summary>
    public string Text
    {
        get => GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    /// <summary>Segments lit per digit: a top, b upper-right, c lower-right,
    /// d bottom, e lower-left, f upper-left, g middle.</summary>
    private static readonly string[] Lit =
    {
        "abcdef", "bc", "abged", "abgcd", "fgbc", "afgcd", "afgedc", "abc", "abcdefg", "afgbcd",
    };

    /// <summary>Segment outlines inside a 20 × 34 digit box.</summary>
    private static readonly Dictionary<char, Point[]> Shapes = new()
    {
        ['a'] = [new(3, 1), new(17, 1), new(14, 4), new(6, 4)],
        ['d'] = [new(3, 33), new(17, 33), new(14, 30), new(6, 30)],
        ['g'] = [new(3, 17), new(6, 15), new(14, 15), new(17, 17), new(14, 19), new(6, 19)],
        ['f'] = [new(1, 3), new(4, 6), new(4, 14), new(1, 16)],
        ['b'] = [new(19, 3), new(16, 6), new(16, 14), new(19, 16)],
        ['e'] = [new(1, 18), new(4, 20), new(4, 28), new(1, 31)],
        ['c'] = [new(19, 18), new(16, 20), new(16, 28), new(19, 31)],
    };

    public override void Render(DrawingContext ctx)
    {
        var size = Bounds.Size;
        if (size.Width < 10 || size.Height < 10) return;

        var digits = Text.Where(char.IsAsciiDigit).Select(c => c - '0').ToArray();
        if (digits.Length != 4) digits = [0, 0, 0, 0];

        const double contentUnits = 20 * 4 + 4 * 3 + 10;
        var scale = Math.Min(size.Height / 40, size.Width / (contentUnits + 4));
        var digitWidth = 20 * scale;
        var gap = 4 * scale;
        var colonWidth = 10 * scale;
        var x = (size.Width - contentUnits * scale) / 2;
        var y = (size.Height - 34 * scale) / 2;

        for (var i = 0; i < 4; i++)
        {
            var lit = Lit[digits[i]];
            foreach (var (segment, points) in Shapes)
            {
                var geometry = new StreamGeometry();
                using (var g = geometry.Open())
                {
                    g.BeginFigure(Place(points[0]), true);
                    foreach (var p in points.Skip(1)) g.LineTo(Place(p));
                    g.EndFigure(true);
                }
                ctx.DrawGeometry(lit.Contains(segment) ? Tok.C.LedOn : Tok.C.LedOff, null, geometry);
            }
            x += digitWidth + gap;
            if (i == 1)
            {
                foreach (var offset in new[] { 12.0, 24.0 })
                    ctx.DrawEllipse(Tok.C.LedOn, null,
                        new Point(x + colonWidth / 2, y + (offset + 2) * scale), 2 * scale, 2 * scale);
                x += colonWidth;
            }
        }

        Point Place(Point p) => new(x + p.X * scale, y + p.Y * scale);
    }
}

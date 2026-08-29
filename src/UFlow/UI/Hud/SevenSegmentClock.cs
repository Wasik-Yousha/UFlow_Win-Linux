using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using UFlow.UI;

namespace UFlow.UI.Hud;

/// <summary>
/// Classic seven-segment "MM:SS" counter, drawn as segments rather than glyphs
/// so the unlit segments stay faintly visible behind the lit ones — which is
/// what makes it read as an LED panel instead of a digital clock font.
/// </summary>
public sealed class SevenSegmentClock : Control
{
    public static readonly StyledProperty<string> TextProperty =
        AvaloniaProperty.Register<SevenSegmentClock, string>(nameof(Text), "00:00");

    public string Text
    {
        get => GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    // Segment layout per digit cell:
    //
    //   AAAA
    //  F    B
    //  F    B
    //   GGGG
    //  E    C
    //  E    C
    //   DDDD

    private static readonly bool[][] DigitSegments =
    {
        new[] { true, true, true, true, true, true, false },   // 0
        new[] { false, true, true, false, false, false, false },// 1
        new[] { true, true, false, true, true, false, true },   // 2
        new[] { true, true, true, true, false, false, true },   // 3
        new[] { false, true, true, false, false, true, true },  // 4
        new[] { true, false, true, true, false, true, true },   // 5
        new[] { true, false, true, true, true, true, true },    // 6
        new[] { true, true, true, false, false, false, false }, // 7
        new[] { true, true, true, true, true, true, true },     // 8
        new[] { true, true, true, true, false, true, true },    // 9
    };

    protected override Size MeasureOverride(Size availableSize)
    {
        var chars = Math.Max(5, Text.Length); // MM:SS
        return new Size(chars * 20 + 6, 40);
    }

    public override void Render(DrawingContext context)
    {
        var x = 0.0;
        foreach (var ch in Text)
        {
            if (ch == ':')
            {
                DrawColon(context, x);
                x += 14;
                continue;
            }
            if (ch is >= '0' and <= '9')
                DrawDigit(context, x, ch - '0');
            x += 20;
        }
    }

    private static void DrawDigit(DrawingContext ctx, double x, int digit)
    {
        const double w = 16, h = 32, t = 3.2;
        var on = Tok.C.LedOn;
        var off = Tok.C.LedOff;
        var segs = DigitSegments[digit];

        void Seg(int idx, Rect r)
            => ctx.FillRectangle(segs[idx] ? on : off, r, (float)t);

        Seg(0, new Rect(x + t, 0, w - 2 * t, t));                 // A top
        Seg(1, new Rect(x + w - t, t, t, h / 2 - 1.5 * t));       // B top-right
        Seg(2, new Rect(x + w - t, h / 2 + t / 2, t, h / 2 - 1.5 * t)); // C bottom-right
        Seg(3, new Rect(x + t, h - t, w - 2 * t, t));             // D bottom
        Seg(4, new Rect(x, h / 2 + t / 2, t, h / 2 - 1.5 * t));   // E bottom-left
        Seg(5, new Rect(x, t, t, h / 2 - 1.5 * t));               // F top-left
        Seg(6, new Rect(x + t, h / 2 - t / 2, w - 2 * t, t));     // G middle
    }

    private static void DrawColon(DrawingContext ctx, double x)
    {
        var on = Tok.C.LedOn;
        ctx.FillRectangle(on, new Rect(x + 3, 10, 4, 4), 2);
        ctx.FillRectangle(on, new Rect(x + 3, 26, 4, 4), 2);
    }
}

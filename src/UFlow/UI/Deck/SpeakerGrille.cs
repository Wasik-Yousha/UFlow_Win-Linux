using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace UFlow.UI.Deck;

/// <summary>
/// The round speaker at each end of the deck: a chrome surround, a mesh of
/// perforations in a hex lattice, and a flush dust cap. Drawn rather than
/// shipped as an image so it stays crisp at any size and follows the palette.
/// The window places one behind each end of the chassis, so the chassis and
/// tab strip overlap it the way the cabinet does on the Mac.
/// </summary>
public sealed class SpeakerGrille : Control
{
    public SpeakerGrille()
    {
        IsHitTestVisible = false;
        Width = Tok.L.SpeakerDiameter;
        Height = Tok.L.SpeakerDiameter;
    }

    public override void Render(DrawingContext ctx)
    {
        var side = Math.Min(Bounds.Width, Bounds.Height);
        if (side < 10) return;
        var r = side / 2;
        var c = new Point(r, r);

        // Mesh first: perforations clipped to the cone.
        var mesh = r - side * 0.075;
        var spacing = Math.Max(3.0, side / 34);
        var dot = spacing * 0.42;
        var grille = Tok.C.Grille;
        var row = 0;
        for (var y = -r; y <= r; y += spacing * 0.86, row++)
        {
            var offset = row % 2 == 0 ? 0 : spacing / 2;
            for (var x = -r + offset; x <= r; x += spacing)
            {
                if (x * x + y * y > mesh * mesh) continue;
                ctx.DrawEllipse(grille, null, new Point(r + x, r + y), dot / 2, dot / 2);
            }
        }

        // Chrome surround, lit from the top left.
        var ring = side * 0.055;
        var chrome = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
            GradientStops =
            {
                new GradientStop(Color(Tok.C.ChassisEdgeHi), 0),
                new GradientStop(Color(Tok.C.GrilleRing), 0.5),
                new GradientStop(Color(Tok.C.ChassisEdgeLo), 1),
            },
        };
        ctx.DrawEllipse(null, new Pen(chrome, ring), c, r - ring / 2, r - ring / 2);

        // Dust cap: flush with the cone, not a sphere sitting on it.
        var cap = side * 0.075;
        ctx.DrawEllipse(new SolidColorBrush(Color(Tok.C.GrilleRing), 0.55),
            new Pen(new SolidColorBrush(Color(Tok.C.ChassisEdgeHi), 0.35), Tok.W.Hairline),
            c, cap, cap);
    }

    private static Color Color(IBrush b) => ((ISolidColorBrush)b).Color;
}

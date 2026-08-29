using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;

namespace UFlow.UI.Deck;

/// <summary>
/// The analogue VU meter. The needle reads the real microphone level with
/// proper ballistics — fast attack, slow release — so quiet speech still moves
/// it. That asymmetry is the whole point; a linear follower looks like a
/// progress bar, not a meter.
///
/// Attack/release live in <see cref="Tok.M"/> as calibration knobs, because
/// "feels right" is decided by ear against a real microphone, not derived.
/// </summary>
public sealed class VuMeter : Control
{
    // The printed scale: -20 .. +3, with the red zone starting at 0.
    private static readonly (double Db, string? Label)[] Ticks =
    {
        (-20, "-20"), (-15, null), (-10, "10"), (-7, "7"), (-5, "5"),
        (-3, "3"), (-1, null), (0, "0"), (1, null), (2, "3"), (3, null),
    };

    private const double MinDb = -20, MaxDb = 3;
    private const double SweepDegrees = 100; // total needle travel

    private readonly DispatcherTimer _tick;
    private double _target;   // 0..1, most recent level
    private double _needle;   // 0..1, ballistically smoothed

    public VuMeter()
    {
        _tick = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(1.0 / Tok.M.NeedleRefreshHz),
        };
        _tick.Tick += (_, _) => Step();
        _tick.Start();
    }

    /// <summary>Feed the live 0..1 mic level. Cheap; called at capture rate.</summary>
    public void PushLevel(float level) => _target = Math.Clamp(level, 0, 1);

    /// <summary>Needle falls back to rest when recording stops.</summary>
    public void Rest() => _target = 0;

    private void Step()
    {
        // One-pole filter per direction: snap up, sag down.
        var dt = 1.0 / Tok.M.NeedleRefreshHz;
        var tau = _target > _needle ? Tok.M.NeedleAttack : Tok.M.NeedleRelease;
        var alpha = 1 - Math.Exp(-dt / tau);
        var next = _needle + (_target - _needle) * alpha;

        // Sub-pixel movement is invisible; skip the repaint rather than burn a
        // frame 60 times a second while the room is silent.
        if (Math.Abs(next - _needle) < 0.0005 && Math.Abs(_target - _needle) < 0.0005)
            return;
        _needle = next;
        InvalidateVisual();
    }

    /// <summary>Maps a 0..1 level onto the printed dB scale position 0..1.</summary>
    private static double LevelToScale(double level)
    {
        var db = level <= 0.0001 ? MinDb : 20 * Math.Log10(level);
        return Math.Clamp((db - MinDb) / (MaxDb - MinDb), 0, 1);
    }

    private static double ScaleToAngle(double scale) =>
        (-SweepDegrees / 2 + scale * SweepDegrees) * Math.PI / 180;

    public override void Render(DrawingContext ctx)
    {
        var b = Bounds;
        if (b.Width < 20 || b.Height < 20) return;

        // Meter face, then bezel, then the printed scale, then the needle,
        // then the glass sheen — the same stack as a physical meter.
        var face = new Rect(0, 0, b.Width, b.Height);
        ctx.DrawRectangle(Tok.C.MeterFace, new Pen(Tok.C.MeterBezel, Tok.W.Hairline),
            face, Tok.R.Panel, Tok.R.Panel);

        // Pivot sits below the face so the arc fills the upper area.
        var pivot = new Point(b.Width / 2, b.Height * 0.94);
        var radius = Math.Min(b.Width * 0.42, b.Height * 0.72);

        DrawScale(ctx, pivot, radius);
        DrawNeedle(ctx, pivot, radius);

        // "VU" is printed on the face, below the arc.
        DrawLabel(ctx, "VU", new Point(b.Width / 2, b.Height * 0.70), 10, FontWeight.Medium);

        // Glass sheen across the top third.
        ctx.FillRectangle(Tok.C.MeterGlass, new Rect(0, 0, b.Width, b.Height * 0.34));
    }

    private static void DrawScale(DrawingContext ctx, Point pivot, double radius)
    {
        var inkPen = new Pen(Tok.C.MeterInk, Tok.W.MeterTick);
        var dangerPen = new Pen(Tok.C.MeterDanger, Tok.W.MeterTick);

        // The arc itself, drawn as a run of short chords: cheaper than an arc
        // geometry and indistinguishable at this size.
        const int steps = 96;
        for (var i = 0; i < steps; i++)
        {
            var s0 = i / (double)steps;
            var s1 = (i + 1) / (double)steps;
            var db = MinDb + s0 * (MaxDb - MinDb);
            var pen = db >= 0 ? dangerPen : inkPen;
            ctx.DrawLine(pen, PointOn(pivot, radius, s0), PointOn(pivot, radius, s1));
        }

        foreach (var (db, label) in Ticks)
        {
            var scale = (db - MinDb) / (MaxDb - MinDb);
            var pen = db >= 0 ? dangerPen : inkPen;
            var outer = PointOn(pivot, radius, scale);
            var inner = PointOn(pivot, radius - (label is null ? 5 : 9), scale);
            ctx.DrawLine(pen, inner, outer);

            if (label is null) continue;
            var at = PointOn(pivot, radius - 20, scale);
            DrawLabel(ctx, label, at, 9, FontWeight.Medium,
                db >= 0 ? Tok.C.MeterDanger : Tok.C.MeterInk);
        }
    }

    private void DrawNeedle(DrawingContext ctx, Point pivot, double radius)
    {
        var scale = LevelToScale(_needle);
        var tip = PointOn(pivot, radius - 2, scale);
        ctx.DrawLine(new Pen(Tok.C.MeterInk, Tok.W.MeterNeedle), pivot, tip);
        // Pivot cap.
        ctx.DrawEllipse(Tok.C.MeterInk, null, pivot, 3, 3);
    }

    private static Point PointOn(Point pivot, double radius, double scale)
    {
        var a = ScaleToAngle(scale);
        return new Point(pivot.X + radius * Math.Sin(a), pivot.Y - radius * Math.Cos(a));
    }

    private static void DrawLabel(DrawingContext ctx, string text, Point center,
        double size, FontWeight weight, IBrush? brush = null)
    {
        var ft = new FormattedText(text, System.Globalization.CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            new Typeface(Tok.F.Hardware, FontStyle.Normal, weight),
            size, brush ?? Tok.C.MeterInk);
        ctx.DrawText(ft, new Point(center.X - ft.Width / 2, center.Y - ft.Height / 2));
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _tick.Stop();
        base.OnDetachedFromVisualTree(e);
    }
}

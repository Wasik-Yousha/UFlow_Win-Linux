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
///
/// The face is the Mac's: a ±52° sweep with 33 ticks (a major every fourth),
/// the printed numerals, a heavier red arc past 0, "VU", and a needle that
/// overshoots the scale slightly, under a glass sheen.
/// </summary>
public sealed class VuMeter : Control
{
    /// <summary>The printed numerals and where they sit along the sweep (0..1).</summary>
    private static readonly (string Label, double At)[] Marks =
    {
        ("-20", 0.00), ("10", 0.16), ("7", 0.28), ("5", 0.38),
        ("3", 0.48), ("1", 0.58), ("0", 0.66), ("3", 0.82), ("+", 0.97),
    };

    private const double RedZone = 0.66;
    private const double SweepDegrees = 52; // each side of centre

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

    /// <summary>Puts the needle straight at a level, skipping the ballistics:
    /// for still images (the Mac's snapshot preview level).</summary>
    public void Snap(float level)
    {
        _target = _needle = Math.Clamp(level, 0, 1);
        InvalidateVisual();
    }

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

    /// <summary>
    /// Maps the capture's 0..1 level onto the sweep exactly as the Mac does:
    /// the needle reads the chunk's RMS in dBFS, -50 dB at the left stop and
    /// 0 dBFS at the right. The capture backends report <c>min(1, rms × 4)</c>,
    /// so the RMS is a quarter of the level.
    /// </summary>
    public static double LevelToScale(double level)
    {
        if (level <= 0) return 0;
        const double floorDb = -50;
        var rmsDb = 20 * Math.Log10(level / CaptureGain);
        return Math.Clamp((rmsDb - floorDb) / -floorDb, 0, 1);
    }

    /// <summary>The headroom gain the capture applies before reporting a level.</summary>
    private const double CaptureGain = 4.0;

    public override void Render(DrawingContext ctx)
    {
        var b = Bounds;
        if (b.Width < 20 || b.Height < 20) return;
        var face = new Rect(0, 0, b.Width, b.Height);

        // Face, scale, needle, glass, bezel: the stack of a physical meter.
        // Each is drawn with the face's rounded corners rather than under a
        // clip, which leaves the square corners showing on some backends.
        // Face and bezel share one rounded outline, so the face's edge never
        // shows outside the bezel at the corners.
        var rim = face.Deflate(Tok.W.Hairline / 2);
        var rimRadius = Tok.R.Panel - Tok.W.Hairline / 2;
        ctx.DrawRectangle(Tok.Grad.Meter, null, rim, rimRadius, rimRadius);

        var pivot = new Point(b.Width / 2, b.Height * 0.94);
        var arc = Math.Min(b.Width * 0.42, b.Height * 0.72);
        DrawScale(ctx, pivot, arc);
        DrawLabel(ctx, "VU", new Point(pivot.X, pivot.Y - arc * 0.30), Tok.T.Hardware, Tok.C.MeterInk);
        DrawNeedle(ctx, pivot, arc);

        ctx.DrawRectangle(new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops =
            {
                new GradientStop(Color.FromArgb(
                    (byte)(Tok.C.MeterGlass.Opacity * 255), 255, 255, 255), 0),
                new GradientStop(Colors.Transparent, 1),
            },
        }, null, new Rect(0, 0, b.Width, 18), Tok.R.Panel, Tok.R.Panel);
        ctx.DrawRectangle(null, new Pen(Tok.C.MeterBezel, Tok.W.Hairline), rim, rimRadius, rimRadius);
    }

    private static Point PointOn(Point pivot, double radius, double t)
    {
        var degrees = -SweepDegrees + t * SweepDegrees * 2;
        var a = (degrees - 90) * Math.PI / 180;
        return new Point(pivot.X + Math.Cos(a) * radius, pivot.Y + Math.Sin(a) * radius);
    }

    private static void DrawScale(DrawingContext ctx, Point pivot, double arc)
    {
        // Dense minor ticks, a major every fourth.
        for (var i = 0; i <= 32; i++)
        {
            var t = i / 32.0;
            var major = i % 4 == 0;
            var pen = new Pen(t > RedZone ? Tok.C.MeterDanger : Tok.C.MeterInk,
                major ? 1.4 : Tok.W.MeterTick);
            ctx.DrawLine(pen, PointOn(pivot, arc, t), PointOn(pivot, arc - (major ? 11 : 7), t));
        }

        // The arc itself, heavier and red past 0. Short chords: cheaper than an
        // arc geometry and indistinguishable at this size.
        DrawArc(ctx, pivot, arc, 0, RedZone, new Pen(Tok.C.MeterInk, 1.2));
        DrawArc(ctx, pivot, arc, RedZone, 1, new Pen(Tok.C.MeterDanger, 2.5));

        foreach (var (label, t) in Marks)
            DrawLabel(ctx, label, PointOn(pivot, arc - 22, t), Tok.T.HardwareSm,
                t > RedZone ? Tok.C.MeterDanger : Tok.C.MeterInk);
    }

    private static void DrawArc(DrawingContext ctx, Point pivot, double arc, double from, double to, Pen pen)
    {
        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            g.BeginFigure(PointOn(pivot, arc, from), false);
            for (var t = from + 0.01; t < to; t += 0.01) g.LineTo(PointOn(pivot, arc, t));
            g.LineTo(PointOn(pivot, arc, to));
            g.EndFigure(false);
        }
        ctx.DrawGeometry(null, pen, geometry);
    }

    private void DrawNeedle(DrawingContext ctx, Point pivot, double arc)
    {
        var tip = PointOn(pivot, arc + 6, LevelToScale(_needle));
        ctx.DrawLine(new Pen(Tok.C.MeterInk, Tok.W.MeterNeedle) { LineCap = PenLineCap.Round }, pivot, tip);
    }

    private static void DrawLabel(DrawingContext ctx, string text, Point center, Tok.TypeStyle style, IBrush brush)
    {
        // Printed ink on the face reads heavier than the deck's silkscreen.
        var ft = new FormattedText(text, System.Globalization.CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            new Typeface(style.Condensed ? Tok.F.Hardware : Tok.F.Ui, FontStyle.Normal, FontWeight.SemiBold),
            style.Size, brush);
        ctx.DrawText(ft, new Point(center.X - ft.Width / 2, center.Y - ft.Height / 2));
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _tick.Stop();
        base.OnDetachedFromVisualTree(e);
    }
}

using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace UFlow.UI.Hud;

/// <summary>
/// Scrolling level history: one bar per RMS sample, newest at the right,
/// mirrored vertically around the center line like a vintage VU well.
/// Fed by real mic RMS (~30 Hz) from AudioCaptureService.
/// </summary>
public sealed class WaveformControl : Control
{
    private const int BarCount = 60;
    private const double BarWidth = 2.4;
    private const double Gap = 1.2;
    private readonly float[] _levels = new float[BarCount];
    private int _head;

    public void PushLevel(float level01)
    {
        _levels[_head] = Math.Clamp(level01, 0f, 1f);
        _head = (_head + 1) % BarCount;
        InvalidateVisual();
    }

    public void Reset()
    {
        Array.Clear(_levels);
        _head = 0;
        InvalidateVisual();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var w = double.IsInfinity(availableSize.Width) ? BarCount * (BarWidth + Gap) : availableSize.Width;
        var h = double.IsInfinity(availableSize.Height) ? 34 : availableSize.Height;
        return new Size(Math.Min(w, BarCount * (BarWidth + Gap)), h);
    }

    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(Bounds.Size);
        var midY = bounds.Center.Y;
        var brush = new SolidColorBrush(Color.Parse("#EFE7D2"));
        var dim = new Pen(new SolidColorBrush(Color.Parse("#33EFE7D2")), 1);

        // Center reference line.
        context.DrawLine(dim, new Point(bounds.Left, midY), new Point(bounds.Right, midY));

        var step = BarWidth + Gap;
        for (var i = 0; i < BarCount; i++)
        {
            // Oldest first so the trace scrolls leftwards as new samples land.
            var level = _levels[(_head + i) % BarCount];
            var x = bounds.Left + i * step;
            if (x + BarWidth > bounds.Right) break;

            var half = Math.Max(1.5, level * bounds.Height * 0.46);
            context.FillRectangle(brush, new Rect(x, midY - half, BarWidth, half * 2), 1.2f);
        }
    }
}

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Path = Avalonia.Controls.Shapes.Path;

namespace UFlow.UI;

/// <summary>
/// The handful of SF Symbols the Mac window uses, drawn as geometry on a
/// 16-unit grid so they need no icon font and follow the palette. Each comes
/// back as a fixed-size control; <paramref name="size"/> scales the grid.
/// </summary>
public static class Icons
{
    private static Control Draw(double size, IBrush brush, string? fill, string? stroke, double strokeWidth = 1.4)
    {
        var grid = new Grid
        {
            Width = size,
            Height = size,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        };
        var scale = size / 16;
        var transform = new ScaleTransform(scale, scale);
        if (fill is not null)
            grid.Children.Add(new Path
            {
                Data = Geometry.Parse(fill),
                Fill = brush,
                RenderTransform = transform,
                RenderTransformOrigin = RelativePoint.TopLeft,
            });
        if (stroke is not null)
            grid.Children.Add(new Path
            {
                Data = Geometry.Parse(stroke),
                Stroke = brush,
                StrokeThickness = strokeWidth,
                StrokeLineCap = PenLineCap.Round,
                StrokeJoin = PenLineJoin.Round,
                RenderTransform = transform,
                RenderTransformOrigin = RelativePoint.TopLeft,
            });
        return grid;
    }

    /// <summary>mic.fill: a capsule on a stand.</summary>
    public static Control Mic(double size, IBrush brush) => Draw(size, brush,
        "M8,1 C9.5,1 10.6,2.1 10.6,3.6 L10.6,7.6 C10.6,9.1 9.5,10.2 8,10.2 C6.5,10.2 5.4,9.1 5.4,7.6 L5.4,3.6 C5.4,2.1 6.5,1 8,1 Z",
        "M3.6,7.4 C3.6,10 5.6,12.1 8,12.1 C10.4,12.1 12.4,10 12.4,7.4 M8,12.1 L8,14.8", 1.3);

    /// <summary>waveform: seven rounded bars.</summary>
    public static Control Waveform(double size, IBrush brush) => Draw(size, brush, null,
        "M1.5,7 L1.5,9 M3.7,5 L3.7,11 M5.9,2 L5.9,14 M8.1,4.5 L8.1,11.5 M10.3,3 L10.3,13 M12.5,6 L12.5,10 M14.7,7.2 L14.7,8.8", 1.4);

    /// <summary>doc.on.doc: the copy glyph.</summary>
    public static Control Copy(double size, IBrush brush) => Draw(size, brush, null,
        "M6.5,4.5 L12,4.5 C12.8,4.5 13.5,5.2 13.5,6 L13.5,13 C13.5,13.8 12.8,14.5 12,14.5 L6.5,14.5 C5.7,14.5 5,13.8 5,13 L5,6 C5,5.2 5.7,4.5 6.5,4.5 Z M2.5,10.5 L2.5,3 C2.5,2.2 3.2,1.5 4,1.5 L9.5,1.5", 1.3);

    /// <summary>checkmark, shown briefly after a copy.</summary>
    public static Control Check(double size, IBrush brush) => Draw(size, brush, null,
        "M3,8.5 L6.5,12 L13,4.5", 1.6);

    /// <summary>ellipsis: the row's "…" menu.</summary>
    public static Control Ellipsis(double size, IBrush brush) => Draw(size, brush,
        "M2.3,8 A1.3,1.3 0 1 1 4.9,8 A1.3,1.3 0 1 1 2.3,8 Z M6.7,8 A1.3,1.3 0 1 1 9.3,8 A1.3,1.3 0 1 1 6.7,8 Z M11.1,8 A1.3,1.3 0 1 1 13.7,8 A1.3,1.3 0 1 1 11.1,8 Z",
        null);

    /// <summary>magnifyingglass.</summary>
    public static Control Search(double size, IBrush brush) => Draw(size, brush, null,
        "M7,2 A5,5 0 1 1 7,12 A5,5 0 1 1 7,2 Z M10.6,10.6 L14.2,14.2", 1.6);

    /// <summary>slider.horizontal.3: the sort-and-filter control.</summary>
    public static Control Sliders(double size, IBrush brush) => Draw(size, brush,
        "M9,2.3 A1.7,1.7 0 1 1 9,5.7 A1.7,1.7 0 1 1 9,2.3 Z M5,6.3 A1.7,1.7 0 1 1 5,9.7 A1.7,1.7 0 1 1 5,6.3 Z M11,10.3 A1.7,1.7 0 1 1 11,13.7 A1.7,1.7 0 1 1 11,10.3 Z",
        "M1.5,4 L14.5,4 M1.5,8 L14.5,8 M1.5,12 L14.5,12", 1.3);

    /// <summary>arrow.right, between a heard phrase and what is written.</summary>
    public static Control Arrow(double size, IBrush brush) => Draw(size, brush, null,
        "M2,8 L13.5,8 M9.5,4 L13.5,8 L9.5,12", 1.7);

    /// <summary>text.insert: a shortcut's said phrase turning into text.</summary>
    public static Control Insert(double size, IBrush brush) => Draw(size, brush, null,
        "M3,3 L3,9.5 L13,9.5 M10,6.5 L13,9.5 L10,12.5", 1.7);

    /// <summary>xmark.circle.fill: clears the search field.</summary>
    public static Control Clear(double size, IBrush brush) => Draw(size, brush,
        "M8,1 A7,7 0 1 1 8,15 A7,7 0 1 1 8,1 Z", null);

    /// <summary>The cross drawn over <see cref="Clear"/>, in the field colour.</summary>
    public static Control Cross(double size, IBrush brush) => Draw(size, brush, null,
        "M5.5,5.5 L10.5,10.5 M10.5,5.5 L5.5,10.5", 1.5);

    /// <summary>waveform.badge.plus: the drop target's glyph.</summary>
    public static Control DropAudio(double size, IBrush brush) => Draw(size, brush,
        null,
        "M1,7 L1,9 M3,5 L3,11 M5,2.5 L5,13.5 M7,4.5 L7,11.5 M9,6.5 L9,9.5 M12.5,9.5 L12.5,15 M9.75,12.25 L15.25,12.25", 1.3);

    /// <summary>exclamationmark.triangle.fill for risky dictionary entries.</summary>
    public static Control Warning(double size, IBrush brush) => Draw(size, brush,
        "M8,1.5 L15,14 L1,14 Z", null);
}

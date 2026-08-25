using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;

namespace UFlow.UI;

/// <summary>
/// Small non-activating status toast, bottom-right of the primary work area.
/// WS_EX_NOACTIVATE-equivalent behavior via ShowActivated=false + Focusable
/// false; it must never steal focus from the app the user is typing in.
/// This is the Phase-1 stand-in for the Phase-2 HUD window mechanics.
/// </summary>
public sealed class StatusToast : Window
{
    private readonly TextBlock _text;
    private readonly DispatcherTimer _hideTimer;
    private bool _shown;

    public StatusToast()
    {
        SystemDecorations = SystemDecorations.None;
        TransparencyBackgroundFallback = Brushes.Transparent;
        Background = new SolidColorBrush(Color.FromArgb(236, 24, 24, 27));
        CanResize = false;
        ShowInTaskbar = false;
        Topmost = true;
        ShowActivated = false;
        Focusable = false;
        SizeToContent = SizeToContent.WidthAndHeight;

        _text = new TextBlock
        {
            Foreground = new SolidColorBrush(Color.Parse("#EFE7D2")),
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 340,
            Margin = new Thickness(2),
        };
        Content = new Border
        {
            Padding = new Thickness(16, 12),
            CornerRadius = new CornerRadius(10),
            Child = _text,
        };

        _hideTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        _hideTimer.Tick += (_, _) => { Hide(); _hideTimer.Stop(); };
    }

    public void ShowMessage(string message)
    {
        _text.Text = message;
        if (!_shown)
        {
            Show();
            _shown = true;
        }
        Reposition();
        _hideTimer.Stop();
        _hideTimer.Start();
    }

    private void Reposition()
    {
        var screen = Screens.Primary;
        if (screen is null) return;
        var area = screen.WorkingArea; // device pixels
        var scale = screen.Scaling;

        // Before first layout pass an auto-sized window reports NaN extents;
        // casting those would throw. Anchor bottom-right once measured.
        var widthPx = double.IsFinite(Bounds.Width) ? (int)(Bounds.Width * scale) : 360;
        var heightPx = double.IsFinite(Bounds.Height) ? (int)(Bounds.Height * scale) : 60;
        const int marginPx = 28;
        Position = new PixelPoint(
            Math.Max(area.X + marginPx, area.Right - widthPx - marginPx),
            Math.Max(area.Y + marginPx, area.Bottom - heightPx - marginPx));
    }

    protected override void OnClosed(EventArgs e)
    {
        _hideTimer.Stop();
        base.OnClosed(e);
    }

    public void Dispose() => Dispatcher.UIThread.Post(Close);
}

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;

namespace UFlow.UI.Deck;

/// <summary>
/// A latching hardware key from the deck's TRANSPORT module: RECORD (round
/// cap) and STOP (square glyph). Raised at rest, sunk when pressed, dimmed
/// when it cannot act.
/// </summary>
public sealed class TransportButton : Button
{
    public enum Kind { Record, Stop }

    private readonly Border _body;
    private readonly Kind _kind;

    public TransportButton(Kind kind, string label)
    {
        _kind = kind;
        Padding = new Thickness(0);
        Background = Brushes.Transparent;
        BorderThickness = new Thickness(0);
        Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand);

        Shape cap = kind == Kind.Record
            ? new Ellipse { Width = 16, Height = 16, Fill = Tok.C.RecordCap }
            : new Rectangle { Width = 13, Height = 13, Fill = Tok.C.StopCap };

        _body = new Border
        {
            Width = 96,
            Height = 62,
            CornerRadius = new CornerRadius(Tok.R.Card),
            Background = kind == Kind.Record ? Tok.Grad.Record : Tok.Grad.Stop,
            BorderThickness = new Thickness(Tok.W.Bezel),
            BorderBrush = kind == Kind.Record ? Tok.C.RecordBezel : Tok.C.ChassisEdgeLo,
            Child = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Spacing = Tok.S.S6,
                Children =
                {
                    new Panel { Height = 16, Children = { cap } },
                    Centered(Tok.Text(label, Tok.T.Button, Tok.C.TextOnAccent)),
                },
            },
        };
        Content = _body;

        // A hardware key sinks under the finger and springs back.
        AddHandler(PointerPressedEvent, (_, _) => Sink(true),
            Avalonia.Interactivity.RoutingStrategies.Tunnel);
        AddHandler(PointerReleasedEvent, (_, _) => Sink(false),
            Avalonia.Interactivity.RoutingStrategies.Tunnel);
        PointerExited += (_, _) => Sink(false);
    }

    private static Control Centered(Control c)
    {
        c.HorizontalAlignment = HorizontalAlignment.Center;
        return c;
    }

    private void Sink(bool down) =>
        _body.RenderTransform = down
            ? new TranslateTransform(0, 1)
            : null;

    /// <summary>Greys the key out when the action is unavailable.</summary>
    public void SetEnabled(bool enabled)
    {
        IsEnabled = enabled;
        _body.Opacity = enabled ? 1.0 : 0.45;
    }

    /// <summary>RECORD stays lit while a session is running.</summary>
    public void SetActive(bool active)
    {
        if (_kind != Kind.Record) return;
        _body.BorderBrush = active ? Tok.C.Accent : Tok.C.RecordBezel;
    }
}

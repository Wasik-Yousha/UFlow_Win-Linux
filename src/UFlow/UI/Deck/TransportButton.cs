using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;

namespace UFlow.UI.Deck;

/// <summary>
/// A latching hardware key from the deck's TRANSPORT module: RECORD (round
/// cap, set in a bezel) and STOP (square glyph). Raised on a shadow at rest;
/// a press, or RECORD latched while recording, drops it 2px and takes the
/// shadow away — a key that only changes colour reads as a web button.
/// Dimmed when it cannot act. Silent: the session plays the record/stop clicks.
/// </summary>
public sealed class TransportButton : DeckButton
{
    public enum Kind { Record, Stop }

    /// <summary>The Mac's key faces.</summary>
    public const double RecordWidth = 82, StopWidth = 74, KeyHeight = 62;
    /// <summary>The record bezel sits this far outside the key.</summary>
    public const double BezelOutset = 3;

    private readonly Border _key;
    private readonly Kind _kind;
    private bool _down;
    private bool _latched;

    public TransportButton(Kind kind, string label)
    {
        _kind = kind;
        Sound = null;

        Shape cap = kind == Kind.Record
            ? new Ellipse { Width = 17, Height = 17, Fill = Tok.C.RecordCap }
            : new Rectangle { Width = 15, Height = 15, RadiusX = 1, RadiusY = 1, Fill = Tok.C.StopCap };
        cap.HorizontalAlignment = HorizontalAlignment.Center;
        var text = Tok.Text(label, Tok.T.Button, Tok.C.TextOnAccent);
        text.HorizontalAlignment = HorizontalAlignment.Center;

        _key = new Border
        {
            Width = kind == Kind.Record ? RecordWidth : StopWidth,
            Height = KeyHeight,
            CornerRadius = new CornerRadius(Tok.R.Card),
            Background = kind == Kind.Record ? Tok.Grad.Record : Tok.Grad.Stop,
            BorderThickness = new Thickness(Tok.W.Hairline),
            BorderBrush = Tok.Grad.Emboss,
            BoxShadow = Tok.Sh.Raised,
            Child = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Spacing = Tok.S.S6,
                // RECORD puts its cap over the word; STOP its square under it.
                Children = { kind == Kind.Record ? cap : text, kind == Kind.Record ? text : cap },
            },
        };

        if (kind == Kind.Record)
        {
            // The bezel ring round RECORD, standing proud of the key.
            Content = new Grid
            {
                Width = RecordWidth + BezelOutset * 2,
                Height = KeyHeight + BezelOutset * 2,
                Children =
                {
                    new Border
                    {
                        CornerRadius = new CornerRadius(Tok.R.Card + 2),
                        BorderThickness = new Thickness(Tok.W.Bezel),
                        BorderBrush = Tok.C.RecordBezel,
                    },
                    _key,
                },
            };
            _key.Margin = new Thickness(BezelOutset);
        }
        else
        {
            Content = _key;
        }

        // A hardware key sinks under the finger and springs back.
        AddHandler(PointerPressedEvent, (_, _) => { _down = true; Restyle(); },
            Avalonia.Interactivity.RoutingStrategies.Tunnel);
        AddHandler(PointerReleasedEvent, (_, _) => { _down = false; Restyle(); },
            Avalonia.Interactivity.RoutingStrategies.Tunnel);
        PointerExited += (_, _) => { _down = false; Restyle(); };
    }

    private void Restyle()
    {
        var pressed = _down || _latched;
        _key.RenderTransform = pressed ? new TranslateTransform(0, 2) : null;
        _key.BoxShadow = pressed ? default : Tok.Sh.Raised;
    }

    /// <summary>Greys the key out when the action is unavailable.</summary>
    public void SetEnabled(bool enabled)
    {
        IsEnabled = enabled;
        Opacity = enabled ? 1.0 : 0.45;
    }

    /// <summary>RECORD stays latched down while a session is running.</summary>
    public void SetActive(bool active)
    {
        if (_kind != Kind.Record) return;
        _latched = active;
        Restyle();
    }
}

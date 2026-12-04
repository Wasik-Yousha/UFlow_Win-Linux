using System;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;

namespace UFlow.UI;

/// <summary>
/// The single source of truth for every visual value. Views pull from
/// <c>Tok.*</c> and never inline a colour, size, radius or duration.
///
/// Two zones exist and are named separately because they are different
/// materials, not different shades:
///   CHASSIS — the boombox hardware deck at the top of the window.
///   SCREEN  — the content area below it (list, search, dictionary).
///
/// Avalonia resolves a brush once, when the control is built, so
/// <see cref="IsDark"/> is set before the window is constructed and every
/// token reads it. Flipping the theme rebuilds the window.
/// </summary>
public static class Tok
{
    /// <summary>Set before any brush is read. Settings drives it, and can be
    /// pinned light or dark independently of the Windows app theme.</summary>
    public static bool IsDark { get; set; }

    /// <summary>The window/taskbar icon, loaded once from the embedded asset.</summary>
    public static WindowIcon AppIcon { get; } = new(
        AssetLoader.Open(new Uri("avares://UFlow/Assets/icon.png")));

    /// <summary>The logo mark on the deck's right-hand plate (the Mac's LogoMark).</summary>
    public static Avalonia.Media.Imaging.Bitmap LogoMark => _logoMark ??=
        new(AssetLoader.Open(new Uri("avares://UFlow/Assets/LogoMark.png")));
    private static Avalonia.Media.Imaging.Bitmap? _logoMark;

    /// <summary>The embossed "UFlow" badge on the deck's brand plate.</summary>
    public static Avalonia.Media.Imaging.Bitmap NamePlate => _namePlate ??=
        new(AssetLoader.Open(new Uri("avares://UFlow/Assets/NamePlate.png")));
    private static Avalonia.Media.Imaging.Bitmap? _namePlate;

    private static Color Rgb(uint rgb) =>
        Color.FromRgb((byte)((rgb >> 16) & 0xFF), (byte)((rgb >> 8) & 0xFF), (byte)(rgb & 0xFF));

    private static Color Dyn(uint light, uint dark) => Rgb(IsDark ? dark : light);

    private static IBrush B(uint light, uint dark) => new SolidColorBrush(Dyn(light, dark));
    private static IBrush Fixed(uint rgb) => new SolidColorBrush(Rgb(rgb));
    private static IBrush Alpha(uint light, uint dark, double o) =>
        new SolidColorBrush(Dyn(light, dark), o);

    // ---------------------------------------------------------------------
    // Brand — fixed in both appearances, sampled from the logo
    // ---------------------------------------------------------------------
    public static class Brand
    {
        public static Color Vermilion => Rgb(0xD5391B);
        public static Color Teal => Rgb(0x0A444F);
        public static Color Amber => Rgb(0xE88E14);
        public static Color Cream => Rgb(0xFDF1D3);
        public static Color Umber => Rgb(0x7A4A2B);

        /// <summary>Row accent cycle (dictionary dots, transcript mic avatars).</summary>
        public static IBrush Cycled(int index) =>
            new SolidColorBrush(new[] { Vermilion, Teal, Amber, Umber }[Math.Abs(index) % 4]);
    }

    // ---------------------------------------------------------------------
    // Colour
    // ---------------------------------------------------------------------
    public static class C
    {
        // Chassis: the hardware deck
        public static IBrush ChassisTop => B(0xF7EEE0, 0x2A2724);
        public static IBrush ChassisBottom => B(0xE8D9C2, 0x171614);
        public static IBrush ChassisEdgeHi => B(0xFFFBF2, 0x6E655C);
        public static IBrush ChassisEdgeLo => B(0xC9B79C, 0x000000);
        public static IBrush PanelFace => B(0xEFE3D1, 0x2C2925);
        public static IBrush PanelWell => B(0xE2D3BC, 0x1A1815);
        public static IBrush PanelRule => B(0xD3C0A3, 0x3A3632);
        public static IBrush Grille => B(0xB9A98F, 0x3A3733);
        public static IBrush GrilleRing => B(0x9C8A6E, 0x5A544D);
        public static IBrush PlateFace => B(0xEDE0CB, 0x201E1B);

        // Screen: the content area
        public static IBrush AppBg => B(0xF6ECDE, 0x141312);
        public static IBrush Surface => B(0xF4EADC, 0x1B1A18);
        public static IBrush SurfaceRaised => B(0xEFE4D2, 0x232120);
        public static IBrush Field => B(0xFBF4E9, 0x0F0F0E);
        public static IBrush Divider => B(0xDCCBB1, 0x2A2825);
        public static IBrush Hairline => B(0xE3D5BE, 0x262421);

        // Text
        public static IBrush TextPrimary => B(0x2B2018, 0xE8E8E3);
        public static IBrush TextSecondary => B(0x6F6154, 0xA09A93);
        public static IBrush TextTertiary => B(0xA8967F, 0x6E6862);
        public static IBrush TextOnAccent => Fixed(0xFDF1D3);

        // Accent & semantic
        public static IBrush Accent => B(0xCC330D, 0xF4452A);
        public static IBrush AccentPressed => B(0xA82708, 0xD63A22);
        public static IBrush EngineTag => B(0x26747E, 0xA8C4C9);
        public static IBrush Corrected => B(0xC87A0C, 0xEDAB59);
        public static IBrush Warning => B(0xB5651D, 0xE8A33C);
        public static IBrush Danger => B(0xCC330D, 0xF4452A);
        public static IBrush FocusRing => Alpha(0xCC330D, 0xF4452A, 0.45);

        // Transport hardware
        public static IBrush RecordTop => B(0xD2542C, 0xB5301B);
        public static IBrush RecordBottom => B(0xA83A1B, 0x7E2011);
        public static IBrush RecordBezel => B(0x8E5A3E, 0x4A423C);
        public static IBrush RecordCap => B(0xF2E7D6, 0xE24A32);
        public static IBrush StopTop => B(0x8A8276, 0x3E3C3A);
        public static IBrush StopBottom => B(0x6E665C, 0x2A2927);
        public static IBrush StopCap => B(0xE6DDD0, 0xBDB8B2);

        // LED / counter
        public static IBrush LedWindow => B(0x26221E, 0x1C1917);
        public static IBrush LedOn => Fixed(0xFE4A29);
        public static IBrush LedOff => new SolidColorBrush(Rgb(0xFE4A29), 0.09);
        public static IBrush LedLamp => Fixed(0xFF3B1E);
        public static IBrush LedLampOff => B(0x8A5A4C, 0x4A2A22);
        /// <summary>Lit green while the microphone is actually open.</summary>
        public static IBrush MicLive => B(0x3E8E52, 0x5FBE72);
        public static IBrush MicIdle => B(0xB9A98F, 0x2A2724);

        // VU meter
        public static IBrush MeterFace => B(0xEAD6B3, 0xCDB289);
        public static IBrush MeterInk => B(0x3B2F20, 0x33291C);
        public static IBrush MeterDanger => B(0xC02A12, 0xD03217);
        public static IBrush MeterGlass => new SolidColorBrush(Colors.White, 0.16);
        public static IBrush MeterBezel => B(0xB09A78, 0x151310);
    }

    // ---------------------------------------------------------------------
    // Gradients — hardware surfaces only
    // ---------------------------------------------------------------------
    public static class Grad
    {
        private static LinearGradientBrush Vertical(IBrush top, IBrush bottom) => new()
        {
            StartPoint = new Avalonia.RelativePoint(0, 0, Avalonia.RelativeUnit.Relative),
            EndPoint = new Avalonia.RelativePoint(0, 1, Avalonia.RelativeUnit.Relative),
            GradientStops =
            {
                new GradientStop(((SolidColorBrush)top).Color, 0),
                new GradientStop(((SolidColorBrush)bottom).Color, 1),
            },
        };

        public static IBrush Chassis => Vertical(C.ChassisTop, C.ChassisBottom);
        /// <summary>The Mac's <c>.emboss()</c>: a hairline lit from above, so a
        /// module reads as raised. Use as a BorderBrush.</summary>
        public static IBrush Emboss => Vertical(C.ChassisEdgeHi, C.ChassisEdgeLo);
        /// <summary><c>.emboss(inset: true)</c>: the same light, reversed, so a
        /// well or a pressed key reads as sunk.</summary>
        public static IBrush EmbossInset => Vertical(C.ChassisEdgeLo, C.ChassisEdgeHi);
        public static IBrush Record => Vertical(C.RecordTop, C.RecordBottom);
        public static IBrush Stop => Vertical(C.StopTop, C.StopBottom);

        /// <summary>The cream meter face, fading slightly toward the bottom
        /// (the Mac's <c>[meterFace, meterFace.opacity(0.82)]</c>).</summary>
        public static IBrush Meter
        {
            get
            {
                var face = ((SolidColorBrush)C.MeterFace).Color;
                return new LinearGradientBrush
                {
                    StartPoint = new Avalonia.RelativePoint(0, 0, Avalonia.RelativeUnit.Relative),
                    EndPoint = new Avalonia.RelativePoint(0, 1, Avalonia.RelativeUnit.Relative),
                    GradientStops =
                    {
                        new GradientStop(face, 0),
                        new GradientStop(Color.FromArgb((byte)Math.Round(0.82 * 255), face.R, face.G, face.B), 1),
                    },
                };
            }
        }

        /// <summary>Sheen across the top of a meter's glass: MeterGlass to clear.</summary>
        public static IBrush MeterSheen => new LinearGradientBrush
        {
            StartPoint = new Avalonia.RelativePoint(0, 0, Avalonia.RelativeUnit.Relative),
            EndPoint = new Avalonia.RelativePoint(0, 1, Avalonia.RelativeUnit.Relative),
            GradientStops =
            {
                new GradientStop(Color.FromArgb((byte)Math.Round(0.16 * 255), 255, 255, 255), 0),
                new GradientStop(Color.FromArgb(0, 255, 255, 255), 1),
            },
        };
    }

    // ---------------------------------------------------------------------
    // Type — hardware labels are condensed with wide tracking, like silkscreen
    // printing on a cassette deck. Body copy stays plain so long transcripts
    // remain readable.
    // ---------------------------------------------------------------------
    public sealed record TypeStyle(
        double Size, FontWeight Weight, double Tracking, bool Uppercase,
        double LineSpacing = 0, bool Condensed = false);

    /// <summary>
    /// Windows font stacks. Bahnschrift ships with Windows 10 1709 and later
    /// and is the only condensed grotesque that is reliably present, which is
    /// what makes the deck labels read as silkscreen rather than UI chrome.
    /// Segoe UI is the fallback everywhere.
    /// </summary>
    public static class F
    {
        public static readonly FontFamily Hardware =
            new("Bahnschrift SemiCondensed, Bahnschrift Condensed, Bahnschrift, Segoe UI, "
                // Linux: a narrow grotesque where there is one, so the deck's
                // silkscreen labels keep the Mac's proportions and don't clip.
                + "Roboto Condensed, Ubuntu Condensed, Liberation Sans Narrow, Nimbus Sans Narrow, DejaVu Sans Condensed");
        public static readonly FontFamily Ui =
            new("Segoe UI Variable Text, Segoe UI");
    }

    public static class T
    {
        /// <summary>"UFLOW" in the window title bar.</summary>
        public static readonly TypeStyle Wordmark = new(14, FontWeight.SemiBold, 5.5, true);
        /// <summary>"TRANSPORT", "LEVEL", "COUNTER" — silkscreened module labels.</summary>
        public static readonly TypeStyle Hardware = new(9.5, FontWeight.Medium, 2.2, true, Condensed: true);
        /// <summary>"MIC", "MIN", "SEC", "REC" — the smallest deck labels.</summary>
        public static readonly TypeStyle HardwareSm = new(8, FontWeight.Medium, 1.4, true, Condensed: true);
        /// <summary>"TRANSCRIPTIONS" / "DICTIONARY" tabs.</summary>
        public static readonly TypeStyle Tab = new(11.5, FontWeight.SemiBold, 1.3, true);
        /// <summary>Engine label, "CORRECTED".</summary>
        public static readonly TypeStyle Meta = new(11, FontWeight.SemiBold, 0.7, true);
        /// <summary>Transcript body copy.</summary>
        public static readonly TypeStyle Body = new(13, FontWeight.Normal, 0, false, 4);
        /// <summary>Dictionary term / replacement text.</summary>
        public static readonly TypeStyle Term = new(13, FontWeight.Medium, 0, false);
        /// <summary>"3:19PM" — timestamps and inline figures.</summary>
        public static readonly TypeStyle Caption = new(10.5, FontWeight.Medium, 0.5, false);
        /// <summary>"5 RECORDINGS", "11 ENTRIES" — the count in a list footer.</summary>
        public static readonly TypeStyle Count = new(10.5, FontWeight.Medium, 1.0, true);
        /// <summary>"COPY", "+ ADD", "DELETE ALL", "EDIT", "OFF".</summary>
        public static readonly TypeStyle Button = new(10.5, FontWeight.SemiBold, 1.0, true);
        /// <summary>"TERM" / "FIX" type badges.</summary>
        public static readonly TypeStyle Micro = new(9, FontWeight.Medium, 1.6, true, Condensed: true);
        /// <summary>Model plate text under the nameplate.</summary>
        public static readonly TypeStyle Plate = new(7.5, FontWeight.Medium, 1.2, true, Condensed: true);

        // Counter digits are drawn as seven-segment shapes, not glyphs.
        public const double LedDigitHeight = 34;
        public const double LedDigitWidth = 20;
        public const double LedSegment = 4;
    }

    /// <summary>Shadows and glows (the Mac's Tok.Sh).</summary>
    public static class Sh
    {
        /// <summary>One drop shadow: colour, blur radius and offset, as on the Mac.</summary>
        public sealed record Style(Color Color, double Radius, double X, double Y)
        {
            public BoxShadows ToBoxShadows() => new(new BoxShadow
            {
                Color = Color, Blur = Radius, OffsetX = X, OffsetY = Y,
            });

            public static implicit operator BoxShadows(Style? s) => s is null ? default : s.ToBoxShadows();
        }

        private static Color Ink(double opacity)
        {
            var c = Dyn(0x2B2018, 0x000000);
            return Color.FromArgb((byte)Math.Round(opacity * 255), c.R, c.G, c.B);
        }

        /// <summary>List rows and cards.</summary>
        public static Style Card => new(Ink(0.06), 2, 0, 1);
        /// <summary>A raised hardware key at rest.</summary>
        public static Style Raised => new(Ink(0.22), 4, 0, 2);
        /// <summary>The chassis dropping onto the screen area.</summary>
        public static Style Deck => new(Ink(0.18), 10, 0, 3);
        /// <summary>Menus, the add/edit sheet.</summary>
        public static Style Popover => new(Ink(0.25), 20, 0, 6);
        /// <summary>Inset depth for wells and pressed keys (an inner shadow).</summary>
        public const double WellRadius = 3;
        public static Color WellColor => Ink(0.25);

        public const double LedGlowRadius = 6;
        public const double LedGlowOpacity = 0.55;

        /// <summary>The halo round a lit LED lamp or switch knob.</summary>
        public static BoxShadows LedGlow
        {
            get
            {
                var c = ((SolidColorBrush)C.LedLamp).Color;
                return new BoxShadows(new BoxShadow
                {
                    Blur = LedGlowRadius,
                    Color = Color.FromArgb((byte)(LedGlowOpacity * 255), c.R, c.G, c.B),
                });
            }
        }
    }

    /// <summary>2pt base grid.</summary>
    public static class S
    {
        public const double S2 = 2, S4 = 4, S6 = 6, S8 = 8, S12 = 12,
                            S16 = 16, S20 = 20, S24 = 24, S32 = 32, S40 = 40;
    }

    public static class R
    {
        public const double Chip = 2;     // correction chips, TERM/FIX badges
        public const double Panel = 4;    // deck modules, LED window
        public const double Card = 6;     // list rows, transport buttons
        public const double Control = 8;  // search field, tabs
        public const double Deck = 12;    // window / chassis outer
        public const double Pill = 999;
    }

    public static class W
    {
        public const double Hairline = 1;
        public const double Medium = 1.5;
        public const double Bezel = 2;
        public const double Focus = 2;
        public const double MeterNeedle = 1.5;
        public const double MeterTick = 1;
    }

    public static class M
    {
        /// <summary>Key press / level-trace easing: ease-out over 70 ms.</summary>
        public const double Press = 0.07;
        /// <summary>Hover and focus changes: ease-out over 140 ms.</summary>
        public const double Hover = 0.14;
        /// <summary>The recorder bar's fade in and out (HUDPanel's 0.12 s).</summary>
        public const double HudFade = 0.12;

        /// <summary>REC lamp blink period while recording (seconds).</summary>
        public const double LampBlink = 1.1;

        // VU ballistics. A real meter is not a linear follower: it snaps toward
        // a peak and falls back slowly. These are the calibration knobs — raise
        // NeedleRelease for a lazier needle, lower NeedleAttack for a twitchier
        // one. Do not "simplify" these into one constant; the asymmetry is the
        // whole point and it is tuned by ear.
        public const double NeedleAttack = 0.045;
        public const double NeedleRelease = 0.32;
        public const double NeedleRefreshHz = 60;
    }

    /// <summary>Fixed hardware geometry.</summary>
    public static class L
    {
        public const double WindowMinWidth = 980;
        public const double WindowMinHeight = 620;
        public const double DeckHeight = 200;
        public const double NamePlateHeight = 34;
        public const double TabStripHeight = 44;
        public const double SearchHeight = 36;
        public const double FooterHeight = 34;
        public const double RowMinHeight = 44;
        public const double LogoMarkSize = 72;
        /// <summary>The round speakers either side of the deck.</summary>
        public const double SpeakerDiameter = 268;
        /// <summary>The badge carries its own margin; this shifts it left to compensate.</summary>
        public const double NamePlateNudge = -8;
        /// <summary>Window content inset left and right: room for the speakers to show.</summary>
        public const double SideInset = 72;

        // The floating recorder bar shown while dictating into another app.
        /// <summary>Room for the language caption beside a full MM:SS readout.
        /// (The Mac's older screenshots show the 276 pt bar with a REC caption.)</summary>
        public const double HudWidth = 300;
        public const double HudHeight = 38;
        public const int HudBarCount = 28;
        public const double HudBarWidth = 2.5;
        public const double HudWaveHeight = 18;
        /// <summary>Gap between the bar and the bottom of the work area.</summary>
        public const double HudBottomInset = 32;
    }

    /// <summary>
    /// Applies a full type token — size, weight, tracking and casing together —
    /// so no component sets any of them individually.
    /// </summary>
    public static Avalonia.Controls.TextBlock Text(string text, TypeStyle style, IBrush? brush = null)
    {
        var tb = new Avalonia.Controls.TextBlock
        {
            Text = style.Uppercase ? text.ToUpperInvariant() : text,
            FontFamily = style.Condensed ? F.Hardware : F.Ui,
            FontSize = style.Size,
            FontWeight = style.Weight,
            Foreground = brush ?? C.TextPrimary,
        };
        // Avalonia expresses tracking as em-relative letter spacing.
        if (style.Tracking != 0) tb.LetterSpacing = style.Tracking;
        if (style.LineSpacing != 0) tb.LineHeight = style.Size + style.LineSpacing;
        return tb;
    }
}

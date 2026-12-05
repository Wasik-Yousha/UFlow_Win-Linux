using UFlow.Core;

namespace UFlow.Platform.Linux;

/// <summary>Linux evdev key codes (linux/input-event-codes.h) ⇄ <see cref="UKey"/>.
/// Codes are physical positions, named for a US layout.</summary>
internal static class EvdevKeys
{
    public const int KEY_ESC = 1, KEY_BACKSPACE = 14, KEY_TAB = 15, KEY_ENTER = 28, KEY_LEFTCTRL = 29,
        KEY_A = 30, KEY_LEFTSHIFT = 42, KEY_V = 47, KEY_RIGHTSHIFT = 54, KEY_LEFTALT = 56, KEY_SPACE = 57,
        KEY_CAPSLOCK = 58, KEY_F1 = 59, KEY_F11 = 87, KEY_F12 = 88, KEY_RIGHTCTRL = 97, KEY_RIGHTALT = 100,
        KEY_UP = 103, KEY_LEFT = 105, KEY_RIGHT = 106, KEY_DOWN = 108, KEY_INSERT = 110,
        KEY_LEFTMETA = 125, KEY_RIGHTMETA = 126, KEY_F13 = 183;

    // Rows of the US layout by code, for letters.
    private static readonly Dictionary<int, UKey> Map = Build();

    private static Dictionary<int, UKey> Build()
    {
        var m = new Dictionary<int, UKey>
        {
            [KEY_ESC] = UKey.Escape, [KEY_BACKSPACE] = UKey.Backspace, [KEY_TAB] = UKey.Tab,
            [KEY_ENTER] = UKey.Enter, [96] = UKey.Enter,
            [KEY_LEFTCTRL] = UKey.LeftCtrl, [KEY_RIGHTCTRL] = UKey.RightCtrl,
            [KEY_LEFTSHIFT] = UKey.LeftShift, [KEY_RIGHTSHIFT] = UKey.RightShift,
            [KEY_LEFTALT] = UKey.LeftAlt, [KEY_RIGHTALT] = UKey.RightAlt,
            [KEY_LEFTMETA] = UKey.LeftMeta, [KEY_RIGHTMETA] = UKey.RightMeta,
            [KEY_SPACE] = UKey.Space, [KEY_CAPSLOCK] = UKey.CapsLock, [KEY_INSERT] = UKey.Insert,
            [KEY_UP] = UKey.Up, [KEY_DOWN] = UKey.Down, [KEY_LEFT] = UKey.Left, [KEY_RIGHT] = UKey.Right,
            [KEY_F11] = UKey.F11, [KEY_F12] = UKey.F12,
        };
        for (var i = 0; i < 9; i++) m[2 + i] = UKey.D1 + i; // 1..9
        m[11] = UKey.D0;
        for (var i = 0; i < 10; i++) m[KEY_F1 + i] = UKey.F1 + i;
        for (var i = 0; i < 12; i++) m[KEY_F13 + i] = UKey.F13 + i;
        void Row(int first, string letters)
        {
            for (var i = 0; i < letters.Length; i++) m[first + i] = UKey.A + (letters[i] - 'A');
        }
        Row(16, "QWERTYUIOP");
        Row(30, "ASDFGHJKL");
        Row(44, "ZXCVBNM");
        return m;
    }

    private static readonly Dictionary<UKey, int> Reverse =
        Map.GroupBy(kv => kv.Value).ToDictionary(g => g.Key, g => g.Min(kv => kv.Key));

    public static UKey ToUKey(int code) => Map.TryGetValue(code, out var k) ? k : UKey.Other;

    public static int ToCode(UKey k) => Reverse.TryGetValue(k, out var c) ? c : -1;
}

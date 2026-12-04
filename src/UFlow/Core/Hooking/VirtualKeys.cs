using UFlow.Core;

namespace UFlow.Core.Hooking;

/// <summary>Windows virtual-key codes ⇄ <see cref="UKey"/>. The low-level hook
/// reports sided modifier codes (VK_LCONTROL / VK_RCONTROL …) directly.</summary>
internal static class VirtualKeys
{
    /// <summary>The Left Ctrl event Windows synthesizes in front of AltGr
    /// (Right Alt on layouts that have AltGr): its scan code carries 0x200.</summary>
    public static bool IsAltGrCtrl(int vk, uint scanCode) =>
        (vk == 0xA2 || vk == 0x11) && scanCode == 0x21D;

    public static UKey ToUKey(int vk, bool extended) => vk switch
    {
        0xA2 => UKey.LeftCtrl, 0xA3 => UKey.RightCtrl,
        0xA4 => UKey.LeftAlt, 0xA5 => UKey.RightAlt,
        0xA0 => UKey.LeftShift, 0xA1 => UKey.RightShift,
        0x5B => UKey.LeftMeta, 0x5C => UKey.RightMeta,
        // Unsided codes only show up from unusual drivers; the extended bit tells the side.
        0x11 => extended ? UKey.RightCtrl : UKey.LeftCtrl,
        0x12 => extended ? UKey.RightAlt : UKey.LeftAlt,
        0x10 => UKey.LeftShift,
        0x14 => UKey.CapsLock,
        0x20 => UKey.Space, 0x0D => UKey.Enter, 0x09 => UKey.Tab, 0x1B => UKey.Escape,
        0x08 => UKey.Backspace, 0x2D => UKey.Insert,
        >= 0x41 and <= 0x5A => UKey.A + (vk - 0x41),
        >= 0x30 and <= 0x39 => UKey.D0 + (vk - 0x30),
        >= 0x70 and <= 0x87 => UKey.F1 + (vk - 0x70),
        0x25 => UKey.Left, 0x27 => UKey.Right, 0x26 => UKey.Up, 0x28 => UKey.Down,
        _ => UKey.Other,
    };

    public static int FromUKey(UKey k) => k switch
    {
        UKey.LeftCtrl => 0xA2, UKey.RightCtrl => 0xA3,
        UKey.LeftAlt => 0xA4, UKey.RightAlt => 0xA5,
        UKey.LeftShift => 0xA0, UKey.RightShift => 0xA1,
        UKey.LeftMeta => 0x5B, UKey.RightMeta => 0x5C,
        UKey.CapsLock => 0x14,
        UKey.Space => 0x20, UKey.Enter => 0x0D, UKey.Tab => 0x09, UKey.Escape => 0x1B,
        UKey.Backspace => 0x08, UKey.Insert => 0x2D,
        >= UKey.A and <= UKey.Z => 0x41 + (k - UKey.A),
        >= UKey.D0 and <= UKey.D9 => 0x30 + (k - UKey.D0),
        >= UKey.F1 and <= UKey.F24 => 0x70 + (k - UKey.F1),
        UKey.Left => 0x25, UKey.Right => 0x27, UKey.Up => 0x26, UKey.Down => 0x28,
        _ => 0,
    };
}

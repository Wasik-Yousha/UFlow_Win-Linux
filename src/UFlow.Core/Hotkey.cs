using System.Text.Json.Serialization;

namespace UFlow.Core;

/// <summary>
/// Platform-neutral key identity. Each OS layer maps its own codes (Windows
/// virtual keys, Linux evdev codes) onto this, so the hotkey logic and its
/// tests exist once.
/// </summary>
public enum UKey
{
    None = 0,
    // Modifiers. A Left* value in a trigger means "either side" (as on the
    // Mac: a left-hand code accepts both); a Right* value requires that side.
    LeftCtrl, RightCtrl, LeftAlt, RightAlt, LeftShift, RightShift, LeftMeta, RightMeta,
    CapsLock,
    Space, Enter, Tab, Escape, Backspace, Insert,
    A, B, C, D, E, F, G, H, I, J, K, L, M, N, O, P, Q, R, S, T, U, V, W, X, Y, Z,
    D0, D1, D2, D3, D4, D5, D6, D7, D8, D9,
    F1, F2, F3, F4, F5, F6, F7, F8, F9, F10, F11, F12,
    F13, F14, F15, F16, F17, F18, F19, F20, F21, F22, F23, F24,
    Left, Right, Up, Down,
    /// <summary>Any key UFlow has no name for. Still cancels a pending hold.</summary>
    Other,
}

public static class UKeys
{
    public static bool IsModifier(UKey k) => k is >= UKey.LeftCtrl and <= UKey.RightMeta;

    public static bool IsFunctionKey(UKey k) => k is >= UKey.F1 and <= UKey.F24;

    /// <summary>The left-hand twin, which in a trigger means "either side".</summary>
    public static UKey EitherSide(UKey k) => k switch
    {
        UKey.RightCtrl => UKey.LeftCtrl,
        UKey.RightAlt => UKey.LeftAlt,
        UKey.RightShift => UKey.LeftShift,
        UKey.RightMeta => UKey.LeftMeta,
        _ => k,
    };

    public static string Name(UKey k) => k switch
    {
        UKey.LeftCtrl => "Ctrl",
        UKey.RightCtrl => "Right Ctrl",
        UKey.LeftAlt => "Alt",
        UKey.RightAlt => "Right Alt",
        UKey.LeftShift => "Shift",
        UKey.RightShift => "Right Shift",
        UKey.LeftMeta => OperatingSystem.IsWindows() ? "Win" : "Super",
        UKey.RightMeta => OperatingSystem.IsWindows() ? "Right Win" : "Right Super",
        UKey.CapsLock => "Caps Lock",
        >= UKey.D0 and <= UKey.D9 => ((int)(k - UKey.D0)).ToString(),
        UKey.Left => "←",
        UKey.Right => "→",
        UKey.Up => "↑",
        UKey.Down => "↓",
        _ => k.ToString(),
    };
}

/// <summary>Hold: talk while the keys are down (the Mac default). Toggle: press
/// once to start, again to stop — only offered when the trigger has a key.</summary>
public enum HotkeyMode { Hold, Toggle }

/// <summary>
/// The push-to-talk combination: modifier keys held, optionally plus one more
/// key. Default is Right Ctrl held alone, the closest PC twin of the Mac's
/// "hold Fn": a key that types nothing on its own.
/// </summary>
public sealed record HotkeyTrigger
{
    public IReadOnlyList<UKey> Modifiers { get; init; } = new[] { UKey.RightCtrl };
    public UKey? Key { get; init; }

    [JsonIgnore]
    public bool IsModifierOnly => Key is null;

    public static HotkeyTrigger Default { get; } = new();

    public static HotkeyTrigger Of(params UKey[] keys)
    {
        var mods = keys.Where(UKeys.IsModifier).ToArray();
        var other = keys.Where(k => !UKeys.IsModifier(k)).Cast<UKey?>().FirstOrDefault();
        return new HotkeyTrigger { Modifiers = mods, Key = other };
    }

    public string DisplayName
    {
        get
        {
            var parts = Modifiers.OrderBy(m => (int)UKeys.EitherSide(m)).Select(UKeys.Name).ToList();
            if (Key is { } k) parts.Add(UKeys.Name(k));
            return parts.Count == 0 ? "Nothing" : string.Join(" + ", parts);
        }
    }

    /// <summary>Why this combination can't be a hotkey, or null when it can.</summary>
    public string? Problem
    {
        get
        {
            if (Modifiers.Count == 0)
            {
                if (Key is not { } key) return "Press a key.";
                return UKeys.IsFunctionKey(key) ? null
                    : "A key on its own would stop it from typing. Hold Ctrl, Alt or Super with it, or use an F key.";
            }
            if (Key is { } k2 && !UKeys.IsFunctionKey(k2) && k2 != UKey.Space &&
                Modifiers.All(m => UKeys.EitherSide(m) == UKey.LeftShift))
                return "Shift with that key types a capital. Add Ctrl, Alt or Super.";
            return null;
        }
    }

    public bool Equals(HotkeyTrigger? other) =>
        other is not null && Key == other.Key &&
        Modifiers.ToHashSet().SetEquals(other.Modifiers);

    public override int GetHashCode() =>
        HashCode.Combine(Key, Modifiers.Aggregate(0, (h, m) => h ^ (1 << (int)m)));

    /// <summary>What Settings → Hold offers. Anything else can be recorded.</summary>
    public static IReadOnlyList<UKey[]> HoldChoices { get; } = new[]
    {
        new[] { UKey.RightCtrl }, new[] { UKey.RightAlt }, new[] { UKey.RightShift }, new[] { UKey.RightMeta },
        new[] { UKey.LeftCtrl }, new[] { UKey.LeftAlt }, new[] { UKey.LeftMeta },
        new[] { UKey.LeftCtrl, UKey.LeftAlt }, new[] { UKey.LeftCtrl, UKey.LeftMeta },
        new[] { UKey.LeftAlt, UKey.LeftMeta }, new[] { UKey.LeftCtrl, UKey.LeftShift },
        Array.Empty<UKey>(), // an F key on its own
    };
}

/// <summary>What the hotkey asks the session to do.</summary>
public enum HotkeySignal : byte
{
    /// <summary>Modifiers went down and a hold may follow: open the mic now so
    /// the first word isn't lost to the hold delay.</summary>
    Arm,
    /// <summary>It was a tap or a shortcut (Ctrl+C), not a hold: drop the audio.</summary>
    Disarm,
    /// <summary>Hold confirmed / chord pressed: recording.</summary>
    Start,
    /// <summary>Keys released: stop and transcribe.</summary>
    Stop,
    /// <summary>Toggle mode: start if idle, stop if recording.</summary>
    Toggle,
}

/// <summary>Decision for one keyboard event.</summary>
public enum HookAction { PassThrough, Consume }

/// <summary>
/// Push-to-talk edge detection, ported from the macOS HotkeyManager:
///  - Modifiers alone fire after <see cref="HoldDelay"/>, so a quick tap stays
///    the system's and typing a shortcut (Ctrl+C) cancels the pending hold.
///    The mic is armed on the down edge so no words are lost to the delay.
///  - With a key, the chord fires at once and that key is consumed (where the
///    OS allows it) so it never types into the focused app.
///  - Everything else, and all injected input, passes through.
///
/// Pure and single-threaded: callers serialize OnKey / OnHoldTimer. The hold
/// timer is driven from outside (<see cref="HoldTimerRequested"/>), which is
/// what makes this testable without sleeping.
/// </summary>
public sealed class HotkeyMachine
{
    public static readonly TimeSpan HoldDelay = TimeSpan.FromMilliseconds(300);

    private readonly HashSet<UKey> _pressedModifiers = new();
    private HotkeyTrigger _trigger;
    private HotkeyMode _mode;
    private bool _modifierDown;
    private bool _triggerKeyDown;
    private bool _active;
    private bool _holdPending;
    private int _holdGeneration;

    public HotkeyMachine(HotkeyTrigger? trigger = null, HotkeyMode mode = HotkeyMode.Hold)
    {
        _trigger = trigger ?? HotkeyTrigger.Default;
        _mode = EffectiveMode(_trigger, mode);
    }

    public event Action<HotkeySignal>? Signal;

    /// <summary>Call <see cref="OnHoldTimer"/> with this generation after HoldDelay.</summary>
    public event Action<int>? HoldTimerRequested;

    public HotkeyTrigger Trigger => _trigger;
    public HotkeyMode Mode => _mode;
    public bool IsActive => _active;
    public bool IsHoldPending => _holdPending;
    /// <summary>Any key of the chord still physically held (paste waits for release).</summary>
    public bool AnyChordKeyHeld => _modifierDown || _triggerKeyDown;

    /// <summary>Is this physical modifier held (any side when given a Left* key)?</summary>
    public bool IsHeld(UKey m) => m switch
    {
        UKey.LeftCtrl => _pressedModifiers.Contains(UKey.LeftCtrl) || _pressedModifiers.Contains(UKey.RightCtrl),
        UKey.LeftAlt => _pressedModifiers.Contains(UKey.LeftAlt) || _pressedModifiers.Contains(UKey.RightAlt),
        UKey.LeftShift => _pressedModifiers.Contains(UKey.LeftShift) || _pressedModifiers.Contains(UKey.RightShift),
        UKey.LeftMeta => _pressedModifiers.Contains(UKey.LeftMeta) || _pressedModifiers.Contains(UKey.RightMeta),
        _ => _pressedModifiers.Contains(m),
    };

    public bool AnyModifierHeld => _pressedModifiers.Count > 0;

    /// <summary>Modifiers alone can only be held: a toggle needs a key.</summary>
    public static HotkeyMode EffectiveMode(HotkeyTrigger t, HotkeyMode requested) =>
        t.IsModifierOnly ? HotkeyMode.Hold : requested;

    public void SetTrigger(HotkeyTrigger trigger, HotkeyMode mode)
    {
        var effective = EffectiveMode(trigger, mode);
        if (trigger.Equals(_trigger) && effective == _mode) return;
        _trigger = trigger;
        _mode = effective;
        Reset();
    }

    public HookAction OnKey(UKey key, bool isDown, bool injected = false)
    {
        // Our own paste and any other automation pass straight through.
        if (injected) return HookAction.PassThrough;

        if (UKeys.IsModifier(key))
        {
            if (isDown) _pressedModifiers.Add(key); else _pressedModifiers.Remove(key);
            if (_trigger.Modifiers.Count == 0) return HookAction.PassThrough;
            var held = ModifiersHeld();
            if (held != _modifierDown)
            {
                _modifierDown = held;
                Evaluate();
            }
            // Never swallow modifiers: the system needs them for everything else.
            return HookAction.PassThrough;
        }

        if (isDown)
        {
            // Ctrl+C, Alt+Tab…: the modifiers are doing their normal job, so a
            // pending hold is not a dictation.
            if (_trigger.IsModifierOnly) CancelHold();
            if (_trigger.Key is not { } tk || key != tk) return HookAction.PassThrough;
            // Typing the key normally passes through untouched.
            if (_trigger.Modifiers.Count > 0 && !_modifierDown) return HookAction.PassThrough;
            if (_triggerKeyDown) return HookAction.Consume; // auto-repeat
            _triggerKeyDown = true;
            Evaluate();
            return HookAction.Consume;
        }

        if (_trigger.Key is not { } tk2 || key != tk2 || !_triggerKeyDown) return HookAction.PassThrough;
        _triggerKeyDown = false;
        Evaluate();
        return HookAction.Consume; // its down half was swallowed too
    }

    public void OnHoldTimer(int generation)
    {
        if (!_holdPending || generation != _holdGeneration) return; // stale
        _holdPending = false;
        if (_modifierDown) SetActive(true);
        else Raise(HotkeySignal.Disarm);
    }

    /// <summary>
    /// Releases the platform layer missed (suspend, focus grabs, device
    /// unplugged): it reports the keys it now knows are up through the normal
    /// path, so a recording is transcribed, not dropped.
    /// </summary>
    public void ReconcileReleased(IReadOnlyCollection<UKey> physicallyUp)
    {
        foreach (var k in physicallyUp)
        {
            if (UKeys.IsModifier(k) && _pressedModifiers.Contains(k)) OnKey(k, isDown: false);
            else if (_trigger.Key == k && _triggerKeyDown) OnKey(k, isDown: false);
        }
    }

    /// <summary>Keys the machine believes are held (for the lost-release poller).</summary>
    public IReadOnlyCollection<UKey> BelievedDown()
    {
        var list = _pressedModifiers.ToList();
        if (_triggerKeyDown && _trigger.Key is { } k) list.Add(k);
        return list;
    }

    /// <summary>Forgets every held key. Fires Disarm if a hold was pending.</summary>
    public void Reset()
    {
        CancelHold();
        _pressedModifiers.Clear();
        _modifierDown = false;
        _triggerKeyDown = false;
        _active = false;
    }

    private bool ModifiersHeld()
    {
        foreach (var m in _trigger.Modifiers)
        {
            var ok = m switch
            {
                UKey.LeftCtrl => _pressedModifiers.Contains(UKey.LeftCtrl) || _pressedModifiers.Contains(UKey.RightCtrl),
                UKey.LeftAlt => _pressedModifiers.Contains(UKey.LeftAlt) || _pressedModifiers.Contains(UKey.RightAlt),
                UKey.LeftShift => _pressedModifiers.Contains(UKey.LeftShift) || _pressedModifiers.Contains(UKey.RightShift),
                UKey.LeftMeta => _pressedModifiers.Contains(UKey.LeftMeta) || _pressedModifiers.Contains(UKey.RightMeta),
                _ => _pressedModifiers.Contains(m),
            };
            if (!ok) return false;
        }
        return _trigger.Modifiers.Count > 0;
    }

    private bool ChordDown => _trigger.IsModifierOnly
        ? _modifierDown
        : _triggerKeyDown && (_trigger.Modifiers.Count == 0 || _modifierDown);

    private void Evaluate()
    {
        var down = ChordDown;
        if (_trigger.IsModifierOnly && down && !_active)
        {
            if (_holdPending) return;
            _holdPending = true;
            _holdGeneration++;
            Raise(HotkeySignal.Arm);
            HoldTimerRequested?.Invoke(_holdGeneration);
            return;
        }
        CancelHold();
        SetActive(down);
    }

    private void CancelHold()
    {
        if (!_holdPending) return;
        _holdPending = false;
        Raise(HotkeySignal.Disarm);
    }

    private void SetActive(bool now)
    {
        if (now == _active) return;
        _active = now;
        if (_mode == HotkeyMode.Toggle)
        {
            if (now) Raise(HotkeySignal.Toggle);
        }
        else Raise(now ? HotkeySignal.Start : HotkeySignal.Stop);
    }

    private void Raise(HotkeySignal s)
    {
        try { Signal?.Invoke(s); } catch { /* a handler must never break key handling */ }
    }
}

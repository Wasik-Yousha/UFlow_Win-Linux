namespace UFlow.Core;

/// <summary>Decision for one keyboard event seen by the low-level hook.</summary>
public enum HookAction
{
    /// <summary>Forward the key to the system untouched.</summary>
    PassThrough,
    /// <summary>Swallow the key so no other app ever sees it.</summary>
    Consume,
}

/// <summary>Toggle: one chord starts, the next stops. Hold: recording runs only
/// while the chord is physically held down.</summary>
public enum HotkeyMode { Toggle, Hold }

/// <summary>What a ping on the hook's toggle channel means. Carried as the
/// channel payload so one channel serves both hotkey modes.</summary>
public enum TriggerSignal : byte { Toggle = 0, HoldStart = 1, HoldStop = 2 }

/// <summary>
/// Pure, platform-free state machine for the dictation trigger chord
/// (Right-Ctrl + Y by default, toggle mode).
///
/// Contract rules encoded here:
///  - A FRESH trigger-key DOWN while the modifier is held fires exactly one
///    toggle (or hold-start) and MUST be consumed. Auto-repeat downs of a
///    trigger key that is still held are swallowed (consumed) while the
///    chord is armed so holding the chord cannot type a stream of letters
///    into the target app.
///  - In Hold mode, the matching trigger-key UP that ends an active hold is
///    also consumed, for the same reason: no half of the chord should leak
///    into the target app.
///  - Everything else — plain Y, plain Right-Ctrl, other keys, ALL synthetic
///    (injected) input — passes through untouched.
///  - Edge memory: a second DOWN without an intervening UP is treated as
///    auto-repeat (the low-level hook offers no reliable repeat bit).
/// </summary>
public sealed class TriggerStateMachine
{
    public const int VkRControl = 0xA3;   // VK_RCONTROL
    public const int VkLControl = 0xA2;   // VK_LCONTROL
    public const int VkRMenu = 0xA5;      // VK_RMENU (Right-Alt)
    public const int VkCapital = 0x14;    // VK_CAPITAL
    public const int VkY = 0x59;          // 'Y'

    private readonly int _modifierVk;
    private readonly int _triggerVk;
    private readonly HotkeyMode _mode;

    private bool _modifierDown;
    private bool _triggerSeenDownWithoutUp;
    private bool _holdActive;

    /// <summary>Raised on the caller's thread when the chord was completed (Toggle mode only).</summary>
    public event Action? ToggleRequested;

    /// <summary>Raised when the chord is pressed down (Hold mode only).</summary>
    public event Action? HoldStarted;

    /// <summary>Raised when the chord is released after a hold-start (Hold mode only).</summary>
    public event Action? HoldStopped;

    public TriggerStateMachine(int modifierVk = VkRControl, int triggerVk = VkY, HotkeyMode mode = HotkeyMode.Toggle)
    {
        _modifierVk = modifierVk;
        _triggerVk = triggerVk;
        _mode = mode;
    }

    public bool ModifierDown => _modifierDown;

    /// <summary>The virtual key acting as the chord's modifier (e.g. Right-Ctrl).</summary>
    public int ModifierVirtualKey => _modifierVk;

    /// <summary>True when <paramref name="virtualKey"/> is the configured modifier.</summary>
    public bool IsModifier(int virtualKey) => virtualKey == _modifierVk;

    /// <summary>
    /// Feed one keyboard event. Returns whether the hook should consume it.
    /// Must stay allocation-free and fast: it runs inside the hook callback.
    /// </summary>
    public HookAction OnKey(int virtualKey, bool isDown, bool injected)
    {
        // Never react to, or consume, synthetic input (our own Ctrl+V paste,
        // other automation tools, remote-desktop injection...). Prevents
        // feedback loops and respects "pass everything else through".
        if (injected)
            return HookAction.PassThrough;

        if (virtualKey == _modifierVk)
        {
            _modifierDown = isDown;
            return HookAction.PassThrough; // modifier alone is never stolen
        }

        if (virtualKey != _triggerVk)
            return HookAction.PassThrough;

        if (!isDown)
        {
            // Key-up ends the "held" bookkeeping.
            _triggerSeenDownWithoutUp = false;
            if (_holdActive)
            {
                _holdActive = false;
                HoldStopped?.Invoke();
                return HookAction.Consume; // matches the swallowed down half
            }
            return HookAction.PassThrough;
        }

        // Trigger key DOWN:
        if (_triggerSeenDownWithoutUp)
        {
            // Auto-repeat of an already-held Y. Swallow only while the chord
            // is armed, otherwise ordinary typing must feel untouched.
            return _modifierDown ? HookAction.Consume : HookAction.PassThrough;
        }

        _triggerSeenDownWithoutUp = true;

        if (_modifierDown)
        {
            if (_mode == HotkeyMode.Hold)
            {
                _holdActive = true;
                HoldStarted?.Invoke();
            }
            else
            {
                ToggleRequested?.Invoke();
            }
            return HookAction.Consume;
        }

        return HookAction.PassThrough; // plain Y typing
    }

    /// <summary>
    /// Heal stale modifier state after missed events (hook timeout, focus
    /// loss). The platform layer calls this with GetAsyncKeyState truth before
    /// forwarding trigger-key events.
    /// </summary>
    public void ResyncModifier(bool physicallyDown) => _modifierDown = physicallyDown;
}

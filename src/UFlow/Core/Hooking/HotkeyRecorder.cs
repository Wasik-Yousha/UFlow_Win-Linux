using UFlow.Core;

namespace UFlow.Core.Hooking;

/// <summary>How a Settings → Record a shortcut… attempt ended.</summary>
public sealed record HotkeyRecordResult(HotkeyTrigger? Trigger, string? Problem)
{
    public bool Cancelled => Trigger is null && Problem is null;
}

/// <summary>
/// Listens for the next shortcut pressed, ported from the Mac's
/// HotkeyManager recording mode:
///  - modifiers pressed and all let go: a modifier-only hold (Right Ctrl);
///  - a key pressed with or without modifiers: that chord, and the key (down
///    and up) is swallowed where the OS allows it;
///  - Esc with nothing held: cancelled;
///  - a combination <see cref="HotkeyTrigger.Problem"/> refuses: rejected with
///    the reason.
///
/// Pure and single-threaded: <see cref="HotkeyService"/> calls it on the key
/// thread under its lock. It stays installed after finishing until the
/// recorded key comes back up (<see cref="CanUninstall"/>), so neither the
/// release nor an auto-repeat reaches the hotkey machine and starts a
/// dictation with the shortcut just recorded.
/// </summary>
public sealed class HotkeyRecorder
{
    private readonly List<UKey> _pressed = new();
    private readonly HashSet<UKey> _held = new();
    private UKey? _swallowUntilUp;

    public HotkeyRecordResult? Result { get; private set; }

    /// <summary>Finished, and no swallowed key is still down.</summary>
    public bool CanUninstall => Result is not null && _swallowUntilUp is null;

    /// <summary>Raised once, on the key thread, when the attempt ends.</summary>
    public event Action<HotkeyRecordResult>? Finished;

    public HookAction OnKey(UKey key, bool isDown)
    {
        if (Result is not null)
        {
            // Finished: eat the recorded key until it is released, auto-repeat included.
            if (_swallowUntilUp != key) return HookAction.PassThrough;
            if (!isDown) _swallowUntilUp = null;
            return HookAction.Consume;
        }

        if (UKeys.IsModifier(key))
        {
            if (isDown)
            {
                _held.Add(key);
                if (!_pressed.Contains(key)) _pressed.Add(key);
            }
            else
            {
                _held.Remove(key);
                if (_held.Count == 0 && _pressed.Count > 0)
                    Finish(new HotkeyTrigger { Modifiers = _pressed.ToArray() });
            }
            // Modifiers are never swallowed: the system needs to see them let go.
            return HookAction.PassThrough;
        }

        // The release of a key that was already down when recording began.
        if (!isDown) return HookAction.PassThrough;

        _swallowUntilUp = key;
        if (key == UKey.Escape && _held.Count == 0)
        {
            Complete(new HotkeyRecordResult(null, null));
            return HookAction.Consume;
        }
        if (key == UKey.Other)
        {
            Complete(new HotkeyRecordResult(null,
                "UFlow can't use that key. Try a letter, a number, an F key or an arrow."));
            return HookAction.Consume;
        }

        var modifiers = _pressed.Where(_held.Contains).ToArray();
        Finish(new HotkeyTrigger { Modifiers = modifiers, Key = key });
        return HookAction.Consume;
    }

    /// <summary>Ends the attempt from the UI (Cancel, leaving the page).</summary>
    public void Cancel()
    {
        if (Result is null) Complete(new HotkeyRecordResult(null, null));
        _swallowUntilUp = null;
    }

    private void Finish(HotkeyTrigger candidate) =>
        Complete(candidate.Problem is { } problem
            ? new HotkeyRecordResult(null, problem)
            : new HotkeyRecordResult(candidate, null));

    private void Complete(HotkeyRecordResult result)
    {
        Result = result;
        try { Finished?.Invoke(result); } catch { /* the UI must never break key handling */ }
    }
}

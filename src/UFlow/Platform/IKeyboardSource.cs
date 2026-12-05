using UFlow.Core;

namespace UFlow.Platform;

/// <summary>
/// Where key events come from: a WH_KEYBOARD_LL hook on Windows, evdev on
/// Linux. The source maps its own codes to <see cref="UKey"/> and asks the
/// callback whether to swallow each event (sources that can't swallow ignore
/// the answer).
/// </summary>
public interface IKeyboardSource : IDisposable
{
    /// <summary>Called on the source's own thread. Must return fast.</summary>
    void Start(Func<UKey, bool, bool, HookAction> onKey);

    /// <summary>Install failed (no permission, no keyboard). The agent stays up.</summary>
    event Action<string>? StartFailed;

    /// <summary>True when this source can stop a key reaching the focused app.</summary>
    bool CanSwallow { get; }

    /// <summary>Of <paramref name="keys"/>, the ones the hardware says are up
    /// right now; null when the platform can't tell.</summary>
    IReadOnlyCollection<UKey>? PhysicallyUp(IReadOnlyCollection<UKey> keys);

    /// <summary>A dictation just started (or toggled) from the keyboard while
    /// the chord is held. Called under the hotkey lock: must return fast.
    /// Windows uses it to keep the Alt or Win release from opening a menu.</summary>
    void ChordEngaged() { }
}

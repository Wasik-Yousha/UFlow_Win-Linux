using System.Threading.Channels;
using UFlow.Core;
using UFlow.Platform;

namespace UFlow.Core.Hooking;

/// <summary>
/// Runs the <see cref="HotkeyMachine"/> against a platform key source: owns
/// the lock that serializes key events and timers, the hold-delay timer, and
/// the lost-release poller. Signals go out on a channel so the key thread
/// never waits on the session.
/// </summary>
public sealed class HotkeyService : IDisposable
{
    private readonly object _gate = new();
    private readonly HotkeyMachine _machine;
    private readonly IKeyboardSource _source;
    private readonly Channel<byte> _signals = Channel.CreateUnbounded<byte>(
        new UnboundedChannelOptions { SingleReader = true });
    private readonly Timer _poller;
    private bool _pollerOn;
    private bool _chordHeld;

    public HotkeyService(IKeyboardSource source, HotkeyTrigger trigger, HotkeyMode mode)
    {
        _source = source;
        _machine = new HotkeyMachine(trigger, mode);
        _machine.Signal += s =>
        {
            _signals.Writer.TryWrite((byte)s);
            UpdatePoller();
            if (s is HotkeySignal.Start or HotkeySignal.Toggle) _source.ChordEngaged();
        };
        _machine.HoldTimerRequested += gen =>
            _ = Task.Delay(HotkeyMachine.HoldDelay).ContinueWith(_ =>
            {
                bool? held;
                lock (_gate) { _machine.OnHoldTimer(gen); held = TakeHeldChange(); }
                RaiseHeld(held);
            });
        _poller = new Timer(_ => Poll(), null, Timeout.Infinite, Timeout.Infinite);
        source.StartFailed += r => StartFailed?.Invoke(r);
    }

    /// <summary>One <see cref="HotkeySignal"/> per byte.</summary>
    public ChannelReader<byte> Signals => _signals.Reader;

    public event Action<string>? StartFailed;

    /// <summary>Ctrl+Alt+V: paste the last dictation again (the Mac's ⌃⌥V),
    /// for when an app swallowed the paste. Raised off the key thread.</summary>
    public event Action? RepasteRequested;
    private bool _repasteKeyDown;

    /// <summary>
    /// True while UFlow sees the current shortcut held (from the first press of
    /// a modifier-only hold, before the hold delay confirms it), false when it
    /// is let go or turns out to be an ordinary shortcut such as Ctrl+C. Drives
    /// the Settings → Test lamp. Raised on the key thread, outside the lock:
    /// marshal to the UI thread.
    /// </summary>
    public event Action<bool>? ChordHeldChanged;

    /// <summary>The last value <see cref="ChordHeldChanged"/> reported.</summary>
    public bool ChordHeld { get { lock (_gate) return _chordHeld; } }

    /// <summary>Raised on the key thread for every key while a recording of
    /// a new shortcut is in progress (Settings → Record a shortcut).</summary>
    private Func<UKey, bool, HookAction>? _recorder;

    public HotkeyTrigger Trigger { get { lock (_gate) return _machine.Trigger; } }
    public HotkeyMode Mode { get { lock (_gate) return _machine.Mode; } }
    public bool CanSwallow => _source.CanSwallow;

    public void Start() => _source.Start(OnKey);

    public void SetTrigger(HotkeyTrigger trigger, HotkeyMode mode)
    {
        bool? held;
        lock (_gate) { _machine.SetTrigger(trigger, mode); held = TakeHeldChange(); }
        RaiseHeld(held);
        Log.Info("hotkey", $"trigger={trigger.DisplayName} mode={HotkeyMachine.EffectiveMode(trigger, mode)}");
    }

    /// <summary>Routes raw keys to <paramref name="recorder"/> instead of the
    /// machine until it is cleared with null.</summary>
    public void SetRecorder(Func<UKey, bool, HookAction>? recorder)
    {
        bool? held;
        lock (_gate)
        {
            _recorder = recorder;
            _machine.Reset();
            held = TakeHeldChange();
        }
        RaiseHeld(held);
    }

    /// <summary>Waits (bounded) until the chord's keys are let go, so a paste
    /// isn't combined with a still-held Ctrl or Alt.</summary>
    public async Task WaitForChordReleaseAsync(TimeSpan max)
    {
        var until = DateTime.UtcNow + max;
        while (DateTime.UtcNow < until)
        {
            lock (_gate) { if (!_machine.AnyChordKeyHeld) return; }
            await Task.Delay(15);
        }
    }

    /// <summary>Waits (bounded) until no modifier is held at all.</summary>
    public async Task WaitForModifiersReleaseAsync(TimeSpan max)
    {
        var until = DateTime.UtcNow + max;
        while (DateTime.UtcNow < until)
        {
            lock (_gate) { if (!_machine.AnyModifierHeld) return; }
            await Task.Delay(15);
        }
    }

    /// <summary>A session ended: forget held keys in case a release was lost.</summary>
    public void ResetChord()
    {
        bool? held;
        lock (_gate)
        {
            if (!_machine.IsActive && !_machine.IsHoldPending) return;
            // Keys genuinely still down will re-arm on their next press.
            var up = _source.PhysicallyUp(_machine.BelievedDown());
            if (up is not null) _machine.ReconcileReleased(up);
            held = TakeHeldChange();
        }
        RaiseHeld(held);
    }

    private HookAction OnKey(UKey key, bool down, bool injected)
    {
        HookAction action;
        bool? held;
        lock (_gate)
        {
            if (_recorder is { } r && !injected) return r(key, down);
            action = OnKeyLocked(key, down, injected);
            held = TakeHeldChange();
        }
        RaiseHeld(held);
        return action;
    }

    private HookAction OnKeyLocked(UKey key, bool down, bool injected)
    {
        if (!injected && key == UKey.V)
        {
            if (down && !_repasteKeyDown && _machine.IsHeld(UKey.LeftCtrl) && _machine.IsHeld(UKey.LeftAlt)
                && !_machine.IsHeld(UKey.LeftShift) && !_machine.IsHeld(UKey.LeftMeta))
            {
                _repasteKeyDown = true;
                _machine.OnKey(key, down, injected); // still cancels a pending hold
                ThreadPool.QueueUserWorkItem(_ => RepasteRequested?.Invoke());
                return HookAction.Consume;
            }
            if (_repasteKeyDown)
            {
                if (!down) _repasteKeyDown = false;
                return HookAction.Consume; // its repeat and release
            }
        }
        return _machine.OnKey(key, down, injected);
    }

    /// <summary>Called with <see cref="_gate"/> held after anything that can
    /// move the machine: the new held state if it changed, else null.</summary>
    private bool? TakeHeldChange()
    {
        var now = _machine.IsActive || _machine.IsHoldPending;
        if (now == _chordHeld) return null;
        _chordHeld = now;
        return now;
    }

    private void RaiseHeld(bool? held)
    {
        if (held is not { } h) return;
        try { ChordHeldChanged?.Invoke(h); } catch { /* a lamp must never break key handling */ }
    }

    private void UpdatePoller()
    {
        // Called with _gate held (from a machine event).
        var want = _machine.IsActive || _machine.IsHoldPending;
        if (want == _pollerOn) return;
        _pollerOn = want;
        _poller.Change(want ? 100 : Timeout.Infinite, want ? 100 : Timeout.Infinite);
    }

    /// <summary>
    /// The source can miss a release (suspend mid-hold, a device unplugged,
    /// another hook timing out). While a chord is believed down the real key
    /// state is checked and a missed release is replayed through the normal
    /// path, so the recording is transcribed instead of running forever.
    /// </summary>
    private void Poll()
    {
        bool? held = null;
        try
        {
            lock (_gate)
            {
                if (!_machine.IsActive && !_machine.IsHoldPending) return;
                var believed = _machine.BelievedDown();
                if (believed.Count == 0) return;
                var up = _source.PhysicallyUp(believed);
                if (up is { Count: > 0 })
                {
                    Log.Info("hotkey", $"recovered {up.Count} missed key release(s)");
                    _machine.ReconcileReleased(up);
                    held = TakeHeldChange();
                }
            }
        }
        catch (Exception ex) { Log.Warn("hotkey", $"poll failed: {ex.GetType().Name}"); }
        RaiseHeld(held);
    }

    public void Dispose()
    {
        _poller.Dispose();
        _source.Dispose();
    }
}

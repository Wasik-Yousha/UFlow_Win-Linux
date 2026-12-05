namespace UFlow.Core;

/// <summary>
/// Feeds synthetic key events through the real <see cref="HotkeyMachine"/>
/// and checks the edges it fires. Shared by `--self-check` and the unit tests.
/// </summary>
public static class HotkeySelfTest
{
    private sealed class Probe
    {
        public readonly HotkeyMachine M;
        public readonly List<HotkeySignal> Seen = new();
        public int LastTimer;
        public Probe(HotkeyTrigger t, HotkeyMode mode = HotkeyMode.Hold)
        {
            M = new HotkeyMachine(t, mode);
            M.Signal += Seen.Add;
            M.HoldTimerRequested += g => LastTimer = g;
        }
        public HookAction Key(UKey k, bool down, bool injected = false) => M.OnKey(k, down, injected);
        public void Elapse() => M.OnHoldTimer(LastTimer);
        public bool Saw(params HotkeySignal[] s) => Seen.SequenceEqual(s);
    }

    public static IEnumerable<(string, bool)> Cases()
    {
        // Right Ctrl alone: arm on press, start after the delay, stop on release.
        var p = new Probe(HotkeyTrigger.Default);
        p.Key(UKey.RightCtrl, true);
        var armed = p.Saw(HotkeySignal.Arm);
        p.Elapse();
        p.Key(UKey.RightCtrl, false);
        yield return ("hold Right Ctrl: arm, start, stop",
            armed && p.Saw(HotkeySignal.Arm, HotkeySignal.Start, HotkeySignal.Stop));

        // Quick tap: armed then disarmed, never started.
        p = new Probe(HotkeyTrigger.Default);
        p.Key(UKey.RightCtrl, true);
        p.Key(UKey.RightCtrl, false);
        p.Elapse(); // the timer fires late: must be a no-op
        yield return ("quick tap is not a dictation", p.Saw(HotkeySignal.Arm, HotkeySignal.Disarm));

        // Ctrl+C is the modifier doing its normal job.
        p = new Probe(HotkeyTrigger.Default);
        p.Key(UKey.RightCtrl, true);
        var cPass = p.Key(UKey.C, true) == HookAction.PassThrough;
        p.Key(UKey.C, false);
        p.Elapse();
        p.Key(UKey.RightCtrl, false);
        yield return ("Right Ctrl + C cancels the hold and passes C through",
            cPass && p.Saw(HotkeySignal.Arm, HotkeySignal.Disarm));

        // A key pressed AFTER recording started doesn't stop it.
        p = new Probe(HotkeyTrigger.Default);
        p.Key(UKey.RightCtrl, true); p.Elapse();
        p.Key(UKey.A, true); p.Key(UKey.A, false);
        yield return ("other keys during a recording don't cancel it", p.M.IsActive);

        // Right-hand trigger ignores the left key; Ctrl (either side) accepts both.
        p = new Probe(HotkeyTrigger.Default);
        p.Key(UKey.LeftCtrl, true);
        yield return ("Right Ctrl trigger ignores Left Ctrl", p.Seen.Count == 0);
        p = new Probe(HotkeyTrigger.Of(UKey.LeftCtrl));
        p.Key(UKey.RightCtrl, true);
        yield return ("Ctrl trigger accepts either side", p.Saw(HotkeySignal.Arm));

        // Two modifiers: both must be held.
        p = new Probe(HotkeyTrigger.Of(UKey.LeftCtrl, UKey.LeftAlt));
        p.Key(UKey.LeftCtrl, true);
        var none = p.Seen.Count == 0;
        p.Key(UKey.LeftAlt, true); p.Elapse();
        p.Key(UKey.LeftCtrl, false);
        yield return ("Ctrl + Alt: both held to start, either released stops",
            none && p.Saw(HotkeySignal.Arm, HotkeySignal.Start, HotkeySignal.Stop));

        // Chord with a key: fires at once, key consumed, repeat consumed, plain key types.
        p = new Probe(HotkeyTrigger.Of(UKey.LeftCtrl, UKey.Space));
        var plain = p.Key(UKey.Space, true) == HookAction.PassThrough; p.Key(UKey.Space, false);
        p.Key(UKey.LeftCtrl, true);
        var consumed = p.Key(UKey.Space, true) == HookAction.Consume;
        var repeat = p.Key(UKey.Space, true) == HookAction.Consume;
        var upConsumed = p.Key(UKey.Space, false) == HookAction.Consume;
        yield return ("Ctrl + Space: plain Space types, chord fires at once and is swallowed",
            plain && consumed && repeat && upConsumed && p.Saw(HotkeySignal.Start, HotkeySignal.Stop));

        // Toggle mode with a key.
        p = new Probe(HotkeyTrigger.Of(UKey.RightCtrl, UKey.Y), HotkeyMode.Toggle);
        p.Key(UKey.RightCtrl, true);
        p.Key(UKey.Y, true); p.Key(UKey.Y, false);
        p.Key(UKey.Y, true); p.Key(UKey.Y, false);
        yield return ("Right Ctrl + Y toggle: one toggle per press", p.Saw(HotkeySignal.Toggle, HotkeySignal.Toggle));

        // Modifiers alone can't toggle.
        yield return ("modifier-only trigger is always hold",
            new HotkeyMachine(HotkeyTrigger.Default, HotkeyMode.Toggle).Mode == HotkeyMode.Hold);

        // Injected input is invisible.
        p = new Probe(HotkeyTrigger.Default);
        p.Key(UKey.RightCtrl, true, injected: true);
        yield return ("injected keys never trigger", p.Seen.Count == 0);

        // F key alone.
        p = new Probe(HotkeyTrigger.Of(UKey.F9));
        var f = p.Key(UKey.F9, true) == HookAction.Consume;
        p.Key(UKey.F9, false);
        yield return ("F9 alone: fires at once", f && p.Saw(HotkeySignal.Start, HotkeySignal.Stop));

        // Lost release is recovered and still stops (so the words are typed).
        p = new Probe(HotkeyTrigger.Default);
        p.Key(UKey.RightCtrl, true); p.Elapse();
        p.M.ReconcileReleased(new[] { UKey.RightCtrl });
        yield return ("a missed key-up still stops the recording",
            p.Saw(HotkeySignal.Arm, HotkeySignal.Start, HotkeySignal.Stop));

        // Problems.
        yield return ("a letter alone is refused", HotkeyTrigger.Of(UKey.A).Problem is not null);
        yield return ("Shift + letter is refused", HotkeyTrigger.Of(UKey.LeftShift, UKey.A).Problem is not null);
        yield return ("Right Ctrl alone is fine", HotkeyTrigger.Default.Problem is null);
    }
}

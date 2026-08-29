namespace UFlow.Core;

/// <summary>
/// `UFlow.exe --self-check`: runs the pure-logic battery without any UI.
/// The same cases live in the unit-test suite; this is the Windows-side
/// double-check that ships inside the binary.
/// </summary>
public static class SelfCheck
{
    public static int Run()
    {
        var failures = 0;
        void Check(string name, bool ok)
        {
            Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name}");
            if (!ok) failures++;
        }

        // --- Chord state machine battery -----------------------------------
        var toggles = 0;
        var m = new TriggerStateMachine();
        m.ToggleRequested += () => toggles++;

        Check("plain Y passes through",
            m.OnKey(TriggerStateMachine.VkY, true, injected: false) == HookAction.PassThrough && toggles == 0);
        m.OnKey(TriggerStateMachine.VkY, false, false); // release it — a real keystroke has both halves
        Check("plain Right-Ctrl passes through",
            m.OnKey(TriggerStateMachine.VkRControl, true, false) == HookAction.PassThrough && toggles == 0);

        Check("chord Y consumed + toggle fires",
            m.OnKey(TriggerStateMachine.VkY, true, false) == HookAction.Consume && toggles == 1);

        Check("held-Y auto-repeat swallowed, no extra toggle",
            m.OnKey(TriggerStateMachine.VkY, true, false) == HookAction.Consume && toggles == 1);

        Check("Y key-up always passes through",
            m.OnKey(TriggerStateMachine.VkY, false, false) == HookAction.PassThrough);

        Check("second tap after release toggles again",
            m.OnKey(TriggerStateMachine.VkY, true, false) == HookAction.Consume && toggles == 2);
        m.OnKey(TriggerStateMachine.VkY, false, false);

        Check("modifier release disarms chord",
            m.OnKey(TriggerStateMachine.VkRControl, false, false) == HookAction.PassThrough &&
            m.OnKey(TriggerStateMachine.VkY, true, false) == HookAction.PassThrough && toggles == 2);

        Check("injected Y with modifier held never toggles or consumes",
            m.OnKey(TriggerStateMachine.VkY, true, injected: true) == HookAction.PassThrough && toggles == 2);

        Check("other keys untouched",
            new TriggerStateMachine().OnKey(0x41 /*A*/, true, false) == HookAction.PassThrough);

        // Resync heals a stale "modifier down" memory.
        var r = new TriggerStateMachine();
        r.ToggleRequested += () => toggles++;
        r.OnKey(TriggerStateMachine.VkRControl, true, false); // hook saw it
        r.ResyncModifier(false);                              // physical truth: up
        Check("resync prevents stale-chord toggle",
            r.OnKey(TriggerStateMachine.VkY, true, false) == HookAction.PassThrough && toggles == 2);

        // --- Model manifest sanity ------------------------------------------
        Check("manifest lists 4 artifacts", ModelManifest.Files.Length == 4);
        Check("manifest total ~661 MB",
            Math.Abs(ModelManifest.TotalBytes - 661_190_513) < 5_000_000);

        Console.WriteLine(failures == 0 ? "\nAll self-checks passed." : $"\n{failures} check(s) FAILED.");
        return failures == 0 ? 0 : 1;
    }
}

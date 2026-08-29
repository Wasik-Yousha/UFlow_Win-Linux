using UFlow.Core;
using Xunit;

namespace UFlow.Tests;

/// <summary>
/// The chord contract, pinned by tests: consume ONLY the chord's Y keyDown,
/// toggle on every fresh press, swallow auto-repeats while armed, pass
/// everything else — especially injected input — through untouched.
/// </summary>
public class TriggerStateMachineTests
{
    private static (TriggerStateMachine Machine, List<int> Toggles) Make()
    {
        var toggles = new List<int>();
        var m = new TriggerStateMachine();
        m.ToggleRequested += () => toggles.Add(toggles.Count + 1);
        return (m, toggles);
    }

    private const int RCtrl = TriggerStateMachine.VkRControl;
    private const int Y = TriggerStateMachine.VkY;

    [Fact]
    public void PlainY_TypesNormally()
    {
        var (m, t) = Make();
        Assert.Equal(HookAction.PassThrough, m.OnKey(Y, isDown: true, injected: false));
        Assert.Empty(t);
        Assert.Equal(HookAction.PassThrough, m.OnKey(Y, isDown: false, injected: false));
    }

    [Fact]
    public void ModifierAlone_NeverConsumed()
    {
        var (m, t) = Make();
        Assert.Equal(HookAction.PassThrough, m.OnKey(RCtrl, true, false));
        Assert.Equal(HookAction.PassThrough, m.OnKey(RCtrl, false, false));
        Assert.Empty(t);
    }

    [Fact]
    public void ChordY_ConsumesAndToggles()
    {
        var (m, t) = Make();
        m.OnKey(RCtrl, true, false);
        Assert.Equal(HookAction.Consume, m.OnKey(Y, true, false));
        Assert.Single(t);
    }

    [Fact]
    public void ToggleMode_SecondTapStops()
    {
        var (m, t) = Make();
        m.OnKey(RCtrl, true, false);
        m.OnKey(Y, true, false);   // start
        m.OnKey(Y, false, false);  // release Y
        Assert.Equal(HookAction.Consume, m.OnKey(Y, true, false)); // stop
        Assert.Equal(2, t.Count);
    }

    [Fact]
    public void AutoRepeat_WhileArmed_IsSwallowedWithoutToggling()
    {
        var (m, t) = Make();
        m.OnKey(RCtrl, true, false);
        m.OnKey(Y, true, false);
        // OS autorepeat: repeated downs with no intervening up.
        Assert.Equal(HookAction.Consume, m.OnKey(Y, true, false));
        Assert.Equal(HookAction.Consume, m.OnKey(Y, true, false));
        Assert.Single(t);
    }

    [Fact]
    public void PlainHeldY_AutoRepeat_PassesThrough_LikeNormalTyping()
    {
        var (m, _) = Make();
        // No modifier held: repeats of plain Y must behave like ordinary keys.
        Assert.Equal(HookAction.PassThrough, m.OnKey(Y, true, false));
        Assert.Equal(HookAction.PassThrough, m.OnKey(Y, true, false));
    }

    [Fact]
    public void KeyUp_AlwaysPassesThrough()
    {
        var (m, _) = Make();
        m.OnKey(RCtrl, true, false);
        m.OnKey(Y, true, false);
        Assert.Equal(HookAction.PassThrough, m.OnKey(Y, false, false));
    }

    [Fact]
    public void ModifierRelease_DisarmsChord()
    {
        var (m, t) = Make();
        m.OnKey(RCtrl, true, false);
        m.OnKey(RCtrl, false, false);
        Assert.Equal(HookAction.PassThrough, m.OnKey(Y, true, false));
        Assert.Empty(t);
    }

    [Fact]
    public void InjectedInput_IsNeverConsumedOrActedOn()
    {
        var (m, t) = Make();
        m.OnKey(RCtrl, true, false); // real modifier
        // Our own paste's synthetic Ctrl+V must sail through untouched.
        Assert.Equal(HookAction.PassThrough, m.OnKey(0x11 /*VK_CONTROL*/, true, injected: true));
        Assert.Equal(HookAction.PassThrough, m.OnKey(0x56 /*V*/, true, injected: true));
        Assert.Equal(HookAction.PassThrough, m.OnKey(0x56, false, injected: true));
        Assert.Equal(HookAction.PassThrough, m.OnKey(0x11, false, injected: true));
        Assert.Empty(t);

        // Even an injected chord-Y cannot fake a user toggle.
        Assert.Equal(HookAction.PassThrough, m.OnKey(Y, true, injected: true));
        Assert.Empty(t);
    }

    [Fact]
    public void UnrelatedKeys_Untouched()
    {
        var (m, _) = Make();
        for (var vk = 0x08; vk < 0xFE; vk++)
        {
            if (vk is Y or RCtrl or TriggerStateMachine.VkLControl
                   or TriggerStateMachine.VkRMenu or TriggerStateMachine.VkCapital)
                continue;
            Assert.Equal(HookAction.PassThrough, m.OnKey(vk, true, false));
            Assert.Equal(HookAction.PassThrough, m.OnKey(vk, false, false));
        }
    }

    [Fact]
    public void ResyncModifier_HealsStaleState()
    {
        var (m, t) = Make();
        m.OnKey(RCtrl, true, false);      // hook saw a down it will never see released
        m.ResyncModifier(physicallyDown: false);
        Assert.Equal(HookAction.PassThrough, m.OnKey(Y, true, false));
        Assert.Empty(t);
    }

    [Fact]
    public void RapidDoubleTap_YieldsExactlyTwoToggles()
    {
        var (m, t) = Make();
        m.OnKey(RCtrl, true, false);
        m.OnKey(Y, true, false);  // tap 1 (start)
        m.OnKey(Y, false, false);
        m.OnKey(Y, true, false);  // tap 2 (stop) — 30 ms later in real life
        Assert.Equal(2, t.Count);
    }

    private static (TriggerStateMachine Machine, List<string> Events) MakeHold()
    {
        var events = new List<string>();
        var m = new TriggerStateMachine(mode: HotkeyMode.Hold);
        m.HoldStarted += () => events.Add("start");
        m.HoldStopped += () => events.Add("stop");
        m.ToggleRequested += () => events.Add("toggle"); // must never fire in Hold mode
        return (m, events);
    }

    [Fact]
    public void HoldMode_DownStartsUpStops()
    {
        var (m, e) = MakeHold();
        m.OnKey(RCtrl, true, false);
        Assert.Equal(HookAction.Consume, m.OnKey(Y, true, false));
        Assert.Equal(HookAction.Consume, m.OnKey(Y, false, false));
        Assert.Equal(new[] { "start", "stop" }, e);
    }

    [Fact]
    public void HoldMode_AutoRepeatWhileHeld_DoesNotRestart()
    {
        var (m, e) = MakeHold();
        m.OnKey(RCtrl, true, false);
        m.OnKey(Y, true, false);
        Assert.Equal(HookAction.Consume, m.OnKey(Y, true, false)); // OS autorepeat
        Assert.Equal(HookAction.Consume, m.OnKey(Y, true, false));
        Assert.Equal(new[] { "start" }, e);
    }

    [Fact]
    public void HoldMode_NeverRaisesToggle()
    {
        var (m, e) = MakeHold();
        m.OnKey(RCtrl, true, false);
        m.OnKey(Y, true, false);
        m.OnKey(Y, false, false);
        m.OnKey(Y, true, false);
        m.OnKey(Y, false, false);
        Assert.DoesNotContain("toggle", e);
    }

    [Fact]
    public void HoldMode_PlainY_TypesNormally()
    {
        var (m, e) = MakeHold();
        Assert.Equal(HookAction.PassThrough, m.OnKey(Y, true, false));
        Assert.Equal(HookAction.PassThrough, m.OnKey(Y, false, false));
        Assert.Empty(e);
    }
}

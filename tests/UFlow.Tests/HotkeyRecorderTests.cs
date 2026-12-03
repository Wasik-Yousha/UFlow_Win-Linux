using UFlow.Core;
using UFlow.Core.Hooking;
using UFlow.Platform;
using Xunit;

namespace UFlow.Tests;

/// <summary>Settings → Record a shortcut…, the Mac selftest's cases.</summary>
public class HotkeyRecorderTests
{
    [Fact]
    public void RecordsAChordAndSwallowsTheKeyUntilReleased()
    {
        var r = new HotkeyRecorder();
        HotkeyRecordResult? got = null;
        r.Finished += x => got = x;
        Assert.Equal(HookAction.PassThrough, r.OnKey(UKey.LeftCtrl, true));
        Assert.Equal(HookAction.PassThrough, r.OnKey(UKey.LeftAlt, true));
        Assert.Equal(HookAction.Consume, r.OnKey(UKey.Space, true));
        Assert.NotNull(got);
        Assert.Equal(HotkeyTrigger.Of(UKey.LeftCtrl, UKey.LeftAlt, UKey.Space), got!.Trigger);
        Assert.False(r.CanUninstall);                          // Space still down
        Assert.Equal(HookAction.Consume, r.OnKey(UKey.Space, true));  // auto-repeat
        Assert.Equal(HookAction.Consume, r.OnKey(UKey.Space, false));
        Assert.True(r.CanUninstall);
        Assert.Equal(HookAction.PassThrough, r.OnKey(UKey.LeftAlt, false));
    }

    [Fact]
    public void RecordsAModifierAloneWhenAllAreLetGo()
    {
        var r = new HotkeyRecorder();
        r.OnKey(UKey.RightMeta, true);
        Assert.Null(r.Result);
        r.OnKey(UKey.RightMeta, false);
        Assert.Equal(new HotkeyTrigger { Modifiers = [UKey.RightMeta] }, r.Result!.Trigger);
        Assert.True(r.CanUninstall);
    }

    [Fact]
    public void FKeyAloneIsAccepted()
    {
        var r = new HotkeyRecorder();
        r.OnKey(UKey.F8, true);
        Assert.Equal(HotkeyTrigger.Of(UKey.F8), r.Result!.Trigger);
    }

    [Fact]
    public void PlainLetterAndShiftLetterAreRefused()
    {
        var r = new HotkeyRecorder();
        r.OnKey(UKey.A, true);
        Assert.Null(r.Result!.Trigger);
        Assert.NotNull(r.Result.Problem);

        r = new HotkeyRecorder();
        r.OnKey(UKey.LeftShift, true);
        r.OnKey(UKey.A, true);
        Assert.Null(r.Result!.Trigger);
        Assert.Contains("capital", r.Result.Problem);
    }

    [Fact]
    public void EscapeCancels()
    {
        var r = new HotkeyRecorder();
        Assert.Equal(HookAction.Consume, r.OnKey(UKey.Escape, true));
        Assert.True(r.Result!.Cancelled);
        r.OnKey(UKey.Escape, false);
        Assert.True(r.CanUninstall);
    }

    [Fact]
    public void ReleaseOfAKeyHeldBeforeRecordingIsIgnored()
    {
        var r = new HotkeyRecorder();
        Assert.Equal(HookAction.PassThrough, r.OnKey(UKey.Enter, false));
        Assert.Null(r.Result);
    }

    [Fact]
    public void ChordHeldFollowsTheShortcutAndTheRecorder()
    {
        var src = new FakeSource();
        using var svc = new HotkeyService(src, HotkeyTrigger.Default, HotkeyMode.Hold);
        var seen = new List<bool>();
        svc.ChordHeldChanged += seen.Add;
        svc.Start();

        src.OnKey!(UKey.RightCtrl, true, false);       // pending hold: lit at once
        src.OnKey!(UKey.RightCtrl, false, false);      // let go: off
        Assert.Equal([true, false], seen);

        src.OnKey!(UKey.RightCtrl, true, false);
        src.OnKey!(UKey.C, true, false);               // Ctrl+C: not a dictation
        Assert.Equal([true, false, true, false], seen);
        src.OnKey!(UKey.C, false, false);
        src.OnKey!(UKey.RightCtrl, false, false);

        // A recorder takes the keys: the lamp stays dark, and a held chord is let go.
        src.OnKey!(UKey.RightCtrl, true, false);
        svc.SetRecorder((_, _) => HookAction.PassThrough);
        Assert.False(svc.ChordHeld);
        src.OnKey!(UKey.RightCtrl, false, false);
        svc.SetRecorder(null);
        Assert.Equal([true, false, true, false, true, false], seen);
    }
}

/// <summary>A keyboard the test types on: keys go straight to the listener.</summary>
internal sealed class FakeSource : IKeyboardSource
{
    public Func<UKey, bool, bool, HookAction>? OnKey;
    public void Start(Func<UKey, bool, bool, HookAction> onKey) => OnKey = onKey;
    public event Action<string>? StartFailed { add { } remove { } }
    public bool CanSwallow { get; init; } = true;
    public IReadOnlyCollection<UKey>? PhysicallyUp(IReadOnlyCollection<UKey> keys) => null;
    public void Dispose() { }

    public HookAction Press(UKey k, bool down) => OnKey!(k, down, false);
}

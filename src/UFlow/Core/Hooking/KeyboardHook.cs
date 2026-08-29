using System.Runtime.InteropServices;
using System.Threading.Channels;
using UFlow.Core;
using UFlow.Win32;

namespace UFlow.Core.Hooking;

/// <summary>
/// WH_KEYBOARD_LL hook on its own message-pump thread.
///
/// Hard rules from the contract, enforced here:
///  - The hook callback NEVER blocks. It does O(1) state-machine work only and
///    posts session requests onto a channel; all real work happens elsewhere.
///  - Only the chord's Y keyDown is ever consumed; every other key — including
///    all injected input — passes through untouched.
/// </summary>
public sealed class KeyboardHook : IDisposable
{
    private readonly TriggerStateMachine _machine;
    private readonly Channel<byte> _toggles; // payload is a TriggerSignal
    private Thread? _thread;
    private uint _pumpThreadId;
    private IntPtr _hook = IntPtr.Zero;
    private NativeMethods.LowLevelKeyboardProc? _proc; // rooted for the hook's lifetime
    private bool _started;

    /// <summary>One TriggerSignal per chord event, delivered off the hook thread.</summary>
    public ChannelReader<byte> ToggleReader => _toggles.Reader;

    /// <summary>Raised when the hook could not be installed; the agent stays
    /// alive and surfaces the reason instead of crashing.</summary>
    public event Action<string>? StartFailed;

    public KeyboardHook(TriggerStateMachine machine)
    {
        _machine = machine;
        _toggles = Channel.CreateUnbounded<byte>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = true,
        });
        machine.ToggleRequested += () => _toggles.Writer.TryWrite((byte)TriggerSignal.Toggle);
        machine.HoldStarted += () => _toggles.Writer.TryWrite((byte)TriggerSignal.HoldStart);
        machine.HoldStopped += () => _toggles.Writer.TryWrite((byte)TriggerSignal.HoldStop);
    }

    public void Start()
    {
        if (_started) return;
        _started = true;
        _thread = new Thread(PumpThread)
        {
            Name = "UFlow.KeyboardHook",
            IsBackground = true,
        };
        _thread.Start();
    }

    private void PumpThread()
    {
        _pumpThreadId = NativeMethods.GetCurrentThreadId();
        try
        {
            // For low-level hooks hMod is ignored but must be valid; the exe module works.
            var hMod = NativeMethods.GetModuleHandleW(null);
            _proc = HookProc;
            _hook = NativeMethods.SetWindowsHookExW(NativeMethods.WhKeyboardLl, _proc, hMod, 0);
        }
        catch (Exception ex)
        {
            // A hook failure must degrade gracefully: report, stay alive.
            Log.Error("hook", $"install failed: {ex.GetType().Name}: {ex.Message}");
            try { StartFailed?.Invoke(ex.Message); } catch { }
            return;
        }
        if (_hook == IntPtr.Zero)
        {
            var err = Marshal.GetLastWin32Error();
            Log.Error("hook", $"SetWindowsHookEx failed, error={err}");
            try { StartFailed?.Invoke($"Windows refused the keyboard hook (error {err})."); } catch { }
            return;
        }
        Log.Info("hook", "installed (WH_KEYBOARD_LL)");

        // Classic message loop keeps the hook thread alive and responsive.
        while (NativeMethods.GetMessageW(out _, IntPtr.Zero, 0, 0) > 0)
        {
        }

        if (_hook != IntPtr.Zero)
        {
            NativeMethods.UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero;
            Log.Info("hook", "uninstalled");
        }
    }

    /// <summary>Runs inside the hook callback. Must stay fast.</summary>
    private IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (nCode >= 0)
            {
                var msg = wParam.ToInt64();
                var isDown = msg is NativeMethods.WmKeyDown or NativeMethods.WmSysKeyDown;
                var s = Marshal.PtrToStructure<NativeMethods.KbdLlHookStruct>(lParam);
                bool injected = (s.Flags & NativeMethods.LlkhfInjected) != 0;
                int vk = unchecked((int)s.VkCode);

                // Heal stale modifier memory before a trigger event acts on it:
                // if events were missed (hook timeout, secure desktop), the
                // physical truth wins. Only consulted on trigger-key events,
                // so the hot path stays cheap. GetAsyncKeyState reads physical
                // state and is microseconds-fast; safe inside a LL hook.
                if (!injected && vk == TriggerStateMachine.VkY && isDown &&
                    !_machine.IsModifier(vk))
                {
                    var modVk = _machine.ModifierVirtualKey;
                    var physDown = (NativeMethods.GetAsyncKeyState(modVk) & 0x8000) != 0;
                    if (physDown != _machine.ModifierDown)
                        _machine.ResyncModifier(physDown);
                }

                var action = _machine.OnKey(vk, isDown, injected);
                if (action == HookAction.Consume)
                    return new IntPtr(1); // swallowed: no other app ever sees it
            }

            // Inside the try on purpose: an exception escaping a hook callback
            // is unhandled *per keystroke*, which is how one bad P/Invoke name
            // became a wall of crash dialogs (v0.3.2).
            return NativeMethods.CallNextHookEx(_hook, nCode, wParam, lParam);
        }
        catch (Exception ex)
        {
            // Never let an exception escape into the hook chain, but still
            // forward to the rest of the chain — skipping CallNextHookEx here
            // would starve every other app's WH_KEYBOARD_LL hook of this key.
            Log.Error("hook", $"proc exception: {ex.GetType().Name}");
            try { return NativeMethods.CallNextHookEx(_hook, nCode, wParam, lParam); }
            catch { return IntPtr.Zero; }
        }
    }

    public void Dispose()
    {
        if (_pumpThreadId != 0)
            NativeMethods.PostThreadMessageW(_pumpThreadId, NativeMethods.WmQuit, IntPtr.Zero, IntPtr.Zero);
    }
}

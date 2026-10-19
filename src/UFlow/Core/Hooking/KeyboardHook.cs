using System.Runtime.InteropServices;
using System.Threading.Channels;
using UFlow.Core;
using UFlow.Linux;
using UFlow.Win32;

namespace UFlow.Core.Hooking;

/// <summary>
/// The global chord listener on its own thread: a WH_KEYBOARD_LL hook on
/// Windows, a synchronous passive key grab on X11 (see X11PumpThread).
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
    private volatile bool _stopping;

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
        _thread = new Thread(OperatingSystem.IsWindows() ? PumpThread : X11PumpThread)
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

    /// <summary>
    /// X11 has no low-level hook, so the chord is a passive grab on Ctrl+Y
    /// taken in SYNC keyboard mode: the server freezes the keyboard the moment
    /// the grab fires, and nothing reaches any app until we decide. X11 grabs
    /// match on "Control", not on which Control key, so the decision reads
    /// the physical keymap: Right-Ctrl is our chord (consume, AsyncKeyboard),
    /// anything else — Left-Ctrl+Y is Redo nearly everywhere — is handed back
    /// to the app exactly as typed with ReplayKeyboard, never re-synthesised.
    /// Works on any X11 session, and under Wayland only while an XWayland
    /// window has focus (Wayland deliberately has no global grabs; the
    /// `--toggle` command line is the supported route there).
    /// </summary>
    private void X11PumpThread()
    {
        IntPtr display;
        try { display = X11.OpenOwnedDisplay(); }
        catch (Exception ex)
        {
            Log.Error("hook", $"libX11 unavailable: {ex.GetType().Name}");
            try { StartFailed?.Invoke("libX11 is not installed."); } catch { }
            return;
        }
        if (display == IntPtr.Zero)
        {
            Log.Error("hook", "XOpenDisplay failed");
            try { StartFailed?.Invoke("Could not connect to the X display ($DISPLAY)."); } catch { }
            return;
        }

        var ev = Marshal.AllocHGlobal(X11.XEventSize);
        var root = X11.XDefaultRootWindow(display);
        int y = X11.XKeysymToKeycode(display, X11.XkY);
        int rightCtrl = X11.XKeysymToKeycode(display, X11.XkControlR);
        // CapsLock and NumLock are part of the modifier state X matches on;
        // grab every combination so the chord works whatever they are set to.
        uint[] masks = { 0, X11.LockMask, X11.Mod2Mask, X11.LockMask | X11.Mod2Mask };
        try
        {
            // Without this, a held key repeats as release+press pairs and the
            // state machine would read each pair as a fresh chord.
            X11.XkbSetDetectableAutoRepeat(display, 1, out _);
            foreach (var m in masks)
                X11.XGrabKey(display, y, X11.ControlMask | m, root, 0, X11.GrabModeAsync, X11.GrabModeSync);
            X11.XSync(display, 0);
            var err = X11.TakeError(display);
            if (err != 0)
            {
                Log.Error("hook", $"XGrabKey failed, error={err}");
                try
                {
                    StartFailed?.Invoke(err == X11.BadAccess
                        ? "another app already uses Ctrl+Y as a global shortcut."
                        : $"the X server refused the key grab (error {err}).");
                }
                catch { }
                return;
            }
            Log.Info("hook", "installed (X11 passive grab, Ctrl+Y)");

            var keymap = new byte[32];
            var fd = X11.XConnectionNumber(display);
            while (!_stopping)
            {
                while (X11.XPending(display) > 0)
                {
                    X11.XNextEvent(display, ev);
                    var type = Marshal.ReadInt32(ev);
                    if (type is not (X11.KeyPress or X11.KeyRelease)) continue;
                    // While the chord's grab is active (Y still held) X routes
                    // EVERY key to us, Right-Ctrl's own release included. Only
                    // Y events may drive the state machine.
                    if (Marshal.ReadInt32(ev, X11.KeyEventKeycodeOffset) != y) continue;
                    try
                    {
                        X11.XQueryKeymap(display, keymap);
                        var rightDown = X11.IsKeyDown(keymap, rightCtrl);
                        if (type == X11.KeyPress && !rightDown)
                        {
                            // Not our chord: deliver the original event as if
                            // the grab had never existed.
                            X11.XAllowEvents(display, X11.ReplayKeyboard, 0);
                            continue;
                        }
                        _machine.ResyncModifier(rightDown);
                        _machine.OnKey(TriggerStateMachine.VkY, type == X11.KeyPress, injected: false);
                    }
                    catch (Exception ex) { Log.Error("hook", $"x11 event error: {ex.GetType().Name}"); }
                    // Our chord (or its release): swallowed, keyboard unfrozen.
                    X11.XAllowEvents(display, X11.AsyncKeyboard, 0);
                }
                X11.XFlush(display);
                X11.WaitReadable(fd, 250); // also how Dispose is noticed
            }

            foreach (var m in masks)
                X11.XUngrabKey(display, y, X11.ControlMask | m, root);
            Log.Info("hook", "uninstalled");
        }
        finally
        {
            Marshal.FreeHGlobal(ev);
            X11.CloseOwnedDisplay(display);
        }
    }

    public void Dispose()
    {
        _stopping = true;
        if (_pumpThreadId != 0)
            NativeMethods.PostThreadMessageW(_pumpThreadId, NativeMethods.WmQuit, IntPtr.Zero, IntPtr.Zero);
    }
}

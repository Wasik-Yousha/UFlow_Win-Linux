using System.Runtime.InteropServices;
using UFlow.Core;
using UFlow.Platform;
using UFlow.Win32;

namespace UFlow.Core.Hooking;

/// <summary>
/// WH_KEYBOARD_LL hook on its own message-pump thread (Windows key source).
///
/// The hook callback NEVER blocks: it maps the key and asks the hotkey
/// machine, which does O(1) work. Only what the machine says to consume is
/// swallowed; everything else — including all injected input — passes through.
/// </summary>
public sealed class KeyboardHook : IKeyboardSource
{
    private Func<UKey, bool, bool, HookAction>? _onKey;
    private Thread? _thread;
    private uint _pumpThreadId;
    private IntPtr _hook = IntPtr.Zero;
    private NativeMethods.LowLevelKeyboardProc? _proc; // rooted for the hook's lifetime
    private bool _started;

    public event Action<string>? StartFailed;

    public bool CanSwallow => true;

    public void Start(Func<UKey, bool, bool, HookAction> onKey)
    {
        _onKey = onKey;
        Start();
    }

    public IReadOnlyCollection<UKey>? PhysicallyUp(IReadOnlyCollection<UKey> keys)
    {
        var up = new List<UKey>();
        foreach (var k in keys)
        {
            // Only modifiers can be checked. The other key a chord holds is
            // the one this hook swallows, and a swallowed key never reaches
            // the async key state: GetAsyncKeyState calls it up while it is
            // held, so a hold-mode Ctrl+Space or F9 stopped within 100 ms.
            if (!UKeys.IsModifier(k)) continue;
            var vk = VirtualKeys.FromUKey(k);
            if (vk == 0) continue;
            if ((NativeMethods.GetAsyncKeyState(vk) & 0x8000) == 0) up.Add(k);
        }
        return up;
    }

    /// <summary>
    /// Windows opens the Start menu when Win is let go, and an app's menu bar
    /// when Alt is, if no other key came in between. Holding Win or Alt to
    /// dictate (or a chord whose key was swallowed) looks exactly like that,
    /// and the menu would then take the paste. Tapping vkE8, which Microsoft
    /// lists as unassigned, while they're down prevents it (AutoHotkey's
    /// #MenuMaskKey does the same; its docs recommend vkE8 for it).
    /// Off the hook thread: SendInput is not something to do inside the hook.
    /// </summary>
    public void ChordEngaged()
    {
        if (!IsDown(0xA4) && !IsDown(0xA5) && !IsDown(0x5B) && !IsDown(0x5C)) return; // L/R Alt, L/R Win
        ThreadPool.UnsafeQueueUserWorkItem(_ =>
        {
            try { if (!NativeMethods.SendMenuMask()) Log.Warn("hook", "menu mask not sent"); }
            catch (Exception ex) { Log.Warn("hook", $"menu mask failed: {ex.GetType().Name}"); }
        }, null);

        static bool IsDown(int vk) => (NativeMethods.GetAsyncKeyState(vk) & 0x8000) != 0;
    }

    private void Start()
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

                // AltGr on European layouts arrives as a Left Ctrl that Windows
                // makes up (scan code 0x21D) plus Right Alt. Left out, so AltGr
                // isn't taken for Ctrl+Alt (Ctrl+Alt+V re-paste would eat
                // AltGr+V, which types @ on a Hungarian keyboard) or a Ctrl hold.
                var key = VirtualKeys.IsAltGrCtrl(vk, s.ScanCode)
                    ? UKey.None
                    : VirtualKeys.ToUKey(vk, (s.Flags & NativeMethods.LlkhfExtended) != 0);
                var action = key == UKey.None || _onKey is null
                    ? HookAction.PassThrough
                    : _onKey(key, isDown, injected);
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

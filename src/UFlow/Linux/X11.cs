using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace UFlow.Linux;

/// <summary>
/// Every raw Xlib / XTest / libc entry point the Linux backend uses, plus the
/// few helpers built directly on them. The Linux twin of Win32/NativeMethods.
/// All layouts assume LP64 (x64 / arm64 Linux), which is all we publish.
/// </summary>
internal static class X11
{
    private const string LibX11 = "libX11.so.6";
    private const string LibXtst = "libXtst.so.6";

    internal const int KeyPress = 2;
    internal const int KeyRelease = 3;
    internal const uint LockMask = 1 << 1;
    internal const uint ControlMask = 1 << 2;
    internal const uint Mod2Mask = 1 << 4; // NumLock on every mainstream layout
    internal const int GrabModeSync = 0;
    internal const int GrabModeAsync = 1;
    internal const int AsyncKeyboard = 3;
    internal const int ReplayKeyboard = 5;
    internal const byte BadAccess = 10;
    internal const int XEventSize = 192; // sizeof(XEvent): 24 longs

    internal const uint XkY = 0x79;
    internal const uint XkV = 0x76;
    internal const uint XkShiftL = 0xffe1;
    internal const uint XkControlL = 0xffe3;
    internal const uint XkControlR = 0xffe4;

    // XKeyEvent field offsets (LP64): type@0 … state@80, keycode@84.
    internal const int KeyEventKeycodeOffset = 84;

    [DllImport(LibX11)] internal static extern IntPtr XOpenDisplay(string? name);
    [DllImport(LibX11)] internal static extern int XCloseDisplay(IntPtr display);
    [DllImport(LibX11)] internal static extern IntPtr XDefaultRootWindow(IntPtr display);
    [DllImport(LibX11)] internal static extern int XConnectionNumber(IntPtr display);
    [DllImport(LibX11)] internal static extern byte XKeysymToKeycode(IntPtr display, nuint keysym);
    [DllImport(LibX11)] internal static extern int XGrabKey(IntPtr display, int keycode, uint modifiers,
        IntPtr grabWindow, int ownerEvents, int pointerMode, int keyboardMode);
    [DllImport(LibX11)] internal static extern int XUngrabKey(IntPtr display, int keycode, uint modifiers, IntPtr window);
    [DllImport(LibX11)] internal static extern int XAllowEvents(IntPtr display, int mode, nuint time);
    [DllImport(LibX11)] internal static extern int XQueryKeymap(IntPtr display, [Out] byte[] keys32);
    [DllImport(LibX11)] internal static extern int XPending(IntPtr display);
    [DllImport(LibX11)] internal static extern int XNextEvent(IntPtr display, IntPtr eventReturn);
    [DllImport(LibX11)] internal static extern int XSync(IntPtr display, int discard);
    [DllImport(LibX11)] internal static extern int XFlush(IntPtr display);
    [DllImport(LibX11)] internal static extern int XkbSetDetectableAutoRepeat(IntPtr display, int detectable, out int supported);
    [DllImport(LibX11)] private static extern IntPtr XSetErrorHandler(IntPtr handler);
    [DllImport(LibX11)] private static extern int XGetInputFocus(IntPtr display, out IntPtr focus, out int revertTo);
    [DllImport(LibX11)] private static extern IntPtr XInternAtom(IntPtr display, string name, int onlyIfExists);
    [DllImport(LibX11)] private static extern int XGetWindowProperty(IntPtr display, IntPtr window, IntPtr property,
        nint longOffset, nint longLength, int delete, IntPtr reqType, out IntPtr actualType,
        out int actualFormat, out nuint nitems, out nuint bytesAfter, out IntPtr prop);
    [DllImport(LibX11)] private static extern int XGetClassHint(IntPtr display, IntPtr window, out XClassHint hint);
    [DllImport(LibX11)] private static extern int XFree(IntPtr data);
    [DllImport(LibXtst)] private static extern int XTestFakeKeyEvent(IntPtr display, uint keycode, int isPress, nuint delay);

    [StructLayout(LayoutKind.Sequential)]
    private struct XClassHint { public IntPtr Name; public IntPtr Class; }

    [StructLayout(LayoutKind.Sequential)]
    private struct PollFd { public int Fd; public short Events; public short Revents; }

    [DllImport("libc", SetLastError = true)]
    private static extern int poll([In, Out] PollFd[] fds, nuint nfds, int timeoutMs);

    /// <summary>Blocks until the X connection has data or the timeout passes.</summary>
    internal static void WaitReadable(int fd, int timeoutMs)
    {
        var fds = new[] { new PollFd { Fd = fd, Events = 1 /*POLLIN*/ } };
        poll(fds, 1, timeoutMs);
    }

    internal static bool IsKeyDown(byte[] keymap, int keycode) =>
        keycode > 0 && (keymap[keycode >> 3] & (1 << (keycode & 7))) != 0;

    // ---------- Error handling ----------
    // Xlib's default error handler calls exit(): one BadAccess from a chord
    // another app already grabbed would take the whole agent down. Errors on
    // our own connections are recorded instead; everything else is forwarded
    // to whichever handler was installed before (Avalonia's), untouched.

    private delegate int XErrorHandlerProc(IntPtr display, IntPtr errorEvent);
    private static readonly XErrorHandlerProc Handler = OnXError; // rooted for the process
    private static readonly ConcurrentDictionary<IntPtr, byte> Owned = new();
    private static IntPtr _previous;
    private static int _installed;

    /// <summary>Opens a display connection whose X errors are captured, not fatal.</summary>
    internal static IntPtr OpenOwnedDisplay()
    {
        if (Interlocked.Exchange(ref _installed, 1) == 0)
            _previous = XSetErrorHandler(Marshal.GetFunctionPointerForDelegate(Handler));
        var display = XOpenDisplay(null);
        if (display != IntPtr.Zero) Owned[display] = 0;
        return display;
    }

    internal static void CloseOwnedDisplay(IntPtr display)
    {
        if (display == IntPtr.Zero) return;
        Owned.TryRemove(display, out _);
        XCloseDisplay(display);
    }

    /// <summary>Returns and clears the last X error code seen on <paramref name="display"/> (0 = none).</summary>
    internal static byte TakeError(IntPtr display) =>
        Owned.TryGetValue(display, out var code) && Owned.TryUpdate(display, 0, code) ? code : (byte)0;

    private static int OnXError(IntPtr display, IntPtr errorEvent)
    {
        if (Owned.ContainsKey(display))
        {
            Owned[display] = Marshal.ReadByte(errorEvent, 32); // XErrorEvent.error_code
            return 0;
        }
        return _previous == IntPtr.Zero
            ? 0
            : Marshal.GetDelegateForFunctionPointer<XErrorHandlerProc>(_previous)(display, errorEvent);
    }

    // ---------- Focus + synthetic input (paste path) ----------

    /// <summary>The window the user is typing into: the EWMH active window,
    /// or the raw input focus when no EWMH window manager is running.</summary>
    internal static IntPtr ActiveWindow(IntPtr display)
    {
        var root = XDefaultRootWindow(display);
        var atom = XInternAtom(display, "_NET_ACTIVE_WINDOW", 1);
        if (atom != IntPtr.Zero &&
            XGetWindowProperty(display, root, atom, 0, 1, 0, (IntPtr)33 /*XA_WINDOW*/,
                out _, out var format, out var count, out _, out var prop) == 0 && prop != IntPtr.Zero)
        {
            try
            {
                if (format == 32 && count == 1 && Marshal.ReadIntPtr(prop) is var w && w != IntPtr.Zero)
                    return w;
            }
            finally { XFree(prop); }
        }
        XGetInputFocus(display, out var focus, out _);
        return focus;
    }

    /// <summary>"instance class" of a window (WM_CLASS), lower-cased; empty when unknown.</summary>
    internal static string WindowClass(IntPtr display, IntPtr window)
    {
        if (window == IntPtr.Zero || XGetClassHint(display, window, out var hint) == 0) return string.Empty;
        try
        {
            return $"{Marshal.PtrToStringUTF8(hint.Name)} {Marshal.PtrToStringUTF8(hint.Class)}".ToLowerInvariant();
        }
        finally
        {
            if (hint.Name != IntPtr.Zero) XFree(hint.Name);
            if (hint.Class != IntPtr.Zero) XFree(hint.Class);
        }
    }

    /// <summary>Presses the keysyms in order and releases them in reverse, via XTest.</summary>
    internal static bool SendChord(IntPtr display, params uint[] keysyms)
    {
        var codes = keysyms.Select(k => (uint)XKeysymToKeycode(display, k)).ToArray();
        if (codes.Any(c => c == 0)) return false;
        foreach (var c in codes) XTestFakeKeyEvent(display, c, 1, 0);
        foreach (var c in codes.Reverse()) XTestFakeKeyEvent(display, c, 0, 0);
        XSync(display, 0);
        return TakeError(display) == 0;
    }
}

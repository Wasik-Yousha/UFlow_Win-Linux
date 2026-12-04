using System.Runtime.InteropServices;
using Avalonia;
using UFlow.Core;

namespace UFlow.Platform.Linux;

/// <summary>
/// The two X11 calls the recorder bar needs that Avalonia does not offer:
/// where the pointer is, and an empty input shape so clicks pass through.
///
/// Opens its own display connection once and keeps it (Avalonia's is private;
/// any client may query the pointer or set another window's shape). Under
/// XWayland the server only knows the pointer while it is over an X11
/// surface, so over a native Wayland window it reports where the pointer last
/// was; that is still usually the right screen.
/// </summary>
internal static class X11Hud
{
    private static IntPtr _display;
    private static bool _failed;

    private static IntPtr Display()
    {
        if (_failed || !OperatingSystem.IsLinux()) return IntPtr.Zero;
        if (_display != IntPtr.Zero) return _display;
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY"))) { _failed = true; return IntPtr.Zero; }
        _display = XOpenDisplay(IntPtr.Zero);
        if (_display == IntPtr.Zero) _failed = true;
        return _display;
    }

    /// <summary>Pointer position in root (physical pixel) coordinates.</summary>
    public static PixelPoint? QueryPointer()
    {
        try
        {
            var d = Display();
            if (d == IntPtr.Zero) return null;
            return XQueryPointer(d, XDefaultRootWindow(d), out _, out _, out var x, out var y, out _, out _, out _) != 0
                ? new PixelPoint(x, y)
                : null;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            _failed = true;
            Log.Warn("hud", $"pointer query unavailable: {ex.GetType().Name}");
            return null;
        }
    }

    /// <summary>
    /// Gives the window an empty input region, the Mac panel's
    /// <c>ignoresMouseEvents</c>: a click lands on whatever is underneath, so
    /// the bar can never take a click, or the focus a click would bring.
    /// </summary>
    public static bool MakeClickThrough(IntPtr xid)
    {
        try
        {
            var d = Display();
            if (d == IntPtr.Zero || xid == IntPtr.Zero) return false;
            XShapeCombineRectangles(d, xid, ShapeInput, 0, 0, IntPtr.Zero, 0, ShapeSet, Unsorted);
            XFlush(d);
            return true;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            Log.Warn("hud", $"click-through unavailable: {ex.GetType().Name}");
            return false;
        }
    }

    private const int ShapeSet = 0;
    private const int ShapeInput = 2;
    private const int Unsorted = 0;

    [DllImport("libX11.so.6")]
    private static extern IntPtr XOpenDisplay(IntPtr name);

    [DllImport("libX11.so.6")]
    private static extern IntPtr XDefaultRootWindow(IntPtr display);

    [DllImport("libX11.so.6")]
    private static extern int XFlush(IntPtr display);

    [DllImport("libX11.so.6")]
    private static extern int XQueryPointer(IntPtr display, IntPtr window,
        out IntPtr rootReturn, out IntPtr childReturn, out int rootX, out int rootY,
        out int winX, out int winY, out uint mask);

    [DllImport("libXext.so.6")]
    private static extern void XShapeCombineRectangles(IntPtr display, IntPtr window, int destKind,
        int xOff, int yOff, IntPtr rectangles, int count, int op, int ordering);
}

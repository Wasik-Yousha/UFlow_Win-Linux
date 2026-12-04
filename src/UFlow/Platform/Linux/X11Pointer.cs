using System.Runtime.InteropServices;
using Avalonia;
using UFlow.Core;

namespace UFlow.Platform.Linux;

/// <summary>
/// Where the pointer is, in X11 root (physical pixel) coordinates. Used to
/// put the recorder bar on the screen the user is working on.
///
/// Opens its own display connection once and keeps it: Avalonia's is private,
/// and a query is a single round trip. Under XWayland the server only knows the
/// pointer while it is over an X11 surface, so over a native Wayland window it
/// reports where the pointer last was; that is still usually the right screen.
/// </summary>
internal static class X11Pointer
{
    private static IntPtr _display;
    private static bool _failed;

    public static PixelPoint? Query()
    {
        if (_failed || !OperatingSystem.IsLinux()) return null;
        try
        {
            if (_display == IntPtr.Zero)
            {
                if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY"))) { _failed = true; return null; }
                _display = XOpenDisplay(IntPtr.Zero);
                if (_display == IntPtr.Zero) { _failed = true; return null; }
            }
            var root = XDefaultRootWindow(_display);
            return XQueryPointer(_display, root, out _, out _, out var x, out var y, out _, out _, out _) != 0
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

    [DllImport("libX11.so.6")]
    private static extern IntPtr XOpenDisplay(IntPtr name);

    [DllImport("libX11.so.6")]
    private static extern IntPtr XDefaultRootWindow(IntPtr display);

    [DllImport("libX11.so.6")]
    private static extern int XQueryPointer(IntPtr display, IntPtr window,
        out IntPtr rootReturn, out IntPtr childReturn, out int rootX, out int rootY,
        out int winX, out int winY, out uint mask);
}

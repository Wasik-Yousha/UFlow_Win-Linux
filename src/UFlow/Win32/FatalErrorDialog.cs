using System.Runtime.InteropServices;
using UFlow.Core;

namespace UFlow.Win32;

/// <summary>Native fatal-error dialog that works even if no UI framework came up.</summary>
internal static class FatalErrorDialog
{
    private const int MbIconError = 0x10;
    private const int MbTopMost = 0x40000;
    private const int MbSetForeground = 0x10000;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);

    /// <summary>Best-effort visible crash report. Never throws.</summary>
    public static void Show(string title, string text)
    {
        try
        {
            if (!OperatingSystem.IsWindows()) return;
            _ = MessageBoxW(IntPtr.Zero, text, title,
                (uint)(MbIconError | MbTopMost | MbSetForeground));
        }
        catch
        {
            // Nothing left to do; the log already has the details.
        }
    }
}

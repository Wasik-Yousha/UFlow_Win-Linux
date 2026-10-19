using System.Runtime.InteropServices;
using UFlow.Core;

namespace UFlow.Win32;

/// <summary>Native fatal-error dialog that works even if no UI framework came up.
/// On Linux: stderr, plus zenity/kdialog when the desktop has one.</summary>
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
            if (!OperatingSystem.IsWindows())
            {
                Console.Error.WriteLine($"{title}\n{text}");
                foreach (var (tool, args) in new[]
                {
                    ("zenity", new[] { "--error", "--title", title, "--text", text, "--no-markup" }),
                    ("kdialog", new[] { "--title", title, "--error", text }),
                })
                {
                    try
                    {
                        var psi = new System.Diagnostics.ProcessStartInfo(tool) { UseShellExecute = false };
                        foreach (var a in args) psi.ArgumentList.Add(a);
                        using var p = System.Diagnostics.Process.Start(psi);
                        p?.WaitForExit();
                        return;
                    }
                    catch { /* not installed; try the next one */ }
                }
                return;
            }
            _ = MessageBoxW(IntPtr.Zero, text, title,
                (uint)(MbIconError | MbTopMost | MbSetForeground));
        }
        catch
        {
            // Nothing left to do; the log already has the details.
        }
    }
}

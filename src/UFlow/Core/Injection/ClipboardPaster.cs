using UFlow.Win32;

namespace UFlow.Core.Injection;

public enum PasteResult
{
    Pasted,
    PastedNoRestore,
    /// <summary>Elevated target window; skipped silently by design.</summary>
    SkippedElevatedTarget,
    Failed,
}

/// <summary>
/// Delivers the transcript to whatever has keyboard focus:
/// snapshot clipboard → write transcript → settle → synthetic Ctrl+V →
/// guarded restore (only when nothing else touched the clipboard and the
/// user is still in the same app they dictated from).
///
/// Contract rules encoded here:
///  - Text lands where the cursor was; we never call SetForegroundWindow.
///  - Foreground changed mid-dictation → still deliver, but SKIP restore so
///    the transcript stays on the clipboard as a safety net.
///  - Elevated target windows are detected and skipped silently.
/// </summary>
public sealed class ClipboardPaster : ITextInjector
{
    public string? Unavailable => null;

    public nint CaptureTarget() => NativeMethods.GetForegroundWindow();

    public string? DescribeTarget(nint target)
    {
        try
        {
            if (target == 0 || NativeMethods.GetWindowThreadProcessId(target, out var pid) == 0) return null;
            using var p = System.Diagnostics.Process.GetProcessById((int)pid);
            return p.ProcessName;
        }
        catch { return null; }
    }

    private static readonly TimeSpan SettleBeforePaste = TimeSpan.FromMilliseconds(120);
    private static readonly TimeSpan SettleAfterPaste = TimeSpan.FromMilliseconds(180);

    public PasteResult Paste(string text, IntPtr foregroundAtSessionStart)
    {
        try
        {
            var fgNow = NativeMethods.GetForegroundWindow();

            // Elevated target? UIPI would silently eat our Ctrl+V. Fail fast,
            // silently, without touching the user's clipboard at all. (When
            // UFlow itself runs as administrator, UIPI lets the paste through.)
            if (!Environment.IsPrivilegedProcess && NativeMethods.IsWindowElevated(fgNow))
            {
                Log.Info("paste", "skipped: elevated target");
                return PasteResult.SkippedElevatedTarget;
            }

            var previousText = NativeMethods.TryGetClipboardText(out var prevWasPlainText);

            if (!NativeMethods.SetClipboardText(text))
            {
                Log.Error("paste", "clipboard write failed");
                return PasteResult.Failed;
            }
            var seqAfterWrite = NativeMethods.GetClipboardSequenceNumber();
            Log.Info("paste", $"clipboard written, chars={text.Length}");

            Thread.Sleep(SettleBeforePaste);

            if (!NativeMethods.SendCtrlV())
            {
                Log.Error("paste", "SendInput failed");
                return PasteResult.Failed;
            }
            Thread.Sleep(SettleAfterPaste);

            var foregroundChanged = foregroundAtSessionStart == IntPtr.Zero ||
                                    NativeMethods.GetForegroundWindow() != foregroundAtSessionStart;
            var clipboardUntouched = NativeMethods.GetClipboardSequenceNumber() == seqAfterWrite;

            if (!clipboardUntouched || foregroundChanged)
            {
                // Leave the transcript on the clipboard as the safety net.
                Log.Info("paste",
                    $"no restore: foregroundChanged={foregroundChanged}, untouched={clipboardUntouched}");
                return PasteResult.PastedNoRestore;
            }

            if (prevWasPlainText)
            {
                // Restore only what we can represent faithfully. Non-text
                // content is left as our transcript instead of destroyed.
                NativeMethods.SetClipboardText(previousText ?? string.Empty);
                Log.Info("paste", "previous clipboard restored");
            }
            else
            {
                Log.Info("paste", "restore skipped: prior clipboard was non-text");
            }

            return PasteResult.Pasted;
        }
        catch (Exception ex)
        {
            Log.Error("paste", $"exception: {ex.GetType().Name}");
            return PasteResult.Failed;
        }
    }
}

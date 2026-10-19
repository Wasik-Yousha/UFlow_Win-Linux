using System.Diagnostics;
using Avalonia.Input.Platform;
using Avalonia.Threading;
using UFlow.Linux;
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
///  - Elevated target windows are detected and skipped silently (Windows).
/// </summary>
public sealed class ClipboardPaster
{
    private static readonly TimeSpan SettleBeforePaste = TimeSpan.FromMilliseconds(120);
    private static readonly TimeSpan SettleAfterPaste = TimeSpan.FromMilliseconds(180);

    private readonly Func<IClipboard?>? _clipboard;

    /// <param name="clipboard">Linux only: X11 has no process-free clipboard
    /// API, so the paste goes through the UI toolkit's (owned by a window).</param>
    public ClipboardPaster(Func<IClipboard?>? clipboard = null) => _clipboard = clipboard;

    /// <summary>Where the words should land: the foreground HWND on Windows,
    /// the active X window on Linux. Zero when unknown.</summary>
    public static IntPtr ForegroundWindow()
    {
        try
        {
            return OperatingSystem.IsWindows()
                ? NativeMethods.GetForegroundWindow()
                : WithDisplay(X11.ActiveWindow, IntPtr.Zero);
        }
        catch (Exception ex)
        {
            Log.Warn("paste", $"foreground probe failed: {ex.GetType().Name}");
            return IntPtr.Zero;
        }
    }

    public PasteResult Paste(string text, IntPtr foregroundAtSessionStart) =>
        OperatingSystem.IsWindows()
            ? PasteWindows(text, foregroundAtSessionStart)
            : PasteLinux(text, foregroundAtSessionStart);

    private static PasteResult PasteWindows(string text, IntPtr foregroundAtSessionStart)
    {
        try
        {
            var fgNow = NativeMethods.GetForegroundWindow();

            // Elevated target? UIPI would silently eat our Ctrl+V. Fail fast,
            // silently, without touching the user's clipboard at all.
            if (NativeMethods.IsWindowElevated(fgNow))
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

    // ---------- Linux ----------

    // X11 hands clipboard data over lazily, when the target asks for it, so a
    // restore that lands before a slow app (Electron, big terminals) has read
    // would paste the OLD clipboard. Hence a longer settle than Windows.
    // ponytail: fixed delay; watch SelectionRequest traffic if 400 ms ever proves short.
    private static readonly TimeSpan LinuxSettleAfterPaste = TimeSpan.FromMilliseconds(400);

    /// <summary>WM_CLASS fragments of terminal emulators, which paste with
    /// Ctrl+Shift+V because Ctrl+V is a control character there.</summary>
    private static readonly string[] Terminals =
    {
        "terminal", "konsole", "alacritty", "kitty", "terminator", "tilix", "wezterm",
        "foot", "guake", "yakuake", "tilda", "terminology", "ghostty", "st-256color",
        "warp", "contour", "rxvt",
    };

    private static readonly object DisplayLock = new();
    private static IntPtr _display; // one connection for the process; paste is sequential

    private static T WithDisplay<T>(Func<IntPtr, T> use, T fallback)
    {
        lock (DisplayLock)
        {
            if (_display == IntPtr.Zero) _display = X11.OpenOwnedDisplay();
            return _display == IntPtr.Zero ? fallback : use(_display);
        }
    }

    internal static bool IsWayland =>
        string.Equals(Environment.GetEnvironmentVariable("XDG_SESSION_TYPE"), "wayland", StringComparison.OrdinalIgnoreCase)
        || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"));

    private PasteResult PasteLinux(string text, IntPtr foregroundAtSessionStart)
    {
        try
        {
            var clipboard = OnUi(() => Task.FromResult(_clipboard?.Invoke()));
            if (clipboard is null)
            {
                Log.Error("paste", "no clipboard available");
                return PasteResult.Failed;
            }

            var target = ForegroundWindow();
            var windowClass = WithDisplay(d => X11.WindowClass(d, target), string.Empty);
            var terminal = Terminals.Any(windowClass.Contains);

            var previousText = OnUi(clipboard.TryGetTextAsync);
            OnUi(async () => { await clipboard.SetTextAsync(text); return true; });
            Log.Info("paste", $"clipboard written, chars={text.Length}, terminal={terminal}");

            Thread.Sleep(SettleBeforePaste);

            if (!SendPasteKeys(terminal))
            {
                Log.Error("paste", "could not synthesize the paste keys; transcript left on clipboard");
                return PasteResult.Failed;
            }
            Thread.Sleep(LinuxSettleAfterPaste);

            if (IsWayland)
            {
                // Under Wayland we cannot see where the keys landed, so the
                // transcript stays on the clipboard as the safety net.
                Log.Info("paste", "no restore: wayland session");
                return PasteResult.PastedNoRestore;
            }

            var foregroundChanged = foregroundAtSessionStart == IntPtr.Zero ||
                                    ForegroundWindow() != foregroundAtSessionStart;
            var clipboardUntouched = OnUi(clipboard.TryGetTextAsync) == text;
            if (!clipboardUntouched || foregroundChanged)
            {
                Log.Info("paste",
                    $"no restore: foregroundChanged={foregroundChanged}, untouched={clipboardUntouched}");
                return PasteResult.PastedNoRestore;
            }

            if (previousText is not null)
            {
                OnUi(async () => { await clipboard.SetTextAsync(previousText); return true; });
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

    /// <summary>Runs clipboard work on the UI thread (where the toolkit owns
    /// the selection) and waits for it. Never called from the UI thread.</summary>
    private static T OnUi<T>(Func<Task<T>> work) =>
        Dispatcher.UIThread.InvokeAsync(work).GetAwaiter().GetResult();

    /// <summary>
    /// Ctrl+V (Ctrl+Shift+V in terminals). XTest reaches every X11 app, and
    /// XWayland apps under Wayland. Native Wayland apps only accept synthetic
    /// keys from wtype (wlroots compositors) or ydotool (uinput, any
    /// compositor), so those are tried first when installed.
    /// </summary>
    private static bool SendPasteKeys(bool terminal)
    {
        if (IsWayland)
        {
            if (Run("wtype", terminal
                    ? new[] { "-M", "ctrl", "-M", "shift", "-k", "v", "-m", "shift", "-m", "ctrl" }
                    : new[] { "-M", "ctrl", "-k", "v", "-m", "ctrl" }))
                return true;
            // Linux input event codes: 29 LEFTCTRL, 42 LEFTSHIFT, 47 V.
            if (Run("ydotool", terminal
                    ? new[] { "key", "29:1", "42:1", "47:1", "47:0", "42:0", "29:0" }
                    : new[] { "key", "29:1", "47:1", "47:0", "29:0" }))
                return true;
        }
        return terminal
            ? WithDisplay(d => X11.SendChord(d, X11.XkControlL, X11.XkShiftL, X11.XkV), false)
            : WithDisplay(d => X11.SendChord(d, X11.XkControlL, X11.XkV), false);
    }

    private static bool Run(string tool, string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo(tool) { RedirectStandardError = true, UseShellExecute = false };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            if (p is null || !p.WaitForExit(2000)) return false;
            return p.ExitCode == 0;
        }
        catch { return false; } // not installed
    }
}

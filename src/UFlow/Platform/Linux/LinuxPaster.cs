using Avalonia.Input.Platform;
using Avalonia.Threading;
using UFlow.Core;
using UFlow.Core.Injection;

namespace UFlow.Platform.Linux;

/// <summary>
/// Linux delivery, the same shape as the Mac's: put the transcript on the
/// clipboard, press the paste keys on a virtual keyboard, then put the old
/// clipboard back once the app has read it, unless something else wrote to
/// the clipboard meanwhile.
///
/// The clipboard goes through Avalonia (X11, bridged to Wayland by the
/// compositor), which, unlike a native Wayland client, may set it without
/// having keyboard focus.
/// </summary>
public sealed class LinuxPaster : ITextInjector
{
    // Mac: 40 ms settle, 350–700 ms restore. Linux adds the X11↔Wayland
    // clipboard bridge, and Wayland won't say which app is in front, so it
    // gets a longer settle and always the slow-app restore delay.
    private static readonly TimeSpan SettleBeforePaste = TimeSpan.FromMilliseconds(90);
    private static readonly TimeSpan RestoreAfter = TimeSpan.FromMilliseconds(700);

    private readonly UinputKeyboard _keyboard;
    private readonly Func<IClipboard?> _clipboard;
    private readonly Func<PasteKeys> _keys;
    private CancellationTokenSource? _pendingRestore;
    private string? _pendingRestoreText;

    public LinuxPaster(UinputKeyboard keyboard, Func<IClipboard?> clipboard, Func<PasteKeys> keys)
    {
        _keyboard = keyboard;
        _clipboard = clipboard;
        _keys = keys;
    }

    public string? Unavailable => _keyboard.IsReady ? null : _keyboard.FailureReason ?? "virtual keyboard not ready";

    public nint CaptureTarget() => 0;

    /// <summary>Wayland doesn't tell other apps which window is in front, so
    /// the app is unknown there and the neutral formatting applies.</summary>
    public string? DescribeTarget(nint target) => null;

    public PasteResult Paste(string text, nint targetAtStart)
    {
        if (!_keyboard.IsReady && !_keyboard.TryCreate())
        {
            // Nothing can press the keys: leave the words on the clipboard so
            // the user can paste them by hand.
            SetClipboard(text);
            return PasteResult.Failed;
        }

        try
        {
            // A restore still waiting from the previous dictation carries the
            // user's real clipboard forward instead of our old transcript.
            string? previous;
            if (_pendingRestore is { } pending)
            {
                pending.Cancel();
                previous = _pendingRestoreText;
            }
            else previous = GetClipboard();

            if (!SetClipboard(text))
            {
                Log.Error("paste", "clipboard write failed");
                return PasteResult.Failed;
            }
            Log.Info("paste", $"clipboard written, chars={text.Length}");
            Thread.Sleep(SettleBeforePaste);

            if (!_keyboard.SendPaste(_keys()))
            {
                Log.Error("paste", "virtual keyboard write failed");
                return PasteResult.PastedNoRestore;
            }

            ScheduleRestore(text, previous);
            return PasteResult.Pasted;
        }
        catch (Exception ex)
        {
            Log.Error("paste", $"exception: {ex.GetType().Name}");
            return PasteResult.Failed;
        }
    }

    private void ScheduleRestore(string ours, string? previous)
    {
        var cts = new CancellationTokenSource();
        _pendingRestore = cts;
        _pendingRestoreText = previous;
        _ = Task.Delay(RestoreAfter, cts.Token).ContinueWith(t =>
        {
            if (t.IsCanceled) return;
            if (ReferenceEquals(_pendingRestore, cts)) { _pendingRestore = null; _pendingRestoreText = null; }
            if (previous is null) return; // nothing we can faithfully put back
            // Only when nothing else wrote to it since: never clobber a copy
            // the user made in the meantime.
            if (GetClipboard() != ours) { Log.Info("paste", "clipboard changed since paste; not restoring"); return; }
            SetClipboard(previous);
            Log.Info("paste", "previous clipboard restored");
        }, TaskScheduler.Default);
    }

    private string? GetClipboard()
    {
        try
        {
            return Dispatcher.UIThread.InvokeAsync(async () =>
            {
                var cb = _clipboard();
                return cb is null ? null : await cb.GetTextAsync();
            }).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            Log.Warn("paste", $"clipboard read failed: {ex.GetType().Name}");
            return null;
        }
    }

    private bool SetClipboard(string text)
    {
        try
        {
            return Dispatcher.UIThread.InvokeAsync(async () =>
            {
                var cb = _clipboard();
                if (cb is null) return false;
                await cb.SetTextAsync(text);
                return true;
            }).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            Log.Warn("paste", $"clipboard write failed: {ex.GetType().Name}");
            return false;
        }
    }
}

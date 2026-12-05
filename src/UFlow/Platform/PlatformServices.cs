using Avalonia.Input.Platform;
using UFlow.Core;
using UFlow.Core.Audio;
using UFlow.Core.Hooking;
using UFlow.Core.Injection;
using UFlow.Platform.Linux;

namespace UFlow.Platform;

/// <summary>Picks each OS-specific part. Everything above this line is shared.</summary>
public static class PlatformServices
{
    public static IKeyboardSource CreateKeyboardSource() =>
        OperatingSystem.IsWindows() ? new KeyboardHook() : new EvdevKeyboard();

    public static IAudioCapture CreateAudioCapture() =>
        OperatingSystem.IsWindows() ? new AudioCaptureService() : new PulseCapture();

    public static ITextInjector CreateInjector(Func<IClipboard?> clipboard, Func<PasteKeys> pasteKeys)
    {
        if (OperatingSystem.IsWindows()) return new ClipboardPaster();
        var kb = new UinputKeyboard();
        kb.TryCreate(); // early: the compositor needs a moment to adopt a new keyboard
        return new LinuxPaster(kb, clipboard, pasteKeys);
    }

    /// <summary>"Windows" / "Linux (Wayland)" for messages and logs.</summary>
    public static string Describe()
    {
        if (OperatingSystem.IsWindows()) return "Windows";
        var session = Environment.GetEnvironmentVariable("XDG_SESSION_TYPE");
        return string.IsNullOrEmpty(session) ? "Linux" : $"Linux ({session})";
    }
}

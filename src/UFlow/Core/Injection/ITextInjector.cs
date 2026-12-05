namespace UFlow.Core.Injection;

/// <summary>Gets the transcript into whatever app the cursor is in.</summary>
public interface ITextInjector
{
    /// <summary>Remembers where the words should land, at the start of a dictation.
    /// Zero when the platform can't tell.</summary>
    nint CaptureTarget();

    PasteResult Paste(string text, nint targetAtStart);

    /// <summary>The target's process / app id ("Code", "WindowsTerminal",
    /// "gnome-terminal-server"), for app-aware formatting; null if unknown.</summary>
    string? DescribeTarget(nint target);

    /// <summary>Why pasting can't work at all right now, or null.</summary>
    string? Unavailable { get; }
}

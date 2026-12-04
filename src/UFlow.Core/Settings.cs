using System.Text.Json;
using System.Text.Json.Serialization;

namespace UFlow.Core;

/// <summary>Light and dark are switchable independently of the Windows app theme.</summary>
public enum Appearance { System, Light, Dark }

/// <summary>Which keystroke delivers a paste on Linux.</summary>
public enum PasteKeys { ShiftInsert, CtrlV, CtrlShiftV }

/// <summary>
/// User settings, as plain JSON next to the dictionary and history. Small and
/// hand-editable on purpose; there is nothing here worth a schema.
/// </summary>
public sealed record Settings
{
    public Appearance Appearance { get; init; } = Appearance.System;

    /// <summary>The push-to-talk keys. Default: hold Right Ctrl, the PC twin
    /// of the Mac's "hold Fn". Null in files written before 0.5 (they get the
    /// default, and hold mode).</summary>
    public HotkeyTrigger? Hotkey { get; init; }

    /// <summary>Hold (default, like the Mac) or Toggle (only with a key).</summary>
    public HotkeyMode HotkeyMode { get; init; } = HotkeyMode.Hold;

    [JsonIgnore]
    public HotkeyTrigger EffectiveHotkey => Hotkey ?? HotkeyTrigger.Default;

    /// <summary>Synthesized key clicks on record/stop and in the window.</summary>
    public bool Sounds { get; init; } = true;

    /// <summary>Linux only: the keys pressed to paste. Shift+Insert pastes in
    /// terminals as well as editors and browsers; Ctrl+V does not paste in
    /// most terminals.</summary>
    public PasteKeys PasteKeys { get; init; } = PasteKeys.ShiftInsert;

    /// <summary>Clean-up: drop fillers and spoken padding ("so basically, I
    /// wanted to say that…"). On by default, like the Mac.</summary>
    public bool DropPadding { get; init; } = true;

    /// <summary>Clean-up: "Clean up what I say" with the on-device model. Stored
    /// on by default like the Mac (<c>cleanup.enabled</c>), but it shows off and
    /// nothing runs until a clean-up model is installed.</summary>
    public bool CleanupEnabled { get; init; } = true;

    /// <summary>The chosen clean-up model ("e2b", "e4b", "e12b"); null or one this
    /// machine's memory doesn't allow: the default for its memory.</summary>
    public string? CleanupModelId { get; init; }

    /// <summary>Clean-up: "Polish like an editor" (the model may also cut filler,
    /// padding and abandoned starts). On by default, like the Mac.</summary>
    public bool PolishCleanup { get; init; } = true;

    /// <summary>Clean-up: format for the app I'm in (no closing period in chat,
    /// no line breaks in terminals). On by default, like the Mac.</summary>
    public bool FormatForApp { get; init; } = true;

    /// <summary>Ask GitHub every few hours whether a newer version exists
    /// (only the version number is fetched). On by default, like the Mac.</summary>
    public bool CheckForUpdates { get; init; } = true;

    /// <summary>Keep each dictation's audio next to the history (off by
    /// default, like the Mac). Stays on this computer.</summary>
    public bool KeepRecordings { get; init; }

    /// <summary>Start UFlow when you log in (on by default, like the Mac).</summary>
    public bool OpenAtLogin { get; init; } = true;

    /// <summary>What the user speaks (Settings → Language, tray → Language).
    /// English by default, so nothing changes for existing users.</summary>
    public Bangla.LanguageMode Language { get; init; } = Bangla.LanguageMode.English;

    /// <summary>"Transcribe long Bangla while I talk": after 10 s, Bangla is
    /// transcribed at each pause while the user keeps talking. On by default,
    /// like the Mac.</summary>
    public bool ChunkBanglaWhileTalking { get; init; } = true;

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static Settings Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return new Settings();
            var text = File.ReadAllText(path);
            var s = JsonSerializer.Deserialize<Settings>(text, Json) ?? new Settings();
            // Files from before 0.5 carry the old Right-Ctrl+Y toggle mode but
            // no Hotkey: they move to the new default, which is hold.
            return s.Hotkey is null ? s with { HotkeyMode = HotkeyMode.Hold } : s;
        }
        catch (Exception ex)
        {
            Log.Warn("settings", $"unreadable ({ex.GetType().Name}); using defaults");
            return new Settings();
        }
    }

    public void Save(string path)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(this, Json));
        }
        catch (Exception ex)
        {
            Log.Warn("settings", $"save failed: {ex.GetType().Name}");
        }
    }

    /// <summary>Cycles System → Light → Dark → System, which is the whole control.</summary>
    public Settings NextAppearance() => this with
    {
        Appearance = Appearance switch
        {
            Appearance.System => Appearance.Light,
            Appearance.Light => Appearance.Dark,
            _ => Appearance.System,
        },
    };
}

using System.Text.Json;
using System.Text.Json.Serialization;

namespace UFlow.Core;

/// <summary>Light and dark are switchable independently of the Windows app theme.</summary>
public enum Appearance { System, Light, Dark }

/// <summary>
/// User settings, as plain JSON next to the dictionary and history. Small and
/// hand-editable on purpose; there is nothing here worth a schema.
/// </summary>
public sealed record Settings
{
    public Appearance Appearance { get; init; } = Appearance.System;

    /// <summary>Toggle (default, matches the documented Right-Ctrl+Y behaviour)
    /// or Hold (record only while the chord is physically held). Hand-edit
    /// this file to switch — same philosophy as the dictionary being a plain
    /// text file.</summary>
    public HotkeyMode HotkeyMode { get; init; } = HotkeyMode.Toggle;

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static Settings Load(string path)
    {
        try
        {
            return File.Exists(path)
                ? JsonSerializer.Deserialize<Settings>(File.ReadAllText(path), Json) ?? new Settings()
                : new Settings();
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

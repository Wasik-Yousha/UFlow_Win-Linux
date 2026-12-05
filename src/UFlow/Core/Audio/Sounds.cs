namespace UFlow.Core.Audio;

/// <summary>The transport-key voices, same set as the Mac's Tok.Sfx.</summary>
public enum Sfx { RecordDown, StopDown, KeyUp, TabSwitch, Copy, Add, Delete, Error }

/// <summary>
/// Plays the synthesized key clicks. Call sites use only this facade:
/// <c>Sounds.Play(Sfx.Copy)</c>. Honours the Settings → Sounds switch.
/// </summary>
public static class Sounds
{
    /// <summary>Mirrors Settings.Sounds; set at startup and on change.</summary>
    public static bool Enabled { get; set; } = true;

    /// <summary>The backend; null until SoundKit is wired, which makes Play a no-op.</summary>
    public static Action<Sfx>? Backend { get; set; }

    public static void Play(Sfx sfx)
    {
        if (!Enabled) return;
        try { Backend?.Invoke(sfx); } catch { /* a click must never break anything */ }
    }
}

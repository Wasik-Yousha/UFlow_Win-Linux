namespace UFlow.Core.Bangla;

/// <summary>
/// What the user speaks: the Mac's <c>SpeechLanguage</c>, same cases, same
/// labels. English runs on Parakeet exactly as before. The Bangla modes run
/// on-device Whisper (whisper.cpp through Whisper.net), and the "English +"
/// modes and Automatic also run Parakeet alongside, which writes any sentence
/// spoken in English.
/// </summary>
/// <remarks>Persisted by name in settings.json; never rename a member.</remarks>
public enum LanguageMode
{
    English,
    /// <summary>One mode for both: English sentences go to the English model,
    /// anything with Bangla to the Bangla model, typed in Bangla script.</summary>
    Auto,
    Banglish,
    Bangla,
    BanglaOnly,
}

/// <summary>Which Whisper model a mode runs on.</summary>
public enum WhisperModelKind
{
    /// <summary>Bengali.AI 2023 winner (whisper-medium, q6_k): best pure Bangla;
    /// writes English words in Bangla script.</summary>
    Bangla,
    /// <summary>kayees/whisper-medium-bn-en-cs (q5_0): the code-switch fine-tune that
    /// keeps English words in English letters mid-sentence.</summary>
    CodeSwitch,
}

public static class LanguageModes
{
    /// <summary>In the Mac's menu order.</summary>
    public static readonly IReadOnlyList<LanguageMode> All =
        [LanguageMode.English, LanguageMode.Auto, LanguageMode.Banglish, LanguageMode.Bangla, LanguageMode.BanglaOnly];

    public static bool UsesWhisper(this LanguageMode m) => m != LanguageMode.English;

    /// <summary>The English model listens alongside Whisper and takes the
    /// sentences that were spoken in English.</summary>
    public static bool UsesEnglishCompanion(this LanguageMode m) =>
        m is LanguageMode.Banglish or LanguageMode.Bangla or LanguageMode.Auto;

    /// <summary>Runs on the Bangla-only model, not the code-switch one. (On the
    /// Mac, macOS 15+ uses Indic-Transcribe-Flex here; this port has the Mac's
    /// macOS 14 path, Whisper.)</summary>
    public static bool UsesBanglaModel(this LanguageMode m) =>
        m is LanguageMode.BanglaOnly or LanguageMode.Auto;

    public static WhisperModelKind? WhisperModel(this LanguageMode m) =>
        !m.UsesWhisper() ? null : m.UsesBanglaModel() ? WhisperModelKind.Bangla : WhisperModelKind.CodeSwitch;

    /// <summary>Banglish: Bangla script is romanized at the end (after clean-up).</summary>
    public static bool Romanizes(this LanguageMode m) => m == LanguageMode.Banglish;

    /// <summary>Caption on the recording HUD.</summary>
    public static string ShortLabel(this LanguageMode m) => m switch
    {
        LanguageMode.Auto => "Auto",
        LanguageMode.Banglish => "Banglish",
        LanguageMode.Bangla => "EN+বাংলা",
        LanguageMode.BanglaOnly => "বাংলা",
        _ => "EN",
    };

    public static string Label(this LanguageMode m) => m switch
    {
        LanguageMode.Auto => "Automatic (English + Bangla)",
        LanguageMode.Banglish => "English + Banglish",
        LanguageMode.Bangla => "English + Bangla",
        LanguageMode.BanglaOnly => "Bangla",
        _ => "English",
    };

    /// <summary>The Mac's descriptions, with this port's models and sizes.</summary>
    public static string Detail(this LanguageMode m) => m switch
    {
        LanguageMode.Auto =>
            "Speak English, Bangla or both — no switching. English sentences are typed by the English model the moment you let go; anything with Bangla goes to the Bangla model and is typed in Bangla script (English words inside a Bangla sentence too, like \"মিটিং\"). One-time 640 MB download.",
        LanguageMode.Banglish =>
            "English words stay English and Bangla is typed as Banglish, even in the same sentence (\"My name is Yusha mane amar nam iusha\"). One-time 539 MB download; text appears a moment after you let go.",
        LanguageMode.Bangla =>
            "English words stay English and Bangla is typed in Bangla script, even in the same sentence (\"My name is Yusha মানে আমার নাম ইউশা\"). One-time 539 MB download; text appears a moment after you let go.",
        LanguageMode.BanglaOnly =>
            "Everything is typed in Bangla script, English words included (\"মিটিং\"). One-time 640 MB download. Text appears a moment after you let go.",
        _ => "Parakeet, on this computer. Fastest; English only.",
    };

    /// <summary>The CLI names (<c>--transcribe-lang</c>), the Mac's raw values.</summary>
    public static string CliName(this LanguageMode m) => m switch
    {
        LanguageMode.Auto => "auto",
        LanguageMode.Banglish => "banglish",
        LanguageMode.Bangla => "bangla",
        LanguageMode.BanglaOnly => "banglaOnly",
        _ => "english",
    };

    public static LanguageMode? Parse(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        foreach (var m in All)
            if (string.Equals(m.CliName(), name, StringComparison.OrdinalIgnoreCase)
                || string.Equals(m.ToString(), name, StringComparison.OrdinalIgnoreCase))
                return m;
        return name.Trim().ToLowerInvariant() switch
        {
            "bangla-only" or "bn" => LanguageMode.BanglaOnly,
            "en" => LanguageMode.English,
            _ => null,
        };
    }
}

using System.IO.Compression;

namespace UFlow.Core.Bangla;

/// <summary>
/// "Is this a real English word?" — the question the Mac asks NSSpellChecker
/// when routing Bangla dictations. Windows and Linux have no spell checker
/// UFlow can rely on, so this is SCOWL's size-50 American English list (63k
/// words, 168 KB gzipped, embedded; see english-words.LICENSE.txt). Loaded on
/// first use, so English-only users never pay for it.
/// </summary>
public static class EnglishLexicon
{
    private static readonly Lazy<HashSet<string>> Words = new(Load);

    /// <summary>
    /// Common Bangla words that an English dictionary also accepts (the Mac's
    /// <c>banglaLookalikes</c>, plus the SCOWL words found to collide with
    /// common Banglish).
    /// </summary>
    public static readonly IReadOnlySet<string> BanglaLookalikes = new HashSet<string>
    {
        "bolo", "cholo", "ji", "jee", "g", "ki", "key", "he", "na", "nah", "ha", "haa", "hum", "hmm",
        "to", "tho", "je", "jao", "khao", "dao", "nao", "aro", "shono", "dekho", "keno", "acha",
        // SCOWL words that are everyday Banglish.
        "ache", "mane", "din", "eta", "re", "ami", "ar", "o", "e",
    };

    /// <summary>A real English word (lower-cased, bare letters only), not a Bangla look-alike.</summary>
    public static bool IsRealEnglish(string word)
    {
        var bare = Bare(word);
        if (bare.Length == 0 || BanglaLookalikes.Contains(bare)) return false;
        if (!bare.All(c => c is >= 'a' and <= 'z' or '\'')) return false;
        return Contains(bare);
    }

    /// <summary>Lexicon membership only (no look-alike exclusion). Handles
    /// common inflections and contractions SCOWL lists separately or not at all.</summary>
    public static bool Contains(string bare)
    {
        var words = Words.Value;
        if (words.Contains(bare)) return true;
        // Contractions: "don't", "i'm", "we're" → their stem is a word.
        var apostrophe = bare.IndexOf('\'');
        if (apostrophe > 0) return words.Contains(bare[..apostrophe]);
        return false;
    }

    /// <summary>Lower-cased, leading/trailing punctuation removed; inner
    /// apostrophes kept (curly ones made straight).</summary>
    public static string Bare(string word) =>
        WhisperOutputFilter.TrimPunctuation(word.Replace('’', '\'')).ToLowerInvariant();

    private static HashSet<string> Load()
    {
        var set = new HashSet<string>(70_000, StringComparer.Ordinal);
        try
        {
            using var raw = typeof(EnglishLexicon).Assembly.GetManifestResourceStream("UFlow.Core.Bangla.english-words.txt.gz");
            if (raw is null) return set;
            using var gz = new GZipStream(raw, CompressionMode.Decompress);
            using var reader = new StreamReader(gz);
            while (reader.ReadLine() is { } line)
                if (line.Length > 0) set.Add(line);
        }
        catch (Exception ex)
        {
            Log.Warn("lexicon", $"English word list unreadable: {ex.GetType().Name}");
        }
        return set;
    }
}

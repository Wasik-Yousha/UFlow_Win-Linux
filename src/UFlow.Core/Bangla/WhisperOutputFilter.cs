using System.Text.RegularExpressions;

namespace UFlow.Core.Bangla;

/// <summary>
/// Drops what Whisper writes that nobody said. The Mac's
/// <c>WhisperOutputFilter</c>, ported as is. Three known failure modes:
/// <list type="bullet">
/// <item>non-speech annotations: "[BLANK_AUDIO]", "(music)", "♪";</item>
/// <item>repetition loops on short clips, which whisper.cpp's own entropy
/// check skips below 32 tokens ("ami jabo ami jabo ami jabo…");</item>
/// <item>prompt echo: on near-silence Whisper can return its initial prompt.</item>
/// </list>
/// Plus the 1.5 rule: a dictation that is exactly a phantom phrase ("Thank
/// you", "ধন্যবাদ") is dropped when Whisper itself doubted anyone spoke.
/// </summary>
public static class WhisperOutputFilter
{
    /// <summary>What Whisper writes over near-silence (its training subtitles).</summary>
    public static readonly IReadOnlySet<string> Phantoms = new HashSet<string>
    {
        "thank you", "thanks", "thank you so much", "thanks for watching", "thank you for watching",
        "please subscribe", "subscribe", "like and subscribe", "you", "bye", "bye bye",
        "ধন্যবাদ", "সাবস্ক্রাইব", "সাবস্ক্রাইব করুন",
    };

    /// <summary>No-speech probability at or above which a phantom phrase is
    /// dropped. The Mac's value: these fine-tunes are uncalibrated, so it sits
    /// above FreeFlow's 0.1.</summary>
    public const float PhantomNoSpeech = 0.25f;

    private static readonly Regex Annotations = new(@"\[[^\]]*\]|\([^)]*\)|[♪♫�]", RegexOptions.Compiled);
    private static readonly Regex SpaceBeforePunct = new(@"\s+([,.!?।])", RegexOptions.Compiled);
    private static readonly Regex NotLetter = new(@"[^\p{L}\p{M}\s]", RegexOptions.Compiled);

    /// <param name="text">Whisper's raw text.</param>
    /// <param name="prompt">The initial prompt (UFlow sends none: "").</param>
    /// <param name="noSpeech">The highest no-speech probability over the segments.</param>
    public static string Apply(string text, string prompt = "", float noSpeech = 0)
    {
        var stripped = SpaceBeforePunct.Replace(Annotations.Replace(text ?? "", " "), "$1");
        var output = string.Join(' ', CollapseRepeats(Words(stripped)));
        // Three words or more found verbatim in the prompt is an echo.
        var core = TrimPunctuationAndSpace(output);
        if (core.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length >= 3 && prompt.Length > 0 && prompt.Contains(core))
            return "";
        var bare = string.Join(' ', Words(NotLetter.Replace(core.ToLowerInvariant(), "")));
        if (noSpeech >= PhantomNoSpeech && Phantoms.Contains(bare)) return "";
        return output;
    }

    /// <summary>Any run of 1–8 words repeated <paramref name="minRepeats"/> or more
    /// times in a row keeps one copy. (A deliberate "no no no" also becomes "no".)</summary>
    public static List<string> CollapseRepeats(IReadOnlyList<string> input, int minRepeats = 3)
    {
        var words = input.ToList();
        var keys = words.Select(w => TrimPunctuation(w).ToLowerInvariant()).ToList();
        for (var n = 1; n <= 8; n++)
        {
            var i = 0;
            while (i + n * minRepeats <= keys.Count)
            {
                var reps = 1;
                while (i + (reps + 1) * n <= keys.Count && SameRun(keys, i, i + reps * n, n)) reps++;
                if (reps >= minRepeats)
                {
                    words.RemoveRange(i + n, (reps - 1) * n);
                    keys.RemoveRange(i + n, (reps - 1) * n);
                }
                i++;
            }
        }
        return words;
    }

    private static bool SameRun(List<string> keys, int a, int b, int n)
    {
        for (var k = 0; k < n; k++)
            if (keys[a + k] != keys[b + k]) return false;
        return true;
    }

    internal static string[] Words(string s) =>
        s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    internal static string TrimPunctuation(string s)
    {
        int a = 0, b = s.Length;
        while (a < b && char.IsPunctuation(s[a])) a++;
        while (b > a && char.IsPunctuation(s[b - 1])) b--;
        return s[a..b];
    }

    private static string TrimPunctuationAndSpace(string s)
    {
        int a = 0, b = s.Length;
        while (a < b && (char.IsPunctuation(s[a]) || s[a] == ' ' || s[a] == '\t')) a++;
        while (b > a && (char.IsPunctuation(s[b - 1]) || s[b - 1] == ' ' || s[b - 1] == '\t')) b--;
        return s[a..b];
    }
}

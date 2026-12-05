using System.Text;
using System.Text.RegularExpressions;

namespace UFlow.Core.Text;

/// <summary>
/// Phrases that announce speech instead of saying anything: "আচ্ছা শোনো,
/// তোমাকে একটা কথা বলি, সেটা হচ্ছে যে, যেটা বলছিলাম — কালকে আমাদের একটা
/// event আছে" is, written down, "কালকে আমাদের একটা event আছে". Removed only
/// when more speech follows, so a phrase is never the whole message. Only
/// deletes: every word that stays is exactly as spoken.
///
/// Phrases with an ordinary meaning are matched only in their padding form:
/// "সেটা হচ্ছে যে" (not "সেটা হচ্ছে না", that's not happening), and
/// "যেটা বলছিলাম" only right after other padding or at the start ("আমি যেটা
/// বলছিলাম সেটা ভুল" keeps it).
///
/// Port of the Mac's <c>PaddingFilter</c> (TranscriptProcessor.swift); the word
/// lists are copied verbatim.
/// </summary>
public static class PaddingFilter
{
    /// <summary>Always padding when more follows. Longest phrase first.</summary>
    public static readonly IReadOnlyList<string[]> Phrases = Prepare(
    [
        "তোমাকে একটা কথা বলতে চাচ্ছি", "তোমাকে একটা কথা বলতে চাই", "তোমাকে একটা কথা বলার ছিল",
        "তোমাকে একটা জিনিস বলতে চাচ্ছি", "তোমাকে একটা জিনিস বলার ছিল", "তোমাকে একটা কথা বলি",
        "তোমাকে একটা জিনিস বলি", "তোমাকে এটার কথা বলতে চাচ্ছি", "একটা কথা বলি",
        "আপনাকে একটা কথা বলি", "আপনাকে একটা কথা বলতে চাচ্ছি",
        "সেটা হচ্ছে আচ্ছা শোনো", "সেটা হচ্ছে আচ্ছা শুনো", "সেটা হচ্ছে যে", "ব্যাপারটা হচ্ছে যে", "কথাটা হচ্ছে যে", "কথা হচ্ছে যে",
        "আমার কথাটা খেয়াল করছ", "আমার কথাটা খেয়াল করছো", "আমার কথাটা খেয়াল করো", "আমার কথাটা খেয়াল করেছ",
        "আমার কথাটা খেয়াল করেছো", "আমার কথাটা শোনো", "আমার কথাটা শুনো",
        "আচ্ছা শোনো", "আচ্ছা শুনো", "আচ্ছা শোন", "আচ্ছা শুন",
        "let me tell you something", "the thing is that", "the thing is", "what i'm trying to say is",
        "you know what i mean", "as i was saying",
    ]);

    /// <summary>Padding only right after other padding, or at the very start.</summary>
    public static readonly IReadOnlyList<string[]> Resumes = Prepare(
    [
        "যেটা বলছিলাম", "যেটা বলতেছিলাম", "যেটা বলতেছি", "যা বলছিলাম", "যেটা বলতেছিলাম যে",
    ]);

    /// <summary>Speech that must follow a phrase for it to go.</summary>
    public const int MinFollowing = 2;

    private static IReadOnlyList<string[]> Prepare(string[] phrases) =>
        phrases.Select(p => p.Normalize(NormalizationForm.FormC).Split(' ', StringSplitOptions.RemoveEmptyEntries))
               .OrderByDescending(p => p.Length)
               .ToArray();

    // Swift compares strings by canonical equivalence (য় precomposed or
    // decomposed is the same word); NFC on both sides gives C# the same answer.
    private static string Key(string word) =>
        TextChars.Trim(word.ToLowerInvariant(), TextChars.IsPunctuationOrSymbol).Normalize(NormalizationForm.FormC);

    public static string Apply(string text)
    {
        var words = TextChars.Words(text);
        if (words.Length <= MinFollowing) return text;

        var output = new List<string>();
        var i = 0;
        var lastWasPadding = true; // the start counts as "after padding"
        while (i < words.Length)
        {
            bool Matches(string[] phrase)
            {
                if (i + phrase.Length + MinFollowing > words.Length) return false;
                for (var k = 0; k < phrase.Length; k++)
                    if (phrase[k] != Key(words[i + k])) return false;
                return true;
            }

            var phrase = Phrases.FirstOrDefault(Matches)
                ?? (lastWasPadding ? Resumes.FirstOrDefault(Matches) : null);
            if (phrase is not null)
            {
                // A sentence end on the phrase's last word belongs to the text before it.
                var lastWord = words[i + phrase.Length - 1];
                var end = lastWord[^1];
                if (".?!।".Contains(end) && output.Count > 0)
                {
                    var prev = output.Count - 1;
                    output[prev] = output[prev].Trim(',', ';', ':') + end;
                }
                i += phrase.Length;
                lastWasPadding = true;
                continue;
            }
            output.Add(words[i]);
            lastWasPadding = false;
            i++;
        }
        if (output.Count == words.Length) return text;

        // An English sentence start left lower-case by the cut gets its capital.
        if (output.Count > 0 && output[0].Length > 0)
        {
            var c = output[0][0];
            if (char.IsLower(c) && c < 128 && text.Length > 0 && char.IsUpper(text[0]))
                output[0] = char.ToUpperInvariant(c) + output[0][1..];
        }
        return string.Join(' ', output);
    }
}

/// <summary>
/// Tidies punctuation the pipeline can leave behind: ",,," → ",", ",." → ".",
/// " ," → ",". Never touches a word. Port of the Mac's <c>PunctuationTidy</c>.
/// </summary>
public static class PunctuationTidy
{
    private static readonly (Regex Pattern, string Replacement)[] Rules =
    [
        (new Regex(@"\s+([,;:.!?।])", RegexOptions.CultureInvariant), "$1"),
        (new Regex(@"[,;:]+([.!?।])", RegexOptions.CultureInvariant), "$1"),
        (new Regex(@",{2,}", RegexOptions.CultureInvariant), ","),
        (new Regex(@"([.!?।])[,;:]+", RegexOptions.CultureInvariant), "$1"),
    ];

    public static string Apply(string text)
    {
        foreach (var (pattern, replacement) in Rules)
            text = pattern.Replace(text, replacement);
        return text;
    }
}

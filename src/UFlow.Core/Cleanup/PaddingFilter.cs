using System.Text;

namespace UFlow.Core.Cleanup;

/// <summary>
/// Spoken padding: phrases that announce speech instead of saying anything.
/// "আচ্ছা শোনো, তোমাকে একটা কথা বলি, সেটা হচ্ছে যে, যেটা বলছিলাম — কালকে
/// আমাদের একটা event আছে" is, written down, "কালকে আমাদের একটা event আছে".
/// Removed only when more speech follows, so a phrase is never the whole
/// message. Only deletes: every word that stays is exactly as spoken.
///
/// Phrases with an ordinary meaning are matched only in their padding form:
/// "সেটা হচ্ছে যে" (not "সেটা হচ্ছে না", that's not happening), and "যেটা
/// বলছিলাম" only right after other padding or at the start ("আমি যেটা
/// বলছিলাম সেটা ভুল" keeps it).
///
/// Port of the Mac's <c>PaddingFilter</c> (TranscriptProcessor.swift). On the
/// Mac it is not part of the clean-up step itself: it runs before it (Settings
/// → Clean-up → drop padding, on by default) as
/// <c>PaddingFilter.apply(FillerFilter.apply(text))</c>, and its lists differ
/// slightly from polish.py's <c>padding()</c>. <see cref="CleanupPipeline.RunAsync"/>
/// does not call it; the caller decides.
/// </summary>
public static class PaddingFilter
{
    /// <summary>PaddingFilter.phrases (Swift)</summary>
    private static readonly string[] PhraseList = { "তোমাকে একটা কথা বলতে চাচ্ছি", "তোমাকে একটা কথা বলতে চাই", "তোমাকে একটা কথা বলার ছিল", "তোমাকে একটা জিনিস বলতে চাচ্ছি", "তোমাকে একটা জিনিস বলার ছিল", "তোমাকে একটা কথা বলি", "তোমাকে একটা জিনিস বলি", "তোমাকে এটার কথা বলতে চাচ্ছি", "একটা কথা বলি", "আপনাকে একটা কথা বলি", "আপনাকে একটা কথা বলতে চাচ্ছি", "সেটা হচ্ছে আচ্ছা শোনো", "সেটা হচ্ছে আচ্ছা শুনো", "সেটা হচ্ছে যে", "ব্যাপারটা হচ্ছে যে", "কথাটা হচ্ছে যে", "কথা হচ্ছে যে", "আমার কথাটা খেয়াল করছ", "আমার কথাটা খেয়াল করছো", "আমার কথাটা খেয়াল করো", "আমার কথাটা খেয়াল করেছ", "আমার কথাটা খেয়াল করেছো", "আমার কথাটা শোনো", "আমার কথাটা শুনো", "আচ্ছা শোনো", "আচ্ছা শুনো", "আচ্ছা শোন", "আচ্ছা শুন", "let me tell you something", "the thing is that", "the thing is", "what i'm trying to say is", "you know what i mean", "as i was saying" };
    /// <summary>PaddingFilter.resumes (Swift)</summary>
    private static readonly string[] ResumeList = { "যেটা বলছিলাম", "যেটা বলতেছিলাম", "যেটা বলতেছি", "যা বলছিলাম", "যেটা বলতেছিলাম যে" };

    /// <summary>Always padding when more follows (longest first).</summary>
    private static readonly string[][] Phrases = PhraseList.Select(p => p.Split(' ')).OrderByDescending(p => p.Length).ToArray();

    /// <summary>Padding only right after other padding, or at the very start (longest first).</summary>
    private static readonly string[][] Resumes = ResumeList.Select(p => p.Split(' ')).OrderByDescending(p => p.Length).ToArray();

    /// <summary>Speech that must follow a phrase for it to go.</summary>
    public const int MinFollowing = 2;

    public static string Apply(string text)
    {
        var words = SwiftText.SplitWhitespace(text);
        if (words.Length <= MinFollowing) return text;
        static string Key(string w) => SwiftText.TrimPunctuationAndSymbols(PyText.Lower(w));
        var out_ = new List<string>();
        int i = 0;
        bool lastWasPadding = true;            // the start counts as "after padding"
        while (i < words.Length)
        {
            bool Matches(string[] phrase)
            {
                if (i + phrase.Length + MinFollowing > words.Length) return false;
                for (int k = 0; k < phrase.Length; k++)
                    if (phrase[k] != Key(words[i + k])) return false;
                return true;
            }
            var phrase = Phrases.FirstOrDefault(Matches) ?? (lastWasPadding ? Resumes.FirstOrDefault(Matches) : null);
            if (phrase is not null)
            {
                // A sentence end on the phrase's last word belongs to the text before it.
                var lastWord = words[i + phrase.Length - 1];
                char end = lastWord[^1];
                if (".?!।".IndexOf(end) >= 0 && out_.Count > 0)
                    out_[^1] = out_[^1].Trim(',', ';', ':') + end;
                i += phrase.Length;
                lastWasPadding = true;
                continue;
            }
            out_.Add(words[i]);
            lastWasPadding = false;
            i++;
        }
        if (out_.Count == words.Length) return text;
        // An English sentence start left lower-case by the cut gets its capital.
        var first = out_.Count > 0 ? out_[0] : null;
        if (first is { Length: > 0 } && first[0] < 128 && char.IsLower(first[0])
            && Rune.TryGetRuneAt(text, 0, out var t0) && Rune.IsUpper(t0))
        {
            out_[0] = char.ToUpperInvariant(first[0]) + first[1..];
        }
        return string.Join(" ", out_);
    }
}

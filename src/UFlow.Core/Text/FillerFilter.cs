using System.Text;
using System.Text.RegularExpressions;

namespace UFlow.Core.Text;

/// <summary>
/// Strips hesitation sounds ("um", "uh", "ah", "aa", "hmm") before the
/// dictionary pass. Written as patterns rather than a word list, so stretched
/// forms ("ummm", "uhhh", "aaah") need no entries of their own.
///
/// Port of the Mac's <c>FillerFilter</c> (TranscriptProcessor.swift). Deliberately
/// left alone because they are real words: "er"/"err", "mm", "uh-huh", capital
/// "AA" (batteries), and "ah" inside a word ("Ahmed", "aha").
/// </summary>
public static class FillerFilter
{
    // The comma on either side goes too: the engine writes fillers as ", uh,"
    // so "the build is, uh, ready" must not keep one of them.
    // [\w\p{M}] stands in for ICU's \w, which (unlike .NET's) includes spacing
    // combining marks such as Bangla vowel signs.
    private static readonly Regex Filler = new(
        @"(?:[,;]\s*)?(?<![\w\p{M}'-])(?:u+h+|u+h*m+|e+r+m+|h+m+|m{3,}|a+h+|(?-i:[Aa]a+h*))(?![\w\p{M}'-])[,;]?\s*",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Punctuation orphaned by a removal, repaired in this order.</summary>
    private static readonly (Regex Pattern, string Replacement)[] Tidy =
    [
        (new Regex(@"([.!?])\s+[.!?](?=\s|$)", RegexOptions.CultureInvariant), "$1"), // "Yes. . Okay" -> "Yes. Okay"
        (new Regex(@"\s+([,.;:!?])", RegexOptions.CultureInvariant), "$1"),           // "think ."     -> "think."
        (new Regex(@"[,;]+([.!?])", RegexOptions.CultureInvariant), "$1"),            // "think,."     -> "think."
        (new Regex(@"^[\s,;.!?]+", RegexOptions.CultureInvariant), ""),               // ". Hello"     -> "Hello"
        (new Regex(@"[\s,;]+$", RegexOptions.CultureInvariant), ""),                  // "mean it, "   -> "mean it"
        (new Regex(@" {2,}", RegexOptions.CultureInvariant), " "),
    ];

    public static string Apply(string text)
    {
        var matches = Filler.Matches(text);
        // No filler, no rewrite: tidying is never applied to clean text.
        if (matches.Count == 0) return text;

        var output = new StringBuilder(text.Length);
        var cursor = 0;
        var capitalizeNext = false;
        foreach (Match match in matches)
        {
            Append(text[cursor..match.Index], output, ref capitalizeNext);
            // A filler that opened a sentence hands its capital to the next
            // word. An ellipsis ("Wait... um, what?") does not end a sentence.
            var before = TextChars.TrimInlineWhitespace(output.ToString());
            if (before.Length == 0 || (".!?".Contains(before[^1]) && !before.EndsWith("..", StringComparison.Ordinal)))
                capitalizeNext = true;
            // A space stands in for the removed filler; the tidy pass collapses doubles.
            output.Append(' ');
            cursor = match.Index + match.Length;
        }
        Append(text[cursor..], output, ref capitalizeNext);

        var result = output.ToString();
        foreach (var (pattern, replacement) in Tidy)
            result = pattern.Replace(result, replacement);
        return result.Trim();
    }

    private static void Append(string segment, StringBuilder output, ref bool capitalize)
    {
        var i = capitalize ? IndexOfLetter(segment) : -1;
        if (i < 0) { output.Append(segment); return; }
        output.Append(segment, 0, i)
              .Append(char.ToUpperInvariant(segment[i]))
              .Append(segment, i + 1, segment.Length - i - 1);
        capitalize = false;
    }

    private static int IndexOfLetter(string s)
    {
        for (var i = 0; i < s.Length; i++)
            if (char.IsLetter(s[i])) return i;
        return -1;
    }
}

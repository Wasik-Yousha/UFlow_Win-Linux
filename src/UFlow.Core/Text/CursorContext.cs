namespace UFlow.Core.Text;

/// <summary>
/// Fits a dictation to the few characters before the insertion point, so text
/// dropped into the middle of a sentence fits it: no capital on its first word,
/// and a space where one is missing. Port of the pure half of the Mac's
/// <c>CursorContext</c> (CorrectionWatcher.swift); reading those characters
/// (UI Automation / AT-SPI) is platform code and lives elsewhere.
/// </summary>
public static class CursorContext
{
    /// <summary>
    /// <paramref name="before"/>: the characters just before the cursor (the
    /// Mac reads up to three); <c>null</c> when unknown, <c>""</c> at the very
    /// start of the field. Changes only the first letter's case and a leading
    /// space — never a word.
    /// </summary>
    /// <param name="isOrdinary">True for a plain dictionary word (lower-cased).
    /// The Mac asks the system spell checker. Only such a word loses its
    /// capital, so names, "I" and acronyms keep theirs. When null, no word
    /// counts as ordinary and the capital is always kept.</param>
    public static string Fit(string text, string? before, Func<string, bool>? isOrdinary = null)
    {
        if (string.IsNullOrEmpty(before) || string.IsNullOrEmpty(text)) return text;
        var last = before[^1];
        var first = text[0];

        // On a fresh line: a new paragraph, nothing to fit. ("\r" too, for Windows.)
        for (var k = before.Length - 1; k >= 0 && char.IsWhiteSpace(before[k]); k--)
            if (before[k] is '\n' or '\r') return text;

        var output = text;

        // Still inside a sentence: "and " + "Send it" → "and send it".
        if (isOrdinary is not null && IsInsideSentence(before))
        {
            var length = 0;
            while (length < output.Length && (TextChars.IsLetter(output[length]) || output[length] == '\'')) length++;
            var word = output[..length];
            var lower = word.ToLowerInvariant();
            if (word.Length > 1 && char.IsUpper(word[0])
                && string.Equals(word[1..], lower[1..], StringComparison.Ordinal)
                && isOrdinary(lower))
            {
                output = lower + output[length..];
            }
        }

        // Words touching: "and" + "send" → "and send". Not after an opening
        // bracket, quote or symbol that belongs to the next word.
        if (!char.IsWhiteSpace(last) && !"([{\"'“‘/@#_`<".Contains(last)
            && (TextChars.IsLetter(first) || TextChars.IsNumber(first)))
        {
            output = " " + output;
        }
        return output;
    }

    /// <summary>
    /// Whether text typed after <paramref name="before"/> continues a sentence
    /// (the case where the first word loses its capital). Null when unknown.
    /// </summary>
    public static bool? IsMidSentence(string? before)
    {
        if (before is null) return null;
        if (before.Length == 0) return false;
        for (var k = before.Length - 1; k >= 0 && char.IsWhiteSpace(before[k]); k--)
            if (before[k] is '\n' or '\r') return false;
        return IsInsideSentence(before);
    }

    /// <summary>The last non-blank character is a letter, digit or , ; - – — (and not a sentence end).</summary>
    private static bool IsInsideSentence(string before)
    {
        var k = before.Length - 1;
        while (k >= 0 && char.IsWhiteSpace(before[k])) k--;
        if (k < 0) return false;
        var solid = before[k];
        return !".!?।:…\"”»".Contains(solid)
            && (TextChars.IsLetter(solid) || TextChars.IsNumber(solid) || ",;-–—".Contains(solid));
    }
}

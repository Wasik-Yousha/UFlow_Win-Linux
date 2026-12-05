using System.Globalization;

namespace UFlow.Core.Text;

/// <summary>
/// Character classes that match what the Mac's Swift code means.
///
/// Swift tests a <c>Character</c> (a whole grapheme), C# a UTF-16 <c>char</c>.
/// For Bangla the two differ: "বো" is one Swift Character that is a letter, but
/// in C# its last char is the vowel sign "ো" (a combining mark), and
/// <c>char.IsLetter</c> says false. Where the Swift asks <c>.isLetter</c> about
/// the first or last character, these helpers count a combining mark as part
/// of the letter it is attached to.
/// </summary>
internal static class TextChars
{
    public static bool IsMark(char c) => CharUnicodeInfo.GetUnicodeCategory(c) is
        UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark;

    /// <summary>Swift <c>Character.isLetter</c>, approximately.</summary>
    public static bool IsLetter(char c) => char.IsLetter(c) || IsMark(c);

    /// <summary>Swift <c>Character.isNumber</c>.</summary>
    public static bool IsNumber(char c) => char.IsNumber(c);

    /// <summary>Foundation's <c>CharacterSet.alphanumerics</c>: categories L, M and N.</summary>
    public static bool IsAlphanumeric(char c) => char.IsLetter(c) || char.IsNumber(c) || IsMark(c);

    /// <summary>Foundation's <c>.punctuationCharacters ∪ .symbols</c>.</summary>
    public static bool IsPunctuationOrSymbol(char c) => char.IsPunctuation(c) || char.IsSymbol(c);

    /// <summary>Foundation's <c>CharacterSet.whitespaces</c>: space separators and tab, never a newline.</summary>
    public static bool IsInlineWhitespace(char c) =>
        c == '\t' || CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.SpaceSeparator;

    /// <summary><c>trimmingCharacters(in: .whitespaces)</c>.</summary>
    public static string TrimInlineWhitespace(string s)
    {
        int start = 0, end = s.Length;
        while (start < end && IsInlineWhitespace(s[start])) start++;
        while (end > start && IsInlineWhitespace(s[end - 1])) end--;
        return s[start..end];
    }

    /// <summary>Trims every char matching <paramref name="trim"/> from both ends.</summary>
    public static string Trim(string s, Func<char, bool> trim)
    {
        int start = 0, end = s.Length;
        while (start < end && trim(s[start])) start++;
        while (end > start && trim(s[end - 1])) end--;
        return s[start..end];
    }

    /// <summary>Splits on any whitespace run (Swift <c>split(whereSeparator: \.isWhitespace)</c>).</summary>
    public static string[] Words(string s)
    {
        var words = new List<string>();
        var i = 0;
        while (i < s.Length)
        {
            while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
            var start = i;
            while (i < s.Length && !char.IsWhiteSpace(s[i])) i++;
            if (i > start) words.Add(s[start..i]);
        }
        return words.ToArray();
    }
}

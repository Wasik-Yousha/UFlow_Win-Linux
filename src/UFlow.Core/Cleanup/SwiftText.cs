using System.Globalization;
using System.Text;

namespace UFlow.Core.Cleanup;

/// <summary>
/// The Swift/Foundation string operations the Mac's pipeline code (not the
/// guard) uses: <c>split(whereSeparator: \.isWhitespace)</c>,
/// <c>trimmingCharacters(in: .punctuationCharacters)</c> and friends.
/// Swift compares grapheme clusters with canonical equivalence; here words
/// are compared ordinally, which only differs for unnormalised input.
/// </summary>
internal static class SwiftText
{
    /// <summary><c>split(whereSeparator: \.isWhitespace)</c>: Unicode White_Space, no empty pieces.</summary>
    public static string[] SplitWhitespace(string s) =>
        s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    /// <summary><c>trimmingCharacters(in: .punctuationCharacters)</c> (general category P*).</summary>
    public static string TrimPunctuation(string s) => TrimWhere(s, IsPunctuation);

    /// <summary><c>trimmingCharacters(in: .punctuationCharacters.union(.symbols))</c> (P* and S*).</summary>
    public static string TrimPunctuationAndSymbols(string s) => TrimWhere(s, r => IsPunctuation(r) || IsSymbol(r));

    private static bool IsPunctuation(Rune r) => Rune.GetUnicodeCategory(r) is UnicodeCategory.ConnectorPunctuation
        or UnicodeCategory.DashPunctuation or UnicodeCategory.OpenPunctuation or UnicodeCategory.ClosePunctuation
        or UnicodeCategory.InitialQuotePunctuation or UnicodeCategory.FinalQuotePunctuation or UnicodeCategory.OtherPunctuation;

    private static bool IsSymbol(Rune r) => Rune.GetUnicodeCategory(r) is UnicodeCategory.MathSymbol
        or UnicodeCategory.CurrencySymbol or UnicodeCategory.ModifierSymbol or UnicodeCategory.OtherSymbol;

    private static string TrimWhere(string s, Func<Rune, bool> drop)
    {
        int a = 0, b = s.Length;
        while (a < b && Rune.TryGetRuneAt(s, a, out var r) && drop(r)) a += r.Utf16SequenceLength;
        while (b > a)
        {
            int start = b - 1;
            if (start > a && char.IsLowSurrogate(s[start]) && char.IsHighSurrogate(s[start - 1])) start--;
            if (!Rune.TryGetRuneAt(s, start, out var r) || !drop(r)) break;
            b = start;
        }
        return s[a..b];
    }
}

using System.Globalization;
using System.Text;

namespace UFlow.Core.Cleanup;

/// <summary>
/// Python <c>str</c> semantics for the clean-up guard. The guard is a port of
/// tools/cleanup-eval/guard.py (via the Mac's CleanupGuard.swift, which is
/// byte-for-byte equal to it), so text has to behave like a Python string:
/// <list type="bullet">
/// <item>Equality is ordinal (C# <c>==</c> and <c>StringComparer.Ordinal</c>): no
///   canonical equivalence, so Bangla "য়" as U+09AF U+09BC and as U+09DF stay
///   different words. Never use culture-sensitive StartsWith/EndsWith/IndexOf here.</item>
/// <item><c>split()</c>, <c>strip()</c> and regex <c>\s</c> use Python's whitespace
///   set (<see cref="IsSpace"/>), not <c>char.IsWhiteSpace</c>.</item>
/// <item><c>len</c> and <c>s[-2:]</c> count code points (<see cref="Suffix"/>).</item>
/// <item><c>lower()</c>/<c>upper()</c> use the full Unicode mappings (İ → i̇,
///   ß → SS) and the final-sigma rule.</item>
/// <item>Regex <c>\d</c> is any Unicode decimal digit, <c>\w</c> letters, numbers
///   and "_" (Bangla vowel signs are not <c>\w</c>).</item>
/// </list>
/// Every character the guard strips or tests for (punctuation, quotes) is in
/// the BMP, so char-level strip helpers are exact.
/// </summary>
internal static class PyText
{
    /// <summary>Python <c>str.isspace()</c> for one code point (also regex <c>\s</c>).</summary>
    public static bool IsSpace(int c) => c switch
    {
        >= 0x09 and <= 0x0D => true,
        >= 0x1C and <= 0x20 => true,
        0x85 or 0xA0 or 0x1680 => true,
        >= 0x2000 and <= 0x200A => true,
        0x2028 or 0x2029 or 0x202F or 0x205F or 0x3000 => true,
        _ => false,
    };

    /// <summary><c>str.split()</c>: runs of Python whitespace, no empty pieces.</summary>
    public static List<string> Split(string s)
    {
        var out_ = new List<string>();
        int start = -1;
        for (int i = 0; i < s.Length; i++)
        {
            if (IsSpace(s[i]))
            {
                if (start >= 0) { out_.Add(s[start..i]); start = -1; }
            }
            else if (start < 0) start = i;
        }
        if (start >= 0) out_.Add(s[start..]);
        return out_;
    }

    /// <summary><c>str.strip()</c>: Python whitespace on both ends.</summary>
    public static string Strip(string s)
    {
        int a = 0, b = s.Length;
        while (a < b && IsSpace(s[a])) a++;
        while (b > a && IsSpace(s[b - 1])) b--;
        return s[a..b];
    }

    /// <summary><c>str.strip(chars)</c></summary>
    public static string Strip(string s, string chars) => RStrip(LStrip(s, chars), chars);

    /// <summary><c>str.lstrip(chars)</c></summary>
    public static string LStrip(string s, string chars)
    {
        int a = 0;
        while (a < s.Length && chars.IndexOf(s[a]) >= 0) a++;
        return s[a..];
    }

    /// <summary><c>str.rstrip(chars)</c></summary>
    public static string RStrip(string s, string chars)
    {
        int b = s.Length;
        while (b > 0 && chars.IndexOf(s[b - 1]) >= 0) b--;
        return s[..b];
    }

    /// <summary>Python <c>s[-1:] in chars</c>: substring semantics, so an empty <c>s</c> counts as "in".</summary>
    public static bool TailIn(string s, string chars) => s.Length == 0 || chars.IndexOf(s[^1]) >= 0;

    /// <summary>The last code point of <paramref name="s"/> is <paramref name="c"/> (a BMP character).</summary>
    public static bool EndsWithChar(string s, char c) => s.Length > 0 && s[^1] == c;

    /// <summary><c>s[:-1]</c> (drops the last code point).</summary>
    public static string DropLast(string s)
    {
        if (s.Length == 0) return s;
        return s.Length >= 2 && char.IsLowSurrogate(s[^1]) && char.IsHighSurrogate(s[^2]) ? s[..^2] : s[..^1];
    }

    /// <summary>The trailing run of characters in <paramref name="chars"/>.</summary>
    public static string TrailingRun(string s, string chars)
    {
        int b = s.Length;
        while (b > 0 && chars.IndexOf(s[b - 1]) >= 0) b--;
        return s[b..];
    }

    /// <summary>The leading run of characters in <paramref name="chars"/>.</summary>
    public static string LeadingRun(string s, string chars)
    {
        int a = 0;
        while (a < s.Length && chars.IndexOf(s[a]) >= 0) a++;
        return s[..a];
    }

    /// <summary><c>len(s)</c> in code points.</summary>
    public static int Len(string s)
    {
        int n = 0;
        foreach (var _ in s.EnumerateRunes()) n++;
        return n;
    }

    /// <summary><c>s[-n:]</c> for n &gt; 0, in code points.</summary>
    public static string Suffix(string s, int n)
    {
        int i = s.Length;
        while (n > 0 && i > 0)
        {
            i--;
            if (i > 0 && char.IsLowSurrogate(s[i]) && char.IsHighSurrogate(s[i - 1])) i--;
            n--;
        }
        return s[i..];
    }

    /// <summary><c>str.lower()</c>: full lowercase mapping, with Python's final-sigma rule.</summary>
    public static string Lower(string s)
    {
        var runes = s.EnumerateRunes().ToArray();
        var sb = new StringBuilder(s.Length);
        for (int i = 0; i < runes.Length; i++)
        {
            int c = runes[i].Value;
            if (c == 0x0130) sb.Append("i̇");                         // İ: the only multi-code-point lowercase
            else if (c == 0x03A3) sb.Append(IsFinalSigma(runes, i) ? 'ς' : 'σ');
            else sb.Append(Rune.ToLowerInvariant(runes[i]).ToString());
        }
        return sb.ToString();
    }

    /// <summary><c>str.upper()</c>: full uppercase mapping (ß → SS, ŉ → ʼN, ...).</summary>
    public static string Upper(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var r in s.EnumerateRunes())
        {
            if (SpecialUpper.TryGetValue(r.Value, out var m)) sb.Append(m);
            else if (r.Value == 0x0131) sb.Append('I');                    // dotless ı: .NET invariant keeps it
            else sb.Append(Rune.ToUpperInvariant(r).ToString());
        }
        return sb.ToString();
    }

    /// <summary>
    /// CPython's handle_capital_sigma:
    /// \p{cased}\p{case-ignorable}* U+03A3 !(\p{case-ignorable}* \p{cased}).
    /// Cased / case-ignorable are approximated from general categories (only
    /// matters for Greek text).
    /// </summary>
    private static bool IsFinalSigma(Rune[] u, int i)
    {
        int j = i - 1;
        while (j >= 0 && IsCaseIgnorable(u[j])) j--;
        bool final_ = j >= 0 && IsCased(u[j]);
        if (final_ && i + 1 < u.Length)
        {
            int k = i + 1;
            while (k < u.Length && IsCaseIgnorable(u[k])) k++;
            final_ = k == u.Length || !IsCased(u[k]);
        }
        return final_;
    }

    private static bool IsCased(Rune r) => Rune.GetUnicodeCategory(r) is
        UnicodeCategory.UppercaseLetter or UnicodeCategory.LowercaseLetter or UnicodeCategory.TitlecaseLetter;

    private static bool IsCaseIgnorable(Rune r) =>
        r.Value is '\'' or '.' or ':' or '^' or '`' or 0xB7 or 0x2018 or 0x2019 or 0x2024 or 0x2027
        || Rune.GetUnicodeCategory(r) is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark
            or UnicodeCategory.Format or UnicodeCategory.ModifierLetter or UnicodeCategory.ModifierSymbol;

    /// <summary>Python regex <c>\d</c> (str patterns): any Unicode decimal digit.</summary>
    public static bool IsDecimal(Rune r) => Rune.GetUnicodeCategory(r) == UnicodeCategory.DecimalDigitNumber;

    /// <summary>Python regex <c>\w</c> (str patterns): letters, numbers or "_".
    /// Combining marks (Bangla vowel signs, virama) are not <c>\w</c>.</summary>
    public static bool IsWordChar(Rune r)
    {
        if (r.Value == '_') return true;
        return Rune.GetUnicodeCategory(r) is UnicodeCategory.UppercaseLetter or UnicodeCategory.LowercaseLetter
            or UnicodeCategory.TitlecaseLetter or UnicodeCategory.ModifierLetter or UnicodeCategory.OtherLetter
            or UnicodeCategory.DecimalDigitNumber or UnicodeCategory.LetterNumber or UnicodeCategory.OtherNumber;
    }

    /// <summary><c>re.search(r"\w", s)</c></summary>
    public static bool HasWordChar(string s)
    {
        foreach (var r in s.EnumerateRunes()) if (IsWordChar(r)) return true;
        return false;
    }

    /// <summary>Any Unicode decimal digit in <paramref name="s"/>.</summary>
    public static bool HasDecimal(string s)
    {
        foreach (var r in s.EnumerateRunes()) if (IsDecimal(r)) return true;
        return false;
    }

    /// <summary>Bangla block, <c>re.search(r"[ঀ-৿]", s)</c>.</summary>
    public static bool HasBangla(string s)
    {
        foreach (var c in s) if (c >= 'ঀ' && c <= '৿') return true;
        return false;
    }

    /// <summary>First code point is lowercase (Ll).</summary>
    public static bool FirstIsLower(string s) =>
        s.Length > 0 && Rune.IsLower(Rune.GetRuneAt(s, 0));

    /// <summary>
    /// Unicode SpecialCasing: the code points whose uppercase is more than one
    /// code point (generated from Python 3.12 / Unicode 15.0). .NET's
    /// <c>ToUpperInvariant</c> agrees with Python on every other code point
    /// except U+0131, handled in <see cref="Upper"/>.
    /// </summary>
    private static readonly Dictionary<int, string> SpecialUpper = new()
    {
        [0x00DF] = "\u0053\u0053", [0x0149] = "\u02BC\u004E", [0x01F0] = "\u004A\u030C", [0x0390] = "\u0399\u0308\u0301",
        [0x03B0] = "\u03A5\u0308\u0301", [0x0587] = "\u0535\u0552", [0x1E96] = "\u0048\u0331", [0x1E97] = "\u0054\u0308",
        [0x1E98] = "\u0057\u030A", [0x1E99] = "\u0059\u030A", [0x1E9A] = "\u0041\u02BE", [0x1F50] = "\u03A5\u0313",
        [0x1F52] = "\u03A5\u0313\u0300", [0x1F54] = "\u03A5\u0313\u0301", [0x1F56] = "\u03A5\u0313\u0342", [0x1F80] = "\u1F08\u0399",
        [0x1F81] = "\u1F09\u0399", [0x1F82] = "\u1F0A\u0399", [0x1F83] = "\u1F0B\u0399", [0x1F84] = "\u1F0C\u0399",
        [0x1F85] = "\u1F0D\u0399", [0x1F86] = "\u1F0E\u0399", [0x1F87] = "\u1F0F\u0399", [0x1F88] = "\u1F08\u0399",
        [0x1F89] = "\u1F09\u0399", [0x1F8A] = "\u1F0A\u0399", [0x1F8B] = "\u1F0B\u0399", [0x1F8C] = "\u1F0C\u0399",
        [0x1F8D] = "\u1F0D\u0399", [0x1F8E] = "\u1F0E\u0399", [0x1F8F] = "\u1F0F\u0399", [0x1F90] = "\u1F28\u0399",
        [0x1F91] = "\u1F29\u0399", [0x1F92] = "\u1F2A\u0399", [0x1F93] = "\u1F2B\u0399", [0x1F94] = "\u1F2C\u0399",
        [0x1F95] = "\u1F2D\u0399", [0x1F96] = "\u1F2E\u0399", [0x1F97] = "\u1F2F\u0399", [0x1F98] = "\u1F28\u0399",
        [0x1F99] = "\u1F29\u0399", [0x1F9A] = "\u1F2A\u0399", [0x1F9B] = "\u1F2B\u0399", [0x1F9C] = "\u1F2C\u0399",
        [0x1F9D] = "\u1F2D\u0399", [0x1F9E] = "\u1F2E\u0399", [0x1F9F] = "\u1F2F\u0399", [0x1FA0] = "\u1F68\u0399",
        [0x1FA1] = "\u1F69\u0399", [0x1FA2] = "\u1F6A\u0399", [0x1FA3] = "\u1F6B\u0399", [0x1FA4] = "\u1F6C\u0399",
        [0x1FA5] = "\u1F6D\u0399", [0x1FA6] = "\u1F6E\u0399", [0x1FA7] = "\u1F6F\u0399", [0x1FA8] = "\u1F68\u0399",
        [0x1FA9] = "\u1F69\u0399", [0x1FAA] = "\u1F6A\u0399", [0x1FAB] = "\u1F6B\u0399", [0x1FAC] = "\u1F6C\u0399",
        [0x1FAD] = "\u1F6D\u0399", [0x1FAE] = "\u1F6E\u0399", [0x1FAF] = "\u1F6F\u0399", [0x1FB2] = "\u1FBA\u0399",
        [0x1FB3] = "\u0391\u0399", [0x1FB4] = "\u0386\u0399", [0x1FB6] = "\u0391\u0342", [0x1FB7] = "\u0391\u0342\u0399",
        [0x1FBC] = "\u0391\u0399", [0x1FC2] = "\u1FCA\u0399", [0x1FC3] = "\u0397\u0399", [0x1FC4] = "\u0389\u0399",
        [0x1FC6] = "\u0397\u0342", [0x1FC7] = "\u0397\u0342\u0399", [0x1FCC] = "\u0397\u0399", [0x1FD2] = "\u0399\u0308\u0300",
        [0x1FD3] = "\u0399\u0308\u0301", [0x1FD6] = "\u0399\u0342", [0x1FD7] = "\u0399\u0308\u0342", [0x1FE2] = "\u03A5\u0308\u0300",
        [0x1FE3] = "\u03A5\u0308\u0301", [0x1FE4] = "\u03A1\u0313", [0x1FE6] = "\u03A5\u0342", [0x1FE7] = "\u03A5\u0308\u0342",
        [0x1FF2] = "\u1FFA\u0399", [0x1FF3] = "\u03A9\u0399", [0x1FF4] = "\u038F\u0399", [0x1FF6] = "\u03A9\u0342",
        [0x1FF7] = "\u03A9\u0342\u0399", [0x1FFC] = "\u03A9\u0399", [0xFB00] = "\u0046\u0046", [0xFB01] = "\u0046\u0049",
        [0xFB02] = "\u0046\u004C", [0xFB03] = "\u0046\u0046\u0049", [0xFB04] = "\u0046\u0046\u004C", [0xFB05] = "\u0053\u0054",
        [0xFB06] = "\u0053\u0054", [0xFB13] = "\u0544\u0546", [0xFB14] = "\u0544\u0535", [0xFB15] = "\u0544\u053B",
        [0xFB16] = "\u054E\u0546", [0xFB17] = "\u0544\u053D",
    };
}

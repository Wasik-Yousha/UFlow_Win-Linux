using System.Globalization;
using System.Text;

namespace UFlow.Core.Text;

/// <summary>A word or two the user fixed by hand right after dictating:
/// "cloud code" was pasted, "Claude Code" is what the field says now.</summary>
public sealed record LearnedFix(string Heard, string Written);

/// <summary>
/// Finds the fixes worth proposing for the dictionary by comparing the text
/// field before and after the user had a chance to edit it ("Learn from my
/// corrections"). Pure — strings in, pairs out. Port of the Mac's
/// <c>CorrectionLearner</c> (TranscriptProcessor.swift).
///
/// What counts: one or two dictated words replaced by one or two words that
/// look or sound alike ("cloud" → "Claude", "super base" → "Supabase").
/// What doesn't, because the dictionary can't or shouldn't help: casing- or
/// punctuation-only edits, added or deleted words, unrelated rewrites
/// ("great" → "awesome"), plain-English word swaps ("their" → "there"), and
/// everything when most of the dictation was rewritten — that is editing,
/// not correcting.
///
/// Nothing found here should be added to the dictionary without the user's
/// say-so; the Mac queues them as suggestions for Add or Dismiss.
/// </summary>
public static class CorrectionLearner
{
    /// <summary>Raise if suggestions are noise, lower if real fixes are missed.</summary>
    public const double MinSimilarity = 0.5;
    /// <summary>Where "fixed a word" turns into "rewrote it".</summary>
    public const double MaxChangedFraction = 0.5;
    public const int MaxFixesPerDictation = 3;
    /// <summary>A long document is only searched this many characters either
    /// side of where the dictation was pasted.</summary>
    public const int SearchMargin = 2_000;

    private readonly record struct Token(string Text, string Key);

    /// <summary>One alignment step: both indices set = same/substituted;
    /// one null = a word dropped (spoken) or added (field).</summary>
    private readonly record struct Op(bool Same, int? I, int? J);

    /// <param name="before">The field right after the paste landed.</param>
    /// <param name="after">The same field once the user had time to fix things.</param>
    /// <param name="dictated">Exactly what was pasted.</param>
    /// <param name="isOrdinaryWord">True for a plain dictionary word; a fix made
    /// only of lowercase ordinary words is a word choice, not a vocabulary gap.
    /// The Mac uses the system spell checker. Null means "no word is ordinary".</param>
    public static IReadOnlyList<LearnedFix> Suggestions(
        string before, string after, string dictated, Func<string, bool>? isOrdinaryWord = null)
    {
        var ordinary = isOrdinaryWord ?? (_ => false);
        if (string.Equals(before, after, StringComparison.Ordinal)) return [];
        var spoken = Tokens(dictated);
        var field = Tokens(Window(after, before, dictated));
        if (spoken.Length == 0 || field.Length == 0) return [];

        var ops = Align(spoken, field);
        // The dictation has to still be recognisably there. Also rejects a
        // one-word dictation, which has nothing around it to anchor it.
        var unchanged = ops.Count(o => o.Same);
        if (unchanged == 0 || unchanged < spoken.Length * (1 - MaxChangedFraction)) return [];

        var fixes = new List<LearnedFix>();
        var index = 0;
        while (index < ops.Count)
        {
            if (ops[index].Same) { index++; continue; }
            var start = index;
            var end = index;
            while (end + 1 < ops.Count && !ops[end + 1].Same) end++;
            index = end + 1;

            var heard = new List<int>();
            var written = new List<int>();
            for (var k = start; k <= end; k++)
            {
                if (ops[k].I is int i) heard.Add(i);
                if (ops[k].J is int j) written.Add(j);
            }
            if (heard.Count is < 1 or > 2 || written.Count is < 1 or > 2) continue;

            var heardLetters = LettersOnly(string.Concat(heard.Select(i => spoken[i].Key)));
            var writtenLetters = LettersOnly(string.Concat(written.Select(j => field[j].Key)));
            if (heardLetters.Length == 0 || writtenLetters.Length == 0) continue;
            // "its" → "it's": punctuation inside a word, not a new word. A
            // regrouping ("next JS" → "Next.js") changes the word count and stays.
            if (heardLetters == writtenLetters && heard.Count == written.Count) continue;
            if (Similarity(heardLetters, writtenLetters) < MinSimilarity) continue;
            if (written.All(j => field[j].Text == field[j].Key && ordinary(field[j].Text))) continue;

            // A neighbour that only changed case belongs to the same name:
            // "cloud code" → "Claude Code" is one fix, and far safer than
            // rewriting every "cloud".
            if (start > 0 && ops[start - 1] is { Same: true, I: int pi, J: int pj }
                && spoken[pi].Text != field[pj].Text)
            {
                heard.Insert(0, pi); written.Insert(0, pj);
            }
            if (end + 1 < ops.Count && ops[end + 1] is { Same: true, I: int ni, J: int nj }
                && spoken[ni].Text != field[nj].Text)
            {
                heard.Add(ni); written.Add(nj);
            }

            var fix = new LearnedFix(
                string.Join(' ', heard.Select(i => spoken[i].Text)),
                string.Join(' ', written.Select(j => field[j].Text)));
            if (!fixes.Contains(fix)) fixes.Add(fix);
        }
        return fixes.Take(MaxFixesPerDictation).ToList();
    }

    /// <summary>
    /// Drops fixes the dictionary already makes — what the Mac's suggestion
    /// store does before queueing them.
    /// </summary>
    public static IReadOnlyList<LearnedFix> NotYetKnown(
        IEnumerable<LearnedFix> fixes, CorrectionEngine.Ruleset ruleset) =>
        fixes.Where(f => CorrectionEngine.Apply(ruleset, f.Heard).Text != f.Written).ToList();

    private static Token[] Tokens(string text) =>
        TextChars.Words(text)
            .Select(raw => TextChars.Trim(raw.Replace('’', '\''), TextChars.IsPunctuationOrSymbol))
            .Where(word => word.Length > 0)
            // NFC so keys compare the way Swift strings do (canonical equivalence).
            .Select(word => new Token(word, word.ToLowerInvariant().Normalize(NormalizationForm.FormC)))
            .ToArray();

    private static string LettersOnly(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var c in s)
            if (TextChars.IsAlphanumeric(c)) sb.Append(c);
        return sb.ToString();
    }

    /// <summary>Spelling and sound, averaged: either alone lets through pairs like
    /// "daily"/"weekly", which merely share a few letters or a crude sound key.</summary>
    private static double Similarity(string a, string b)
    {
        var spelling = SoundAlike.Similarity(a, b);
        var ka = SoundAlike.Key(a);
        var kb = SoundAlike.Key(b);
        // Non-Latin script has no sound key; spelling is all there is.
        if (ka.Length == 0 || kb.Length == 0) return spelling;
        return (spelling + SoundAlike.Similarity(ka, kb)) / 2;
    }

    /// <summary>The part of a long field worth aligning against: around where
    /// the dictation sat right after the paste. Short fields are used whole.</summary>
    private static string Window(string after, string before, string dictated)
    {
        if (after.Length <= dictated.Length + 2 * SearchMargin) return after;
        var at = before.LastIndexOf(dictated, StringComparison.Ordinal);
        // A long document the dictation can't be found in: too little to go on.
        if (at < 0) return "";
        // `at` is an offset into the field as it was; the user may have
        // deleted a lot above it since, so clamp to the field as it is.
        var start = Math.Min(Math.Max(0, at - SearchMargin), after.Length);
        var end = Math.Min(after.Length, at + dictated.Length + SearchMargin);
        if (end <= start) return "";
        return after[start..end];
    }

    /// <summary>
    /// Word-level edit alignment of the whole dictation against any stretch of
    /// the field (text before and after the dictation is free to skip). A
    /// substitution costs a little less than a gap, so a fixed word lines up
    /// with its replacement instead of reading as a deletion plus an unrelated
    /// insertion. A match earns credit rather than costing nothing, or at the
    /// end of the dictation "daily" → "nearly daily" would read as "daily"
    /// replaced by "nearly", the real "daily" left in the free tail.
    /// </summary>
    private static List<Op> Align(Token[] spoken, Token[] field)
    {
        int n = spoken.Length, m = field.Length, width = m + 1;
        const double match = -1.0, substitution = 0.9, gap = 1.0;
        var cost = new double[(n + 1) * width];
        // 0 diagonal, 1 dictated word dropped, 2 field word added.
        var move = new byte[(n + 1) * width];
        for (var i = 1; i <= n; i++)
        {
            cost[i * width] = i * gap;
            move[i * width] = 1;
            for (var j = 1; j <= m; j++)
            {
                var same = spoken[i - 1].Key == field[j - 1].Key;
                var best = cost[(i - 1) * width + j - 1] + (same ? match : substitution);
                byte step = 0;
                if (cost[(i - 1) * width + j] + gap < best) { best = cost[(i - 1) * width + j] + gap; step = 1; }
                if (cost[i * width + j - 1] + gap < best) { best = cost[i * width + j - 1] + gap; step = 2; }
                cost[i * width + j] = best;
                move[i * width + j] = step;
            }
        }
        // The free tail: end wherever the dictation's last word is cheapest (first minimum).
        var endJ = 0;
        for (var j = 1; j <= m; j++)
            if (cost[n * width + j] < cost[n * width + endJ]) endJ = j;

        var ops = new List<Op>();
        int ii = n, jj = endJ;
        while (ii > 0)
        {
            switch (move[ii * width + jj])
            {
                case 0:
                    var same = spoken[ii - 1].Key == field[jj - 1].Key;
                    ops.Add(new Op(same, ii - 1, jj - 1));
                    ii--; jj--;
                    break;
                case 1:
                    ops.Add(new Op(false, ii - 1, null)); ii--;
                    break;
                default:
                    ops.Add(new Op(false, null, jj - 1)); jj--;
                    break;
            }
        }
        ops.Reverse();
        return ops;
    }
}

/// <summary>
/// The two pure helpers of the Mac's <c>EnglishSpelling</c> that
/// <see cref="CorrectionLearner"/> needs: a crude phonetic key and an
/// edit-distance similarity. (The rest of <c>EnglishSpelling</c> needs Apple's
/// recogniser and is not ported.)
/// </summary>
public static class SoundAlike
{
    private static readonly (string From, string To)[] Rewrites =
    [
        ("tion", "shon"), ("ph", "f"), ("sh", "s"), ("ch", "c"), ("th", "t"), ("dh", "d"),
        ("bh", "b"), ("kh", "k"), ("gh", "g"), ("jh", "j"), ("ck", "k"), ("q", "k"), ("x", "ks"),
        ("z", "j"), ("v", "b"), ("w", "o"), ("y", "i"), ("c", "k"), ("ee", "i"), ("oo", "u"),
        ("e", "i"), ("a", "o"),
    ];

    /// <summary>Crude phonetic key shared by English spellings and romanized
    /// Bangla, so "may nem ij" and "My name is" compare by sound. ASCII only;
    /// Bangla script yields "".</summary>
    public static string Key(string word)
    {
        var sb = new StringBuilder(word.Length);
        foreach (var c in word.ToLowerInvariant())
            if (c < 128 && char.IsLetterOrDigit(c)) sb.Append(c);
        var w = sb.ToString();
        foreach (var (from, to) in Rewrites)
            w = w.Replace(from, to, StringComparison.Ordinal);
        var collapsed = new StringBuilder(w.Length);
        foreach (var c in w)
            if (collapsed.Length == 0 || collapsed[^1] != c) collapsed.Append(c);
        return collapsed.ToString();
    }

    /// <summary>1 − edit distance / longer length, over user-perceived characters.</summary>
    public static double Similarity(string a, string b)
    {
        var x = Graphemes(a);
        var y = Graphemes(b);
        if (x.Length == 0 || y.Length == 0) return 0;
        var prev = new int[y.Length + 1];
        for (var j = 0; j <= y.Length; j++) prev[j] = j;
        for (var i = 1; i <= x.Length; i++)
        {
            var cur = new int[y.Length + 1];
            cur[0] = i;
            for (var j = 1; j <= y.Length; j++)
                cur[j] = Math.Min(Math.Min(prev[j] + 1, cur[j - 1] + 1),
                                  prev[j - 1] + (x[i - 1] == y[j - 1] ? 0 : 1));
            prev = cur;
        }
        return 1 - (double)prev[y.Length] / Math.Max(x.Length, y.Length);
    }

    private static string[] Graphemes(string s)
    {
        var list = new List<string>(s.Length);
        var e = StringInfo.GetTextElementEnumerator(s);
        while (e.MoveNext()) list.Add(e.GetTextElement());
        return list.ToArray();
    }
}

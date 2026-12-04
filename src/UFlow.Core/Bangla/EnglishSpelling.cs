using System.Text;

namespace UFlow.Core.Bangla;

/// <summary>One word the English model wrote, with how sure it was (0…1).</summary>
public readonly record struct EnglishWord(string Text, double Confidence);

/// <summary>
/// English spelling in mixed sentences: the Mac's <c>EnglishSpelling</c>.
/// The code-switch model writes English words in English letters, but by ear
/// ("fridy afternoune"); the English model hears the same recording and
/// spells them properly. Each English (Latin-letter) word the code-switch model
/// wrote takes the English model's spelling when the two line up in order,
/// sound alike, and the English model was confident. Bangla-script words are
/// never touched.
///
/// On the Mac "confident" is Apple's per-word confidence. Parakeet reports
/// none, so this port feeds in <see cref="EnglishTranscript"/>'s lexicon-based
/// stand-in (a real English word is "sure", anything else is not): see
/// <see cref="LanguageRouter.WordsOf"/>.
/// </summary>
public static class EnglishSpelling
{
    /// <summary>Tuned on the Mac's sets; confidence below this is the model guessing.</summary>
    public const double MinConfidence = 0.6;
    public const double MinSimilarity = 0.4;
    /// <summary>Bar for replacing a Bangla-letter word with the English model's word.</summary>
    public const double EnglishInBanglaConfidence = 0.85;
    /// <summary>Bar for using the English spelling of a word that sounds nearly the same.</summary>
    public const double CloseMatchConfidence = 0.45;
    public const double CloseMatch = 0.75;
    /// <summary>Bar for putting back an English word Whisper dropped.</summary>
    public const double InsertConfidence = 0.3;

    private sealed record Step(int I, int J, (int H, int A, double Sim)? Span);

    /// <param name="heard">Whisper's text (Bangla script and Latin words).</param>
    /// <param name="english">The English model's words over the same audio.</param>
    /// <param name="realEnglish">English-model words (lower-cased, bare) that are
    /// real English words; those may be put back where Whisper dropped them.</param>
    public static string Apply(string heard, IReadOnlyList<EnglishWord> english, IReadOnlySet<string>? realEnglish = null)
    {
        realEnglish ??= new HashSet<string>();
        var h = WhisperOutputFilter.Words(heard ?? "");
        // Nothing to respell and no English word to put back: as heard.
        if (h.Length == 0 || english.Count == 0 || (!h.Any(IsLatinWord) && realEnglish.Count == 0)) return heard ?? "";
        var hk = h.Select(w => Key(BanglaRomanizer.Apply(w))).ToArray();
        var ak = english.Select(w => Key(w.Text)).ToArray();
        int n = h.Length, m = english.Count;

        // Monotonic alignment by sound. Skipping a word on either side costs
        // 0.6, so the English model's noise over Bangla speech is skipped, not matched.
        var cost = new double[n + 1, m + 1];
        var back = new Step?[n + 1, m + 1];
        for (var a = 0; a <= n; a++)
            for (var b = 0; b <= m; b++) cost[a, b] = double.PositiveInfinity;
        cost[0, 0] = 0;
        (int, int)[] shapes = [(1, 1), (2, 1), (1, 2), (3, 1), (1, 3)];
        for (var i = 0; i <= n; i++)
        {
            for (var j = 0; j <= m; j++)
            {
                if (double.IsPositiveInfinity(cost[i, j])) continue;
                void Relax(int ni, int nj, double c, (int, int, double)? span)
                {
                    if (cost[i, j] + c < cost[ni, nj])
                    {
                        cost[ni, nj] = cost[i, j] + c;
                        back[ni, nj] = new Step(i, j, span);
                    }
                }
                if (i < n) Relax(i + 1, j, 0.6, null);
                if (j < m) Relax(i, j + 1, 0.6, null);
                foreach (var (hn, an) in shapes)
                {
                    if (i + hn > n || j + an > m) continue;
                    // Several heard words against one English word only when all
                    // are English: "dashbord আর" must not pair with "dashboard".
                    if (hn > 1 && !h.Skip(i).Take(hn).All(IsLatinWord)) continue;
                    var s = Similarity(string.Concat(hk.Skip(i).Take(hn)), string.Concat(ak.Skip(j).Take(an)));
                    Relax(i + hn, j + an, (1 - s) * Math.Max(hn, an), (hn, an, s));
                }
            }
        }

        // The English model capitalised word k because it took it for a sentence start.
        bool StartsSentence(int k) => k == 0 || (english[k - 1].Text.Length > 0 && ".?!".Contains(english[k - 1].Text[^1]));

        var output = h.Select(w => (string?)w).ToArray();
        var inserted = new Dictionary<int, List<string>>();   // before heard word i
        int x = n, y = m;
        while ((x > 0 || y > 0) && back[x, y] is { } step)
        {
            // An English word nothing heard lines up with: one Whisper dropped
            // ("আজকে client এর সাথে" came back without "client"). Put back only
            // real English words, only inside a sentence Whisper heard.
            if (step.Span is null && step.I == x && step.J == y - 1 && x > 0 && x < n)
            {
                var word = english[step.J];
                var bare = WhisperOutputFilter.TrimPunctuation(word.Text);
                if (word.Confidence >= InsertConfidence && bare.Length >= 4 && realEnglish.Contains(bare.ToLowerInvariant()))
                {
                    if (!inserted.TryGetValue(x, out var list)) inserted[x] = list = [];
                    list.Insert(0, MidSentence(bare, StartsSentence(step.J)));
                }
            }
            bool Sure(EnglishWord w, double sim) =>
                w.Confidence >= MinConfidence
                // Sounds nearly the same and the model is somewhat sure: "meathing" → "meeting".
                || (w.Confidence >= CloseMatchConfidence && sim >= CloseMatch);

            if (step.Span is { } span)
            {
                // One English word Whisper wrote in Bangla letters inside English
                // ("হে how are you" for "Hey, how are you").
                var englishInBangla = false;
                if (span.H == 1 && span.A == 1 && !IsLatinWord(h[step.I]))
                {
                    var word = english[step.J];
                    var bare = WhisperOutputFilter.TrimPunctuation(word.Text).ToLowerInvariant();
                    var besideEnglish = (step.I > 0 && IsLatinWord(h[step.I - 1])) || (step.I + 1 < n && IsLatinWord(h[step.I + 1]));
                    englishInBangla = word.Confidence >= EnglishInBanglaConfidence && span.Sim >= CloseMatch
                                      && realEnglish.Contains(bare) && besideEnglish;
                }
                if (span.Sim >= MinSimilarity
                    && (englishInBangla || h.Skip(step.I).Take(span.H).All(IsLatinWord))
                    && english.Skip(step.J).Take(span.A).All(w => Sure(w, span.Sim)))
                {
                    var words = english.Skip(step.J).Take(span.A).Select((w, offset) =>
                    {
                        var bare = WhisperOutputFilter.TrimPunctuation(w.Text);
                        return step.I == 0 && offset == 0 ? bare : MidSentence(bare, StartsSentence(step.J + offset));
                    }).ToList();
                    if (!words.Any(string.IsNullOrEmpty))
                    {
                        // Keep the sentence's own punctuation, not the English model's.
                        var last = h[step.I + span.H - 1];
                        var t = last.Length;
                        while (t > 0 && ".,!?;:।".Contains(last[t - 1])) t--;
                        output[step.I] = string.Join(' ', words) + last[t..];
                        for (var k = 1; k < span.H; k++) output[step.I + k] = null;
                    }
                }
            }
            x = step.I;
            y = step.J;
        }
        var result = new List<string>();
        for (var k = 0; k < output.Length; k++)
        {
            if (inserted.TryGetValue(k, out var add)) result.AddRange(add);
            if (output[k] is { } w) result.Add(w);
        }
        return string.Join(' ', result);
    }

    /// <summary>A capital the English model gave because it thought a sentence
    /// started is wrong inside the heard sentence; a mid-sentence capital is a
    /// name and stays, as do mixed-case names ("GitHub").</summary>
    private static string MidSentence(string word, bool startsSentence)
    {
        if (!startsSentence || word.Length == 0) return word;
        var rest = word[1..];
        return rest == rest.ToLowerInvariant() ? word.ToLowerInvariant() : word;
    }

    public static bool IsLatinWord(string word) =>
        word.Any(c => c is >= 'A' and <= 'Z' or >= 'a' and <= 'z') && !word.Any(BanglaRomanizer.IsBangla);

    private static readonly (string, string)[] KeyRules =
    [
        ("tion", "shon"), ("ph", "f"), ("sh", "s"), ("ch", "c"), ("th", "t"), ("dh", "d"),
        ("bh", "b"), ("kh", "k"), ("gh", "g"), ("jh", "j"), ("ck", "k"), ("q", "k"), ("x", "ks"),
        ("z", "j"), ("v", "b"), ("w", "o"), ("y", "i"), ("c", "k"), ("ee", "i"), ("oo", "u"),
        ("e", "i"), ("a", "o"),
    ];

    /// <summary>Crude phonetic key shared by English spellings and romanized
    /// Bangla, so "may nem ij" and "My name is" compare by sound.</summary>
    public static string Key(string word)
    {
        var w = new string(word.ToLowerInvariant().Where(c => c is >= 'a' and <= 'z' or >= '0' and <= '9').ToArray());
        foreach (var (a, b) in KeyRules) w = w.Replace(a, b);
        var sb = new StringBuilder(w.Length);
        foreach (var c in w)
            if (sb.Length == 0 || sb[^1] != c) sb.Append(c);
        return sb.ToString();
    }

    /// <summary>1 − edit distance / longer length.</summary>
    public static double Similarity(string a, string b)
    {
        if (a.Length == 0 || b.Length == 0) return 0;
        var prev = new int[b.Length + 1];
        var cur = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++) prev[j] = j;
        for (var i = 1; i <= a.Length; i++)
        {
            cur[0] = i;
            for (var j = 1; j <= b.Length; j++)
                cur[j] = Math.Min(Math.Min(prev[j] + 1, cur[j - 1] + 1), prev[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            (prev, cur) = (cur, prev);
        }
        return 1 - (double)prev[b.Length] / Math.Max(a.Length, b.Length);
    }
}

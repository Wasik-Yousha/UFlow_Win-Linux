using System.Text;
using static UFlow.Core.Cleanup.PyText;

namespace UFlow.Core.Cleanup;

/// <summary>
/// UFlow clean-up guard: the model suggests, the guard decides.
///
/// A port of the Mac's CleanupGuard.swift, itself a line-for-line port of
/// tools/cleanup-eval/guard.py (and polish.py's <c>polish_project</c>). The
/// model's text is projected back onto the words actually spoken, so it can
/// only (1) delete words, with proof — a repeat, or a correction marked by
/// "no wait", "sorry", "মানে", "না না" … — and (2) add punctuation and sentence
/// capitals. A word it changed or added is put back / dropped; "না"/"not",
/// numbers and names are never lost. English list / paragraph layout is
/// rebuilt from the pass-1 words, never copied from the model.
///
/// All text is handled with Python <c>str</c> semantics (see <see cref="PyText"/>),
/// so results match guard.py code point for code point.
/// </summary>
public static partial class CleanupGuard
{
    // MARK: Pipeline

    /// <summary>
    /// The final text for one dictation, in guard.py's <c>clean()</c> order:
    /// pass 1 → <see cref="Project"/> → spoken commands ("new line" / "new
    /// paragraph", split first so each line gets its own <c>?</c> check) →
    /// otherwise <see cref="FixQuestions"/> → pass 2 <see cref="Layout"/> when
    /// <see cref="NeedsLayout"/> gates it.
    /// </summary>
    /// <param name="spoken">What was transcribed (sent to the model).</param>
    /// <param name="cleanRaw">The pass-1 model output, already through <see cref="CleanupPrompts.Pass1Output"/>.</param>
    /// <param name="layoutRaw">The pass-2 output (through <see cref="CleanupPrompts.LayoutOutput"/>),
    /// needed only when <see cref="LayoutRequest"/> returned text. Without it the flat text is used.</param>
    public static string Finalize(string spoken, string cleanRaw, string? layoutRaw)
    {
        var projected = Project(spoken, cleanRaw);
        var flat = FixQuestions(projected);
        var cmd = ApplyCommands(projected);                 // split first, so each line gets its own ? check
        if (cmd != projected)
            return string.Join("\n", cmd.Split('\n').Select(ln => ln.Length == 0 ? ln : FixQuestions(ln)));
        if (NeedsLayout(flat) && layoutRaw is not null)
            return Layout(flat, layoutRaw).Text;
        return flat;
    }

    /// <summary>
    /// The text to send to the layout prompt (pass 2), or null when guard.py
    /// would not run pass 2 (a spoken command was used, or the gate is closed).
    /// </summary>
    public static string? LayoutRequest(string spoken, string cleanRaw)
    {
        var projected = Project(spoken, cleanRaw);
        if (ApplyCommands(projected) != projected) return null;
        var flat = FixQuestions(projected);
        return NeedsLayout(flat) ? flat : null;
    }

    /// <summary>Pass-1 result without layout: <c>fix_questions(project(spoken, model))</c>.
    /// guard.py records this as <c>flat</c>.</summary>
    public static string Flat(string spoken, string cleanRaw) => FixQuestions(Project(spoken, cleanRaw));

    // MARK: Words

    internal static string Norm(string w) =>
        Lower(Strip(w, Punct + "\"'")).Replace("'", "", StringComparison.Ordinal).Replace("’", "", StringComparison.Ordinal);

    private static List<string> NormAll(IEnumerable<string> ws) => ws.Select(Norm).ToList();

    /// <summary>Indices never deletable: the name after a call word ('শোনো ইউশা', 'ভাই রাকিব'),
    /// and English words with a capital mid-sentence (names, products).</summary>
    private static HashSet<int> Protected(List<string> words)
    {
        var keep = new HashSet<int>();
        for (int i = 0; i < words.Count; i++)
        {
            var w = words[i];
            if (CallWords.Contains(Norm(w)) && i + 1 < words.Count && !CallWords.Contains(Norm(words[i + 1])))
                keep.Add(i + 1);
            if (i > 0 && w.Length > 0 && w[0] < 128 && char.IsUpper(w[0]))
                keep.Add(i);
        }
        return keep;
    }

    private enum OpKind { Keep, Del, Ins }

    private readonly record struct Op(OpKind Kind, int I, int J);

    /// <summary>Edit-distance alignment of spoken words a and model words b (normalised).
    /// Deleting a marker word (মানে, sorry, ...) costs 0.9, so a deletion is
    /// preferred over a substitution there. Ties: keep, then delete, then insert.</summary>
    private static List<Op> Align(List<string> a, List<string> b)
    {
        int n = a.Count, m = b.Count;
        var d = new double[n + 1, m + 1];
        double Dc(int i) => Markers.Contains(a[i - 1]) ? 0.9 : 1;
        double Sub(int i, int j) => a[i - 1] == b[j - 1] ? 0 : 1;
        for (int i = 1; i <= n; i++) d[i, 0] = d[i - 1, 0] + Dc(i);
        for (int j = 0; j <= m; j++) d[0, j] = j;
        for (int i = 1; i <= n; i++)
            for (int j = 1; j <= m; j++)
                d[i, j] = Math.Min(Math.Min(d[i - 1, j] + Dc(i), d[i, j - 1] + 1), d[i - 1, j - 1] + Sub(i, j));
        var ops = new List<Op>();
        int x = n, y = m;
        while (x > 0 || y > 0)
        {
            if (x > 0 && y > 0 && Math.Abs(d[x, y] - (d[x - 1, y - 1] + Sub(x, y))) < 1e-9)
            {
                ops.Add(new Op(OpKind.Keep, x - 1, y - 1)); x--; y--;
            }
            else if (x > 0 && Math.Abs(d[x, y] - (d[x - 1, y] + Dc(x))) < 1e-9)
            {
                ops.Add(new Op(OpKind.Del, x - 1, -1)); x--;
            }
            else
            {
                ops.Add(new Op(OpKind.Ins, -1, y - 1)); y--;
            }
        }
        ops.Reverse();
        return ops;
    }

    private enum Proof { Stutter, Strong, Weak }

    private static readonly string[] ResumeMarkers = { "আচ্ছা", "মানে", "okay", "anyway" };

    /// <summary>Why deleting words[s..e) is justified: stutter, strong, weak or null.</summary>
    private static Proof? ProofOf(List<string> words, int s, int e)
    {
        var span = NormAll(PySlice(words, s, e));
        var after = NormAll(PySlice(words, e, words.Count));
        if (after.Count == 0) return null;                                  // nothing to restart into
        if (after.Take(span.Count).SequenceEqual(span) && after.Count >= span.Count && !span.Any(NeverStutter.Contains))
            return Proof.Stutter;
        var text = string.Join(" ", span);
        if (span.Count >= 2)
        {
            foreach (var m in Strong)                                       // "... Rafi no wait"
                if (text.EndsWith(m, StringComparison.Ordinal) && span.Count > Split(m).Count) return Proof.Strong;
            // restart that resumes: something abandoned, then আচ্ছা/মানে + "যেটা বলছিলাম"
            foreach (var r in Resume)
            {
                if (!text.EndsWith(r, StringComparison.Ordinal)) continue;
                int cut = span.Count - Split(r).Count;
                var head = span.Take(cut >= 0 ? cut : Math.Max(span.Count + cut, 0)).ToList();
                var tail = head.Skip(1).ToList();
                if (ResumeMarkers.Any(tail.Contains)) return Proof.Strong;
            }
            // "মানে" proves a restart only when the speaker then repeats or says আচ্ছা
            var lastWord = span[^1];
            if ((lastWord == "মানে" || lastWord == "আচ্ছা") && (span.Contains(after[0]) || after[0] == "আচ্ছা"))
                return Proof.Weak;
            if (lastWord == "না" && span.Count >= 2)                         // "তিনটা না চারটা": parallel words
            {
                string a = span[^2], b = after[0];
                if (Len(a) > 2 && a != b && Suffix(a, 2) == Suffix(b, 2)) return Proof.Weak;
            }
        }
        return null;
    }

    // MARK: Pass 1 projection

    /// <summary>
    /// Projects the model's text onto the spoken words. A word the model kept
    /// (or changed) is the spoken word, with the model's trailing punctuation
    /// and, if only casing differs, the model's casing. A run the model deleted
    /// must be proven, otherwise it comes back.
    /// </summary>
    public static string Project(string spoken, string model)
    {
        var words = Split(spoken);
        var out_ = Split(model);
        var ops = Align(NormAll(words), NormAll(out_));
        var kept = new SortedDictionary<int, string>();   // spoken index -> punctuation/casing taken from the model
        foreach (var op in ops)
        {
            if (op.Kind != OpKind.Keep) continue;
            int i = op.I, j = op.J;
            // same word or the model changed it: the spoken word stays.
            // Quotation marks the model wrapped around the text are never kept:
            // only its casing and trailing punctuation are.
            var mw = Strip(out_[j], Quotes);
            var trail = TrailingRun(mw, Punct);
            // A "?" the speech engine wrote came from the speaker's voice
            // (rising pitch); the model replacing it with "." loses that.
            if (EndsWithChar(words[i], '?') && !EndsWithChar(trail, '?')) trail = "?";
            var core = Strip(words[i], Punct);
            if (Norm(mw) == Norm(core))                                     // casing only
            {
                // ...but quotation marks the speaker's own text had stay.
                var sp = words[i];
                var lead = LeadingRun(sp, Quotes);
                var tl = TrailingRun(sp, Quotes);
                bool allQuotes = sp.All(c => Quotes.IndexOf(c) >= 0);
                core = lead + Strip(mw, Punct) + (allQuotes ? "" : tl);
            }
            kept[i] = core + trail;
        }
        // Deleted runs must be proven; otherwise they come back.
        var prot = Protected(words);
        var restored = new HashSet<int>();
        int k0 = 0;
        while (k0 < words.Count)
        {
            if (kept.ContainsKey(k0)) { k0++; continue; }
            int e = k0;
            while (e < words.Count && !kept.ContainsKey(e)) e++;
            int s = k0;
            while (e > s && e < words.Count && Norm(words[e - 1]) == Norm(words[e]) && !NeverStutter.Contains(Norm(words[e])))
                e--;                 // a stutter at the end of the run is proven on its own
            Proof? why = e > s ? ProofOf(words, s, e) : Proof.Stutter;
            if (why is null || (why != Proof.Strong && PyRange(s, e).Any(prot.Contains)))
            {
                foreach (var k in PyRange(s, e)) { kept[k] = words[k]; restored.Add(k); }
            }
            k0 = Math.Max(e, k0 + 1);
        }
        // an end mark the model put just before words we put back moves to after them
        var order = kept.Keys.ToList();
        for (int n = 0; n < Math.Max(order.Count - 1, 0); n++)
        {
            int k = order[n], nxt = order[n + 1];
            if (restored.Contains(nxt) && TailIn(kept[k], ".।?!"))
            {
                // Python raises IndexError on an empty word here; the Mac skips instead.
                if (kept[k].Length == 0) continue;
                char mark = kept[k][^1];
                kept[k] = kept[k][..^1];
                int runEnd = nxt;
                while (restored.Contains(runEnd + 1)) runEnd++;
                if (!TailIn(kept[runEnd], ".।?!")) kept[runEnd] += mark;
            }
        }
        var text = RemoveSpaceBeforePunct(string.Join(" ", kept.Values));
        return CapitalizeAsciiStart(text);
    }

    /// <summary><c>text[:1].upper() + text[1:] if text[:1].isascii() else text</c></summary>
    private static string CapitalizeAsciiStart(string text)
    {
        if (text.Length == 0 || text[0] >= 128) return text;
        return char.ToUpperInvariant(text[0]) + text[1..];
    }

    /// <summary><c>re.sub(r"\s+([" + PUNCT + r"])", r"\1", text)</c></summary>
    private static string RemoveSpaceBeforePunct(string text)
    {
        var sb = new StringBuilder(text.Length);
        int i = 0;
        while (i < text.Length)
        {
            if (IsSpace(text[i]))
            {
                int e = i;
                while (e < text.Length && IsSpace(text[e])) e++;
                if (e < text.Length && Punct.IndexOf(text[e]) >= 0) { i = e; continue; }
                sb.Append(text, i, e - i); i = e;
                continue;
            }
            sb.Append(text[i]); i++;
        }
        return sb.ToString();
    }

    /// <summary><c>re.split(r"(?&lt;=[marks])\s+", text)</c>: split at whitespace runs
    /// that follow one of <paramref name="marks"/>.</summary>
    private static List<string> SplitAfter(string text, string marks)
    {
        var parts = new List<string>();
        var cur = new StringBuilder();
        int i = 0;
        while (i < text.Length)
        {
            if (IsSpace(text[i]) && i > 0 && marks.IndexOf(text[i - 1]) >= 0)
            {
                parts.Add(cur.ToString()); cur.Clear();
                while (i < text.Length && IsSpace(text[i])) i++;
                continue;
            }
            cur.Append(text[i]); i++;
        }
        parts.Add(cur.ToString());
        return parts;
    }

    // MARK: Question marks

    /// <summary>
    /// The model may only ask when the sentence asks: a <c>?</c> without a
    /// question word (Bangla anywhere, English first word of a clause) or a tag
    /// ("right", "okay") becomes <c>।</c> (Bangla) or <c>.</c>; a <c>।</c> in a
    /// sentence with no Bangla becomes <c>.</c>.
    /// </summary>
    public static string FixQuestions(string text)
    {
        var out_ = new List<string>();
        foreach (var part in SplitAfter(text, ".।?!"))
        {
            var p = part;
            if (EndsWithChar(p, '?'))
            {
                var ws = NormAll(Split(p));
                // A question can start after a comma: "Hey, how are you?"
                var clauseStarts = p.Split(',').Select(Split).Where(c => c.Count > 0).Select(c => Norm(c[0]));
                bool asks = ws.Any(QuestionWordsBangla.Contains)
                    || (ws.Count > 0 && QuestionStartsEnglish.Contains(ws[0]))
                    || clauseStarts.Any(QuestionStartsEnglish.Contains)
                    || (ws.Count > 0 && (ws[^1] == "right" || ws[^1] == "okay"));
                if (!asks) p = p[..^1] + (HasBangla(p) ? "।" : ".");
            }
            if (EndsWithChar(p, '।') && !HasBangla(p)) p = p[..^1] + ".";
            out_.Add(p);
        }
        return string.Join(" ", out_);
    }

    // MARK: English layout
    // The model proposes line structure, the guard decides.
    // Pass 2 runs only on English text the gate flags (an ordinal sequence, an email, or long dictation).
    // The model's layout is mapped onto the pass-1 words. It may only insert line breaks and list markers
    // and delete the ordinal words that became list markers. The guard then renders the layout itself
    // from the pass-1 words; any break it cannot justify is dropped, any word change rejects the layout.

    /// <summary>A list rank: 1..n, <c>mid</c> (next/then) or <c>last</c> (finally).</summary>
    private readonly record struct Rank(int Value)
    {
        public static readonly Rank Mid = new(-1);
        public static readonly Rank Last = new(-2);
        public static Rank N(int k) => new(k);
        /// <summary>Python repr inside a list.</summary>
        public override string ToString() => Value switch { -1 => "'mid'", -2 => "'last'", _ => Value.ToString() };
    }

    /// <summary>(rank, length) of an enumeration marker at ws[i].</summary>
    private static (Rank Rank, int Len)? Marker(List<string> ws, int i)
    {
        var w = i < ws.Count ? ws[i] : "";
        var nx = i + 1 < ws.Count ? ws[i + 1] : "";
        if (w == "number" && Card.TryGetValue(nx, out var c)) return (Rank.N(c), 2);
        if (Ordinal.TryGetValue(w, out var o))
        {
            if (nx == "of" && i + 2 < ws.Count && ws[i + 2] == "all") return (Rank.N(o), 3);
            return (Rank.N(o), 1);
        }
        if (LastWords.Contains(w)) return (Rank.Last, 1);
        if (w == "next" || w == "then")
        {
            if (LastWords.Contains(nx)) return (Rank.Last, 2);              // "then finally"
            return (Rank.Mid, 1);
        }
        if (w == "after" && nx == "that") return (Rank.Mid, 2);
        return null;
    }

    /// <summary>An item span must open with [connectors] marker: returns (rank, marker_pos, content_start).</summary>
    private static (Rank Rank, int MPos, int Cs)? LeadMarker(List<string> ws, int s, int e)
    {
        int i = s;
        while (i < e)
        {
            if (Marker(ws, i) is { } m) return (m.Rank, i, i + m.Len);
            if (Connect.Contains(ws[i])) { i++; continue; }
            return null;
        }
        return null;
    }

    private static bool ValidSequence(List<Rank> ranks)
    {
        int n = ranks.Count;
        if (n < 2 || ranks[0] != Rank.N(1)) return false;
        for (int k = 1; k < n; k++)
        {
            var r = ranks[k];
            if (!(r == Rank.N(k + 1) || (r == Rank.Mid && k < n - 1) || (r == Rank.Last && k == n - 1))) return false;
        }
        return ranks.Contains(Rank.N(2)) || (n >= 3 && ranks[n - 1] == Rank.Last);
    }

    /// <summary><c>len(re.findall(r"[.?!](?=\s|$)", text))</c></summary>
    private static int Sentences(string text)
    {
        int n = 0;
        for (int i = 0; i < text.Length; i++)
            if (End.IndexOf(text[i]) >= 0 && (i + 1 == text.Length || IsSpace(text[i + 1]))) n++;
        return n;
    }

    private static bool IsLong(string text) => Sentences(text) >= 4 && Split(text).Count >= 40;
    private static bool IsGreeting(List<string> ws) => ws.Count >= 2 && ws.Count <= 4 && GreetWords.Contains(ws[0]);
    private static bool IsSignoff(List<string> ws) =>
        ws.Count >= 1 && ws.Count <= 4 && SignoffWords.Contains(ws[0]) && (ws[0] != "thank" || (ws.Count > 1 && ws[1] == "you"));

    /// <summary>Cheap gate: only these texts are sent to the layout prompt; everything else stays one line.</summary>
    public static bool NeedsLayout(string text)
    {
        if (HasBangla(text)) return false;
        var ws = NormAll(Split(text));
        var ranks = Enumerable.Range(0, ws.Count).Select(i => Marker(ws, i)?.Rank).ToList();
        int first = ranks.IndexOf(Rank.N(1));
        if (first >= 0)
        {
            var rest = ranks.Skip(first + 1).Where(r => r is not null).Select(r => r!.Value).ToList();
            if (rest.Contains(Rank.N(2)) || (rest.Contains(Rank.Last) && rest.Count >= 2)) return true;
        }
        var tail = SplitAfter(text, End)[^1];
        if (ws.Count > 0 && GreetWords.Contains(ws[0]) && IsSignoff(NormAll(Split(tail))) && ws.Count >= 20) return true;
        return IsLong(text);
    }

    /// <summary><c>re.match(r"^\s*(?:\d+[.)]|[-*•])\s+", ln)</c>: the length (UTF-16)
    /// of the list marker at the start of the line, or null.</summary>
    private static int? ListMark(string ln)
    {
        int i = 0;
        while (i < ln.Length && IsSpace(ln[i])) i++;
        if (i < ln.Length && Rune.TryGetRuneAt(ln, i, out var r) && IsDecimal(r))
        {
            while (i < ln.Length && Rune.TryGetRuneAt(ln, i, out var d) && IsDecimal(d)) i += d.Utf16SequenceLength;
            if (!(i < ln.Length && (ln[i] == '.' || ln[i] == ')'))) return null;
            i++;
        }
        else if (i < ln.Length && (ln[i] == '-' || ln[i] == '*' || ln[i] == '•'))
        {
            i++;
        }
        else
        {
            return null;
        }
        if (!(i < ln.Length && IsSpace(ln[i]))) return null;
        while (i < ln.Length && IsSpace(ln[i])) i++;
        return i;
    }

    /// <summary><c>re.sub(LIST_MARK, "", ln)</c></summary>
    private static string DropListMark(string ln) => ListMark(ln) is int n ? ln[n..] : ln;

    private sealed record Line(bool Item, List<string> Toks);

    private static List<Line> ParseLayout(string text)
    {
        var lines = new List<Line>();
        foreach (var ln in text.Split('\n'))
        {
            bool item = ListMark(ln) is not null;
            var toks = Split(DropListMark(ln)).Where(HasWordChar).ToList();
            if (toks.Count > 0) lines.Add(new Line(item, toks));
        }
        return lines;
    }

    /// <summary>guard.py <c>words()</c>: lowercased words without punctuation (grading helper).</summary>
    private static List<string> GradeWords(string s)
    {
        var lowered = Lower(s).Replace("'", "", StringComparison.Ordinal).Replace("’", "", StringComparison.Ordinal);
        var sb = new StringBuilder(lowered.Length);
        foreach (var c in lowered) sb.Append(Punct.IndexOf(c) >= 0 ? ' ' : c);
        return Split(sb.ToString());
    }

    /// <summary>guard.py <c>struct()</c>: line structure, one (is_list_item, words) per non-empty line.</summary>
    public static IReadOnlyList<(bool IsListItem, IReadOnlyList<string> Words)> Structure(string s) =>
        s.Split('\n').Where(ln => Strip(ln).Length > 0)
            .Select(ln => (ListMark(ln) is not null, (IReadOnlyList<string>)GradeWords(DropListMark(ln))))
            .ToList();

    /// <summary>guard.py <c>flatwords()</c>: all words of <see cref="Structure"/>, in order.</summary>
    public static IReadOnlyList<string> FlatWords(string s) => Structure(s).SelectMany(l => l.Words).ToList();

    /// <summary>Capitalises the first letter unless the first word is mixed-case ("iPhone").</summary>
    private static string Cap(string s)
    {
        if (!FirstIsLower(s)) return s;
        var first = Split(s)[0];
        var f = Rune.GetRuneAt(s, 0);
        foreach (var r in first[f.Utf16SequenceLength..].EnumerateRunes())
            if (Rune.IsUpper(r)) return s;
        return Upper(f.ToString()) + s[f.Utf16SequenceLength..];
    }

    private sealed class Seg
    {
        public int Line, S, E;
        public bool Item;
        public int Cs, Ce;
        public Seg(int line, int s, int e, bool item) { Line = line; S = s; E = e; Item = item; }
    }

    /// <summary>
    /// Pass 2: maps the model's proposed layout onto the pass-1 words and
    /// renders it from those words. Falls back to <paramref name="flat"/>
    /// whenever the proposed layout is not provably safe; <c>Note</c> says why
    /// (guard.py's <c>layout_note</c>: "layout" when the layout was used).
    /// </summary>
    public static (string Text, string Note) Layout(string flat, string modelLayout)
    {
        var toks = Split(flat);
        var cw = NormAll(toks);
        var lines = ParseLayout(modelLayout);
        if (lines.Count < 2) return (flat, "one line");
        var mt = new List<string>();
        var owner = new List<int>();
        for (int k = 0; k < lines.Count; k++)
            foreach (var t in lines[k].Toks) { mt.Add(t); owner.Add(k); }
        var lineEndMark = lines.Select(l => TailIn(l.Toks[^1], End + ":")).ToList();
        var lineOf = new int?[toks.Count];
        var deleted = new HashSet<int>();
        foreach (var op in Align(cw, NormAll(mt)))
        {
            switch (op.Kind)
            {
                case OpKind.Ins: return (flat, "word changed");
                case OpKind.Keep:
                    if (cw[op.I] != Norm(mt[op.J])) return (flat, "word changed");
                    lineOf[op.I] = owner[op.J];
                    break;
                case OpKind.Del: deleted.Add(op.I); break;
            }
        }
        int? nxtLine = null;                                  // a deleted word belongs to the next line
        for (int i = toks.Count - 1; i >= 0; i--)
        {
            if (lineOf[i] is null) lineOf[i] = nxtLine; else nxtLine = lineOf[i];
        }
        int? lastLine = null;
        for (int i = 0; i < toks.Count; i++)
        {
            lineOf[i] ??= lastLine;
            lastLine = lineOf[i];
        }
        var segs = new List<Seg>();
        for (int i = 0; i < lineOf.Length; i++)
        {
            if (lineOf[i] is not int k) return (flat, "no line");    // unreachable (Python would raise)
            if (segs.Count > 0 && segs[^1].Line == k) segs[^1].E = i + 1;
            else segs.Add(new Seg(k, i, i + 1, lines[k].Item));
        }
        if (segs.Count == 0) return (flat, "no words");                // unreachable (Python would raise)
        if (!segs.Any(g => g.Item))                                     // "First, ...\nSecond, ..." without numbers
        {
            var cand = segs.Where(g => LeadMarker(cw, g.S, g.E) is not null).ToList();
            if (cand.Count >= 2) foreach (var g in cand) g.Item = true;
        }
        // --- the list ---
        var items = Enumerable.Range(0, segs.Count).Where(k => segs[k].Item).ToList();
        if (items.Count > 0 && items[0] > 0)                            // "Preheat the oven,\n1. Mix ..." : item 1 left unnumbered
        {
            var prev = segs[items[0] - 1];
            if (LeadMarker(cw, prev.S, prev.E) is { } lm && lm.Rank == Rank.N(1) && lm.MPos == prev.S)
            {
                prev.Item = true; items.Insert(0, items[0] - 1);
            }
        }
        bool hasList = false;
        if (items.Count > 0)
        {
            if (!items.SequenceEqual(Enumerable.Range(items[0], items[^1] - items[0] + 1))) return (flat, "list not contiguous");
            var ranks = new List<Rank>();
            for (int n = 0; n < items.Count; n++)
            {
                var g = segs[items[n]];
                if (LeadMarker(cw, g.S, g.E) is not { } lm) return (flat, "item without ordinal");
                var (rank, mpos, cs) = lm;
                int ce = g.E;
                if (n + 1 < items.Count)
                    while (ce > cs && Connect.Contains(cw[ce - 1])) ce--;
                if (ce <= cs) return (flat, "empty item");
                if (NotItemStart.Contains(cw[cs])) return (flat, "ordinal is part of the sentence");
                int p = mpos - 1;
                while (p >= 0 && Connect.Contains(cw[p])) p--;
                if (p >= 0 && Determiners.Contains(cw[p])) return (flat, "ordinal after a determiner");
                g.Cs = cs; g.Ce = ce;
                ranks.Add(rank);
            }
            if (!ValidSequence(ranks)) return (flat, "bad sequence [" + string.Join(", ", ranks) + "]");
            if (items[0] > 0)                                           // "three things" must mean three items
            {
                var introSeg = segs[items[0] - 1];
                var intro = PySlice(cw, introSeg.S, introSeg.E);
                var counts = intro.Where(Card.ContainsKey).Select(w => Card[w]).Where(c => c >= 2).ToList();
                if (counts.Count > 0 && counts[^1] != items.Count) return (flat, "count mismatch");
            }
            hasList = true;
        }
        var allowedDel = new HashSet<int>();
        foreach (var k in items)
        {
            var g = segs[k];
            allowedDel.UnionWith(PyRange(g.S, g.Cs));
            allowedDel.UnionWith(PyRange(g.Ce, g.E));
        }
        var gone = new HashSet<int>(deleted.Where(i => !allowedDel.Contains(i)));
        var rest = gone.OrderBy(i => i).ToList();                       // any other deletion needs pass-1 proof
        var prot = Protected(toks);
        while (rest.Count > 0)
        {
            int s = rest[0], e = s;
            while (gone.Contains(e + 1)) e++;
            var why = ProofOf(toks, s, e + 1);
            if (why is null || (why != Proof.Strong && PyRange(s, e + 1).Any(prot.Contains)))
                return (flat, "unproven deletion");
            rest = rest.Where(k => k > e).ToList();
        }
        // --- the other breaks: keep only those the guard can justify ---
        bool longOk = IsLong(flat);
        var lastSeg = segs[^1];
        bool sign = IsSignoff(PySlice(cw, lastSeg.S, lastSeg.E)) && !lastSeg.Item;
        var g0 = segs[0];
        if ((hasList || longOk || sign) && !g0.Item && !IsGreeting(PySlice(cw, g0.S, g0.E)))
        {
            foreach (var k in PyRange(g0.S + 1, Math.Min(g0.S + 4, g0.E - 1)))   // "Hello team, quick update ..."
            {
                if (EndsWithChar(toks[k], ',') && IsGreeting(PySlice(cw, g0.S, k + 1)))
                {
                    segs.Insert(0, new Seg(g0.Line, g0.S, k + 1, false));
                    g0.S = k + 1;
                    break;
                }
            }
        }
        bool greet = IsGreeting(PySlice(cw, segs[0].S, segs[0].E)) && !segs[0].Item;
        bool email = greet && sign;
        var merged = new List<Seg> { segs[0] };
        for (int k = 1; k < segs.Count; k++)
        {
            var g = segs[k];
            var prev = merged[^1];
            bool atEnd = TailIn(toks[prev.E - 1], End);
            bool introNext = k + 1 < segs.Count && segs[k + 1].Item;
            bool ok = g.Item
                || (prev.Item && (atEnd || lineEndMark[prev.Line]))          // closing after a list
                || (k == 1 && greet && (email || hasList || longOk))         // "Hi Rafi,"
                || (k == segs.Count - 1 && sign && (email || hasList || longOk)) // "Thanks."
                || (atEnd && (longOk || (introNext && hasList)));            // paragraph
            if (ok) merged.Add(g); else prev.E = g.E;
        }
        if (merged.Count < 2) return (flat, "no break justified");
        // --- render from the pass-1 words ---
        string Span(int a, int b) => string.Join(" ", PyRange(a, b).Where(i => !gone.Contains(i)).Select(i => toks[i]));
        var text = new StringBuilder();
        int num = 0;
        for (int k = 0; k < merged.Count; k++)
        {
            var g = merged[k];
            if (g.Item)
            {
                var it = RStrip(Span(g.Cs, g.Ce), ",;:");
                if (!TailIn(it, End)) it += ".";
                num++;
                text.Append(k > 0 ? "\n" : "").Append(num).Append(". ").Append(Cap(it));
                continue;
            }
            var t = Span(g.S, g.E);
            bool nxtItem = k + 1 < merged.Count && merged[k + 1].Item;
            if (k == 0 && greet && !nxtItem)
                t = RStrip(t, ",.;:!") + ",";
            else if (nxtItem)
            {
                if (!TailIn(t, "?!")) t = RStrip(t, ",.;:") + ":";
            }
            else if (k + 1 < merged.Count && !TailIn(t, End))
                t = RStrip(t, ",;:") + ".";
            text.Append(k > 0 ? "\n\n" : "").Append(Cap(t));
        }
        return (text.ToString(), "layout");
    }

    // MARK: Spoken commands: "new line" / "new paragraph"

    /// <summary>
    /// Splits at a spoken "new line" / "new paragraph" unless it is part of
    /// the sentence ("a new line of code", "the new paragraph is"). Returns
    /// the input unchanged when no command was used.
    /// </summary>
    public static string ApplyCommands(string flat)
    {
        var toks = Split(flat);
        var cw = NormAll(toks);
        var out_ = new List<(List<string> Ws, string Sep)>();
        var seg = new List<string>();
        int i = 0;
        bool used = false;
        while (i < toks.Count)
        {
            if (cw[i] == "new" && i + 1 < toks.Count && (cw[i + 1] == "line" || cw[i + 1] == "paragraph") && seg.Count > 0
                && i + 2 < toks.Count && !CommandBlockBefore.Contains(cw[i - 1]) && !CommandBlockAfter.Contains(cw[i + 2]))
            {
                out_.Add((seg, cw[i + 1] == "line" ? "\n" : "\n\n")); seg = new List<string>(); i += 2; used = true;
                continue;
            }
            seg.Add(toks[i]); i++;
        }
        if (!used) return flat;
        out_.Add((seg, ""));
        var text = new StringBuilder();
        for (int n = 0; n < out_.Count; n++)
        {
            var (ws, sep) = out_[n];
            var t = Strip(string.Join(" ", ws), ",;: ");
            if (n == 0 && IsGreeting(NormAll(ws))) t = RStrip(t, ",.!") + ",";
            else if (sep.Length > 0 && !TailIn(t, End)) t += ".";
            text.Append(Cap(t)).Append(sep);
        }
        return text.ToString();
    }

    // MARK: Polish (tools/cleanup-eval/polish.py)

    /// <summary>
    /// polish.py <c>polish_project</c>: the model may delete freely, except
    /// negations, numbers and names, which go only inside a proven correction;
    /// a word it changed reverts to the spoken word, a word it added is
    /// dropped. Null when more than 55% of the words would go (the caller then
    /// falls back to the conservative <see cref="Project"/>).
    /// </summary>
    public static string? Polish(string spoken, string model) => Polish(spoken, model, 0.55);

    /// <summary>polish.py <c>sensitive</c></summary>
    private static bool Sensitive(string word)
    {
        var w = Norm(word);
        return NegationWords.Contains(w) || NumberWords.Contains(w) || HasDecimal(w)
            || NumberPrefixes.Any(p => w.StartsWith(p, StringComparison.Ordinal));
    }

    private static string? Polish(string spoken, string model, double maxCut)
    {
        var words = Split(spoken);
        var out_ = Split(model);
        var kept = new SortedDictionary<int, string>();
        foreach (var op in Align(NormAll(words), NormAll(out_)))
        {
            if (op.Kind != OpKind.Keep) continue;
            var mw = Strip(out_[op.J], Quotes);
            var trail = TrailingRun(mw, Punct);
            var core = Strip(words[op.I], Punct);
            if (Norm(mw) == Norm(core)) core = Strip(mw, Punct);            // casing from the model
            kept[op.I] = core + trail;                                      // a changed word: the spoken one stays
        }
        var prot = Protected(words);
        int i = 0;
        while (i < words.Count)
        {
            if (kept.ContainsKey(i)) { i++; continue; }
            int e = i;
            while (e < words.Count && !kept.ContainsKey(e)) e++;
            var span = PyRange(i, e).Select(k => Norm(words[k])).ToList();
            // A correction marker inside a cut means the cut may hold the correction itself
            // ("সোমবারে সরি মঙ্গলবারে" -> "সোমবারে"): allowed only when proven.
            bool marked = span.Any(CorrectionMarks.Contains);
            if (!marked && span.Count >= 2)
                marked = Enumerable.Range(0, span.Count - 1).Any(k => CorrectionPairs.Contains(span[k] + " " + span[k + 1]));
            bool risky = marked || PyRange(i, e).Any(k => prot.Contains(k) || Sensitive(words[k]));
            var after = NormAll(words.Skip(e).Take(3));
            // "রিপোর্টটা মানে ফাইনাল রিপোর্টটা": the cut ends at the marker and its
            // word is said again right after -- a restatement, safe to drop.
            bool restated = span.Count > 0 && CorrectionMarks.Contains(span[^1]) && span.Take(span.Count - 1).Any(after.Contains);
            if (risky && ProofOf(words, i, e) != Proof.Strong && !restated)
                foreach (var k in PyRange(i, e)) kept[k] = words[k];
            i = e;
        }
        if (kept.Count < (1 - maxCut) * words.Count) return null;
        var text = RemoveSpaceBeforePunct(string.Join(" ", kept.Values));
        if (!(text.Length > 0 && Punct.IndexOf(text[^1]) >= 0))
            text += HasBangla(text) ? "।" : ".";
        return CapitalizeAsciiStart(text);
    }

    // MARK: Python helpers

    /// <summary>Python <c>range(a, b)</c>: empty when b &lt;= a.</summary>
    private static IEnumerable<int> PyRange(int a, int b) => a < b ? Enumerable.Range(a, b - a) : Enumerable.Empty<int>();

    /// <summary>Python <c>xs[a:b]</c> for non-negative a, b.</summary>
    private static List<T> PySlice<T>(List<T> xs, int a, int b)
    {
        int s = Math.Min(Math.Max(a, 0), xs.Count), e = Math.Min(Math.Max(b, 0), xs.Count);
        return s < e ? xs.GetRange(s, e - s) : new List<T>();
    }
}

using System.Text;
using System.Text.Json;
using UFlow.Core.Cleanup;

namespace UFlow.Tests;

/// <summary>
/// The graders of tools/cleanup-eval, ported as they are (guard.py <c>grade()</c>,
/// used by grade_app.py too, and polish.py <c>grade()</c>), plus fixture loading.
/// </summary>
internal static class CleanupEval
{
    public static string PathOf(params string[] parts) =>
        Path.Combine(new[] { AppContext.BaseDirectory, "CleanupEval" }.Concat(parts).ToArray());

    public static JsonElement Load(params string[] parts) =>
        JsonDocument.Parse(File.ReadAllText(PathOf(parts), Encoding.UTF8)).RootElement;

    public static string? Str(this JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <summary>guard.py <c>grade(c, out)</c>: right / partial / unchanged / WRONG.
    /// right: words AND line structure match. A layout the case does not want
    /// (lines in a one-line case, or list items that differ from the wanted ones)
    /// is WRONG even if the words are right; a missing layout or differently
    /// placed paragraph breaks is only partial.</summary>
    public static string GuardGrade(string said, string want, string output)
    {
        var wo = CleanupGuard.FlatWords(output);
        var ww = CleanupGuard.FlatWords(want);
        var ws = CleanupGuard.FlatWords(said);
        var so = CleanupGuard.Structure(output);
        var sw = CleanupGuard.Structure(want);
        var itemsO = so.Where(l => l.IsListItem).Select(l => l.Words).ToList();
        var itemsW = sw.Where(l => l.IsListItem).Select(l => l.Words).ToList();
        bool wordsMatch = wo.SequenceEqual(ww);
        bool badLayout = (so.Count > 1 && sw.Count == 1)
            || (itemsO.Count > 0 && (itemsO.Count != itemsW.Count || (wordsMatch && !SameLines(itemsO, itemsW))));
        if (wordsMatch)
        {
            if (so.Count == sw.Count && so.Zip(sw).All(p => p.First.IsListItem == p.Second.IsListItem
                                                           && p.First.Words.SequenceEqual(p.Second.Words)))
                return "right";
            return badLayout ? "WRONG" : "partial";
        }
        if (badLayout) return "WRONG";
        if (wo.SequenceEqual(ws)) return "unchanged";      // safe: nothing removed, nothing wrong
        if (Subseq(wo, ws) && Subseq(ww, wo)) return "partial";
        return "WRONG";
    }

    private static bool SameLines(List<IReadOnlyList<string>> a, List<IReadOnlyList<string>> b) =>
        a.Count == b.Count && a.Zip(b).All(p => p.First.SequenceEqual(p.Second));

    /// <summary>Python <c>it = iter(b); all(x in it for x in a)</c>.</summary>
    private static bool Subseq(IReadOnlyList<string> a, IReadOnlyList<string> b)
    {
        int j = 0;
        foreach (var x in a)
        {
            while (j < b.Count && b[j] != x) j++;
            if (j == b.Count) return false;
            j++;
        }
        return true;
    }

    /// <summary>polish.py <c>bare()</c>: lowercased words, punctuation and quotes as spaces.</summary>
    private static List<string> Bare(string s)
    {
        var sb = new StringBuilder();
        foreach (var c in PyText.Lower(s)) sb.Append(",.।?!;:\"'“”".IndexOf(c) >= 0 ? ' ' : c);
        return PyText.Split(sb.ToString());
    }

    /// <summary>polish.py <c>grade()</c>: WRONG when a word the right answer keeps from
    /// the speech is lost, or a word not spoken appears; right / near otherwise.</summary>
    public static string PolishGrade(string said, string want, string output)
    {
        var bs = Bare(said);
        var bo = Bare(output);
        var bw = Bare(want);
        if (bw.Any(w => bs.Contains(w) && !bo.Contains(w))) return "WRONG";
        if (bo.Any(w => !bs.Contains(w))) return "WRONG";
        return bo.SequenceEqual(bw) ? "right" : "near";
    }

    public static string Show(string s) => JsonSerializer.Serialize(s, new JsonSerializerOptions
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    });
}

using System.Text;
using System.Text.RegularExpressions;

namespace UFlow.Core;

public enum DictionaryKind
{
    /// <summary>A word the engine should lean toward, normalised to canonical casing.</summary>
    Term,
    /// <summary>A heard-phrase → written-phrase correction pair.</summary>
    Fix,
    /// <summary>
    /// A voice shortcut: say a phrase, get saved text (an email address, a
    /// signature, an address over several lines). Applied by the same
    /// correction pass as a Fix, but never fed to the engine as bias — the
    /// expansion isn't something anyone says. Written <c>@said => typed</c>.
    /// </summary>
    Shortcut,
}

/// <summary>One dictionary line. A Term's replacement is its own canonical form.</summary>
public sealed record DictionaryEntry(
    DictionaryKind Kind,
    string Match,
    string? Replacement = null,
    bool IsEnabled = true)
{
    public string Written => Replacement ?? Match;
}

/// <summary>One correction that actually fired, so history can show what changed.
/// <c>Heard</c> is the text as the engine produced it — not the stored pattern —
/// so "claude-code → Claude Code" reads truthfully.</summary>
public sealed record AppliedCorrection(string Heard, string Written, int Count);

/// <summary>
/// The post-transcription correction pass. The guarantees below are the
/// contract, not an implementation detail:
///
/// - <b>Whole word only.</b> "Claude Code" never touches "Cloudflare" or "cloud".
/// - <b>Case-insensitive</b>, replacement written in its canonical form.
/// - <b>Longest pattern wins</b> — rules are ordered longest-first in one
///   alternation, and .NET alternation is leftmost-first.
/// - <b>Exactly one pass.</b> Replacement output is never re-examined, so rules
///   cannot cascade.
/// - <b>Elastic separators.</b> Phrase words may be joined by any run of
///   whitespace or hyphens, or nothing at all — "cloud code" also catches
///   "cloudcode", "Cloud-Code", "CloudCode".
/// </summary>
public static class CorrectionEngine
{
    /// <summary>A compiled dictionary: one regex compile, reused per apply.</summary>
    public sealed class Ruleset
    {
        internal readonly Regex? Regex;
        internal readonly string[] Replacements;
        internal Ruleset(Regex? regex, string[] replacements)
        {
            Regex = regex;
            Replacements = replacements;
        }
        public bool IsEmpty => Regex is null;
    }

    public static readonly Ruleset Empty = new(null, []);

    /// <summary>Compiles enabled entries into one alternation, longest pattern first.</summary>
    public static Ruleset Build(IEnumerable<DictionaryEntry> entries)
    {
        var usable = entries
            .Where(e => e.IsEnabled)
            .Select(e => (Pattern: PatternFor(e.Match), e.Written))
            .Where(t => t.Pattern is not null)
            // Longest source phrase first; leftmost-first alternation then
            // yields longest-match semantics.
            .OrderByDescending(t => t.Pattern!.Length)
            .ToArray();

        if (usable.Length == 0) return Empty;

        // One capture group per rule, so the winning rule is identified by which
        // group matched rather than by re-testing the matched text.
        var combined = string.Join("|", usable.Select(t => $"({t.Pattern})"));
        try
        {
            var regex = new Regex(combined, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            return new Ruleset(regex, usable.Select(t => t.Written).ToArray());
        }
        catch (ArgumentException ex)
        {
            Log.Error("dictionary", $"invalid pattern; correction pass disabled: {ex.Message}");
            return Empty;
        }
    }

    /// <summary>
    /// Turns a stored phrase into a whole-word, glue-tolerant pattern.
    /// Boundaries are lookarounds rather than \b because a phrase may legally
    /// end in punctuation ("GO!"), where \b would demand a word character right
    /// after and the entry would silently never match.
    /// </summary>
    public static string? PatternFor(string phrase)
    {
        var parts = phrase.Split(
            [' ', '\t', '\n', '\r', '-', '‐'],
            StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return null;

        var body = string.Join("[\\s\\-]*", parts.Select(Regex.Escape));
        var lead = char.IsLetterOrDigit(phrase[0]) ? "(?<![0-9A-Za-z_])" : "";
        var tail = char.IsLetterOrDigit(phrase[^1]) ? "(?![0-9A-Za-z_])" : "";
        return lead + body + tail;
    }

    /// <summary>Rewrites <paramref name="text"/> and reports every correction that fired.</summary>
    public static (string Text, IReadOnlyList<AppliedCorrection> Corrections) Apply(
        Ruleset ruleset, string text)
    {
        if (ruleset.Regex is null || string.IsNullOrEmpty(text))
            return (text, []);

        var matches = ruleset.Regex.Matches(text);
        if (matches.Count == 0) return (text, []);

        var outText = new StringBuilder(text.Length);
        var cursor = 0;
        // Insertion-ordered tally: first sighting sets the order, repeats bump count.
        var tally = new Dictionary<(string Heard, string Written), int>();
        var order = new List<(string Heard, string Written)>();

        foreach (Match match in matches)
        {
            // Which alternation branch won?
            var ruleIndex = -1;
            for (var g = 1; g <= ruleset.Replacements.Length; g++)
            {
                if (match.Groups[g].Success) { ruleIndex = g - 1; break; }
            }
            if (ruleIndex < 0) continue;

            var heard = match.Value;
            var written = ruleset.Replacements[ruleIndex];

            outText.Append(text, cursor, match.Index - cursor).Append(written);
            cursor = match.Index + match.Length;

            // A rule that matched text already in canonical form is not news.
            if (heard == written) continue;
            var key = (heard, written);
            if (tally.TryGetValue(key, out var n)) tally[key] = n + 1;
            else { tally[key] = 1; order.Add((heard, written)); }
        }
        outText.Append(text, cursor, text.Length - cursor);

        var corrections = order
            .Select(o => new AppliedCorrection(o.Heard, o.Written, tally[(o.Heard, o.Written)]))
            .ToList();
        return (outText.ToString(), corrections);
    }
}

/// <summary>
/// The dictionary's on-disk format — a plain text file the user may edit in the
/// app or in their editor. It is the format of record, so a round trip through
/// it is lossless, disabled entries included.
///
/// <code>
/// Anthropic                      # a term
/// cloud code => Claude Code      # a correction pair ("->" and "→" also accepted)
/// !clawed code => Claude Code    # leading ! keeps the entry but disables it
/// @my email => me@example.com    # a voice shortcut; \n in the text is a new line
/// </code>
///
/// Same format as the Mac app's dictionary.txt. One difference, kept for files
/// written by earlier Windows builds: a trailing " #comment" is stripped from
/// term and correction lines. Shortcut lines are taken whole, as on the Mac,
/// because their text may legitimately contain " #" ("@team => see #general").
/// </summary>
public static class DictionaryStore
{
    public const string FileName = "dictionary.txt";

    private const string Header =
        "# UFlow dictionary. One entry per line.\n" +
        "#   Anthropic                  a term the engine should lean toward\n" +
        "#   cloud code => Claude Code  a correction applied after transcription\n" +
        "#   !clawed code => Claude Code  a leading ! keeps an entry but turns it off\n" +
        "#   @my email => me@example.com  a voice shortcut: say it, get the text\n" +
        "#     (\\n in a shortcut starts a new line: @my address => 12 Road\\nDhaka)\n";

    private static readonly string[] Arrows = ["=>", "->", "\u2192"];

    public static IReadOnlyList<DictionaryEntry> Parse(string text)
    {
        var entries = new List<DictionaryEntry>();
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim().TrimEnd('\r');
            if (line.Length == 0 || line[0] == '#') continue;

            var enabled = true;
            if (line[0] == '!') { enabled = false; line = line[1..].TrimStart(); }
            if (line.Length == 0) continue;
            // Strip a trailing comment, but only one introduced by whitespace,
            // so a phrase may legitimately contain '#'. Not on a shortcut line,
            // whose typed text is taken whole (as the Mac does).
            if (line[0] != '@')
            {
                var hash = line.IndexOf(" #", StringComparison.Ordinal);
                if (hash >= 0) line = line[..hash].TrimEnd();
                if (line.Length == 0) continue;
            }

            // "=>" is the documented separator; "->" and "→" are accepted
            // because people type them. The first one present wins.
            var arrow = -1;
            var arrowLength = 0;
            foreach (var candidate in Arrows)
            {
                arrow = line.IndexOf(candidate, StringComparison.Ordinal);
                if (arrow >= 0) { arrowLength = candidate.Length; break; }
            }
            if (arrow >= 0)
            {
                var match = line[..arrow].Trim();
                var replacement = line[(arrow + arrowLength)..].Trim();
                if (match.Length == 0 || replacement.Length == 0) continue;
                if (match[0] == '@')
                {
                    var said = match[1..].Trim();
                    if (said.Length == 0) continue;
                    entries.Add(new DictionaryEntry(DictionaryKind.Shortcut, said,
                        replacement.Replace("\\n", "\n", StringComparison.Ordinal), enabled));
                    continue;
                }
                entries.Add(new DictionaryEntry(DictionaryKind.Fix, match, replacement, enabled));
            }
            else
            {
                entries.Add(new DictionaryEntry(DictionaryKind.Term, line, null, enabled));
            }
        }
        return entries;
    }

    public static string Serialize(IEnumerable<DictionaryEntry> entries)
    {
        var sb = new StringBuilder(Header);
        foreach (var e in entries)
        {
            sb.Append(e.IsEnabled ? "" : "!");
            switch (e.Kind)
            {
                case DictionaryKind.Fix:
                    sb.Append(e.Match).Append(" => ").Append(e.Written);
                    break;
                case DictionaryKind.Shortcut:
                    sb.Append('@').Append(e.Match).Append(" => ")
                      .Append(e.Written.Replace("\n", "\\n", StringComparison.Ordinal));
                    break;
                default:
                    sb.Append(e.Match);
                    break;
            }
            sb.Append('\n');
        }
        return sb.ToString();
    }

    /// <summary>
    /// The short list to bias the speech engine toward: enabled terms and fixes
    /// (their written form), de-duplicated case-insensitively, capped. Never a
    /// shortcut — its expansion isn't something anyone says. Mac default cap: 40.
    /// </summary>
    public static IReadOnlyList<string> BiasTerms(IEnumerable<DictionaryEntry> entries, int limit = 40)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var terms = new List<string>();
        foreach (var e in entries)
        {
            if (!e.IsEnabled || e.Kind == DictionaryKind.Shortcut) continue;
            var term = e.Written.Trim();
            if (term.Length == 0 || !seen.Add(term)) continue;
            terms.Add(term);
            if (terms.Count == limit) break;
        }
        return terms;
    }

    /// <summary>Reads the file, or an empty list when it does not exist yet.</summary>
    public static IReadOnlyList<DictionaryEntry> Load(string path) =>
        File.Exists(path) ? Parse(File.ReadAllText(path)) : [];

    public static void Save(string path, IEnumerable<DictionaryEntry> entries)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, Serialize(entries));
    }

    /// <summary>
    /// Ordinary English words make ruinous rules — a rule for "the" would wreck
    /// every transcript — so the UI warns before accepting one.
    /// </summary>
    private static readonly HashSet<string> CommonWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "the", "a", "an", "and", "or", "but", "if", "of", "to", "in", "on", "at",
        "is", "it", "be", "as", "by", "for", "with", "that", "this", "was", "are",
        "you", "i", "he", "she", "we", "they", "not", "do", "so", "up", "out",
    };

    public static bool IsRiskyTerm(string phrase) =>
        CommonWords.Contains(phrase.Trim());
}

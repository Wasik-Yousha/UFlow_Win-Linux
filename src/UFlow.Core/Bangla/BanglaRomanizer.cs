using System.Text;

namespace UFlow.Core.Bangla;

/// <summary>
/// Turns Bangla script into the romanized Banglish people actually type
/// ("আমরা কালকে যাবো" → "amra kalke jabo"). Everything that is not Bangla
/// script — the English words Whisper already writes in English, digits,
/// punctuation — passes through untouched, so a code-switched sentence keeps
/// its English exactly as spoken.
///
/// A line-for-line port of the Mac's <c>BanglaRomanizer</c>
/// (TranscriptProcessor.swift). Colloquial values rather than a scholarly
/// transliteration: শ/ষ/স → sh, য → j, অ → o. The inherent vowel is dropped
/// where speech drops it: at the end of a word, and between two syllables that
/// already carry a vowel ("kal-ke", not "kalake"; "kor-bo", not "karabo").
/// </summary>
public static class BanglaRomanizer
{
    private const char Virama = '্';

    private static readonly Dictionary<char, string> Consonants = new()
    {
        ['ক'] = "k", ['খ'] = "kh", ['গ'] = "g", ['ঘ'] = "gh", ['ঙ'] = "ng",
        ['চ'] = "ch", ['ছ'] = "ch", ['জ'] = "j", ['ঝ'] = "jh", ['ঞ'] = "n",
        ['ট'] = "t", ['ঠ'] = "th", ['ড'] = "d", ['ঢ'] = "dh", ['ণ'] = "n",
        ['ত'] = "t", ['থ'] = "th", ['দ'] = "d", ['ধ'] = "dh", ['ন'] = "n",
        ['প'] = "p", ['ফ'] = "f", ['ব'] = "b", ['ভ'] = "bh", ['ম'] = "m",
        ['য'] = "j", ['র'] = "r", ['ল'] = "l", ['শ'] = "sh", ['ষ'] = "sh",
        ['স'] = "sh", ['হ'] = "h", ['ড়'] = "r", ['ঢ়'] = "r", ['য়'] = "y",
        ['ৎ'] = "t",
    };

    private static readonly Dictionary<char, string> IndependentVowels = new()
    {
        ['অ'] = "o", ['আ'] = "a", ['ই'] = "i", ['ঈ'] = "i", ['উ'] = "u",
        ['ঊ'] = "u", ['ঋ'] = "ri", ['এ'] = "e", ['ঐ'] = "oi", ['ও'] = "o",
        ['ঔ'] = "ou",
    };

    private static readonly Dictionary<char, string> VowelSigns = new()
    {
        ['া'] = "a", ['ি'] = "i", ['ী'] = "i", ['ু'] = "u", ['ূ'] = "u",
        ['ৃ'] = "ri", ['ে'] = "e", ['ৈ'] = "oi", ['ো'] = "o", ['ৌ'] = "ou",
    };

    /// <summary>Anusvara and visarga voice the vowel before them; chandrabindu (nasal) is dropped.</summary>
    private static readonly Dictionary<char, string> Modifiers = new()
    {
        ['ং'] = "ng", ['ঃ'] = "h", ['ঁ'] = "",
    };

    /// <summary>High-frequency words whose final vowel is spoken, which no
    /// simple schwa rule gets right.</summary>
    private static readonly Dictionary<string, string> Exceptions = new()
    {
        ["কেন"] = "keno", ["কত"] = "koto", ["এত"] = "eto", ["যত"] = "joto", ["তত"] = "toto",
        ["মত"] = "moto", ["বড়"] = "boro", ["ছোট"] = "choto", ["ভাল"] = "bhalo", ["হ্যাঁ"] = "ha",
        // The -e / -er suffix rule keeps the stem's vowel (জীবনে "jibone");
        // these stems drop it in speech.
        ["সামনে"] = "shamne", ["সামনের"] = "shamner", ["কেমনে"] = "kemne", ["আপনে"] = "apne",
    };

    /// <summary>
    /// The first-person future ("I'll go") is spoken -bo, but Whisper often
    /// writes it without its ো: যাব, দিব, করব. A list, not a shape rule: the
    /// same shapes are nouns and names that really end in a silent b.
    /// </summary>
    private static readonly HashSet<string> FutureStems =
    [
        "যাব", "দিব", "নিব", "নেব", "করব", "বলব", "খাব", "পাব", "দেখব", "শুনব", "আসব",
        "থাকব", "লিখব", "পড়ব", "রাখব", "ধরব", "ভাবব", "বসব", "উঠব", "খেলব", "কিনব",
        "বুঝব", "জানব", "চিনব", "ফেলব", "পারব", "শিখব", "বানাব", "পাঠাব", "দেখাব",
        "চালাব", "ঘুমাব", "হাঁটব", "ছাড়ব", "মারব", "চাইব", "খুঁজব", "নামব", "হাসব",
    ];

    private enum VowelKind { Inherent, None, Sign }
    private enum UnitKind { Vowel, Consonant, Modifier }

    private sealed record Unit(UnitKind Kind, string Sound, VowelKind Vowel = VowelKind.Inherent, string Sign = "", bool Joined = false);

    public static bool IsBangla(char c) => c >= 'ঀ' && c <= '৿';

    public static bool ContainsBangla(string? text) => text is not null && text.Any(IsBangla);

    public static string Apply(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        // Nukta forms arrive decomposed (NFC keeps them apart), so fold them first.
        var folded = text
            .Replace("য়", "য়")
            .Replace("ড়", "ড়")
            .Replace("ঢ়", "ঢ়");
        if (!folded.Any(IsBangla)) return text;

        var output = new StringBuilder(folded.Length + 8);
        var word = new StringBuilder();
        void Flush()
        {
            if (word.Length == 0) return;
            output.Append(Romanize(word.ToString()));
            word.Clear();
        }
        foreach (var c in folded)
        {
            switch (c)
            {
                case >= '০' and <= '৯':
                    Flush();
                    output.Append((char)('0' + (c - '০')));
                    break;
                case '।' or '॥':
                    Flush();
                    output.Append('.');
                    break;
                case '‌' or '‍' or '়':
                    break;
                default:
                    if (IsBangla(c)) word.Append(c);
                    else { Flush(); output.Append(c); }
                    break;
            }
        }
        Flush();
        return output.ToString();
    }

    private static string Romanize(string word)
    {
        if (Exceptions.TryGetValue(word, out var known)) return known;
        if (FutureStems.Contains(word)) return Romanize(word + "ো");

        // Pass 1: letters into units.
        var units = new List<Unit>();
        var afterVirama = false;
        var s = word;
        for (var i = 0; i < s.Length; i++)
        {
            var c = s[i];
            if (Consonants.TryGetValue(c, out var sound))
            {
                var joined = false;
                if (afterVirama && units.Count > 0 && units[^1].Kind == UnitKind.Consonant)
                {
                    var prev = units[^1].Sound;
                    joined = true;
                    var clusterStartsWord = units.Count == 1;
                    if (c == 'ষ' && prev == "k") // ক্ষ
                    {
                        units[^1] = new Unit(UnitKind.Consonant, "kh", VowelKind.None, Joined: false);
                        units.Add(new Unit(UnitKind.Consonant, "", VowelKind.Inherent, Joined: true));
                        afterVirama = false;
                        continue;
                    }
                    if (c == 'য') // ya-phala
                    {
                        char? next = i + 1 < s.Length ? s[i + 1] : null;
                        // Word-initial with no vowel sign it is spoken "e" (æ):
                        // ব্যবসা "bebsha", ব্যস্ত "besto".
                        if (clusterStartsWord && (next is not { } n || (!VowelSigns.ContainsKey(n) && n != Virama)))
                        {
                            units.Add(new Unit(UnitKind.Consonant, "", VowelKind.Sign, "e", Joined: true));
                            afterVirama = false;
                            continue;
                        }
                        var nextIsAa = next == 'া';
                        sound = clusterStartsWord ? (nextIsAa ? "" : "y") : (prev.Length == 1 ? prev : "");
                    }
                    else if (c == 'ব') // ba-phala
                    {
                        sound = clusterStartsWord ? "" : (prev.Length == 1 ? prev : "");
                    }
                }
                // স before a virama starts a cluster ("school", "rasta"): plain s.
                if (c == 'স' && i + 1 < s.Length && s[i + 1] == Virama) sound = "s";
                units.Add(new Unit(UnitKind.Consonant, sound, c == 'ৎ' ? VowelKind.None : VowelKind.Inherent, Joined: joined));
                afterVirama = false;
            }
            else if (c == Virama)
            {
                if (units.Count > 0 && units[^1].Kind == UnitKind.Consonant)
                    units[^1] = units[^1] with { Vowel = VowelKind.None, Sign = "" };
                afterVirama = true;
            }
            else if (VowelSigns.TryGetValue(c, out var sign))
            {
                if (units.Count > 0 && units[^1].Kind == UnitKind.Consonant)
                    units[^1] = units[^1] with { Vowel = VowelKind.Sign, Sign = sign };
                else
                    units.Add(new Unit(UnitKind.Vowel, sign));
                afterVirama = false;
            }
            else if (IndependentVowels.TryGetValue(c, out var vowel))
            {
                units.Add(new Unit(UnitKind.Vowel, vowel));
                afterVirama = false;
            }
            else if (Modifiers.TryGetValue(c, out var mod))
            {
                units.Add(new Unit(UnitKind.Modifier, mod));
                afterVirama = false;
            }
        }

        // Pass 2: decide each inherent vowel and render.
        var letters = Enumerable.Range(0, units.Count).Where(k => units[k].Kind != UnitKind.Modifier).ToList();
        var output = new StringBuilder();
        var previousVoiced = false;
        for (var position = 0; position < letters.Count; position++)
        {
            var index = letters[position];
            var unit = units[index];
            var modifierFollows = index + 1 < units.Count && units[index + 1].Kind == UnitKind.Modifier
                                  && units[index + 1].Sound.Length > 0;
            if (unit.Kind == UnitKind.Vowel)
            {
                output.Append(unit.Sound);
                previousVoiced = true;
            }
            else if (unit.Vowel == VowelKind.Sign)
            {
                output.Append(unit.Sound).Append(unit.Sign);
                previousVoiced = true;
            }
            else if (unit.Vowel == VowelKind.None)
            {
                output.Append(unit.Sound);
                previousVoiced = false;
            }
            else
            {
                var isLast = position == letters.Count - 1;
                Unit? next = null;
                if (!isLast)
                {
                    var n = units[letters[position + 1]];
                    if (n.Kind == UnitKind.Consonant && n.Vowel == VowelKind.Sign && !n.Joined) next = n;
                }
                var nextHasSign = next is not null;
                // Dropping the vowel would fuse with a following h into a
                // digraph that reads as another letter: ব্যবহার "bebohar", not "bebhar".
                var wouldFormDigraph = unit.Sound is "k" or "g" or "j" or "t" or "d" or "p" or "b" or "s"
                                       && next is not null && next.Sound.StartsWith('h');
                // A vowel suffix -e / -er on a consonant-final stem keeps the
                // stem's last vowel: জীবনে "jibone", শহরে "shohore", সময়ের "shomoyer".
                var vowelSuffixFollows = false;
                if (next is not null && next.Sign == "e" && next.Sound is "n" or "r" or "m" or "y" or "j" or "d")
                {
                    var rest = letters.Count - position - 2;
                    if (rest == 0) vowelSuffixFollows = true;
                    else if (rest == 1)
                    {
                        var after = units[letters[position + 2]];
                        vowelSuffixFollows =
                            (after.Kind == UnitKind.Consonant && after.Sound == "r" && after.Vowel == VowelKind.Inherent
                                && next.Sound != "d")                       // -er, but not plural -der
                            || after.Kind == UnitKind.Vowel;                  // emphatic -eo / -ei
                    }
                }
                bool voiced;
                if (modifierFollows || letters.Count == 1 || wouldFormDigraph || vowelSuffixFollows) voiced = true;
                else if (isLast) voiced = unit.Joined;          // "shob-do", "jach-cho"; else silent
                else if (position == 0) voiced = true;
                else voiced = !(previousVoiced && nextHasSign && !unit.Joined);
                output.Append(unit.Sound);
                if (voiced) output.Append('o');
                previousVoiced = voiced;
            }
            if (index + 1 < units.Count && units[index + 1].Kind == UnitKind.Modifier)
                output.Append(units[index + 1].Sound);
        }
        return output.ToString();
    }
}

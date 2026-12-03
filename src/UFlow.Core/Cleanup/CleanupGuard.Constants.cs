namespace UFlow.Core.Cleanup;

// Generated from tools/cleanup-eval/guard.py and polish.py (the Mac's
// CleanupGuard.swift carries the same lists); keep in sync. The Bangla words
// were copied by script, never retyped: one normalised "য়" or "ো" would make
// a rule silently stop matching. CleanupReferenceTests compares every list
// with python_reference.json.
public static partial class CleanupGuard
{
    internal const string Punct = ",.।?!;:";
    internal const string Quotes = "\"\u201C\u201D\u00AB\u00BB";
    internal const string End = ".?!";
    /// <summary>MARKERS: words whose deletion costs 0.9 in <c>Align</c>.</summary>
    internal static readonly HashSet<string> Markers = new(StringComparer.Ordinal) { "mean", "sorry", "wait", "আচ্ছা", "না", "নাহ", "মানে", "সরি" };
    /// <summary>CALL_WORDS: the word after one of these is a name and never deleted.</summary>
    internal static readonly HashSet<string> CallWords = new(StringComparer.Ordinal) { "hello", "hey", "hi", "listen", "আপা", "আপু", "দোস্ত", "ভাই", "শুনো", "শোনো" };
    /// <summary>STRONG: a span ending in one of these is a proven self-correction.</summary>
    internal static readonly HashSet<string> Strong = new(StringComparer.Ordinal) { "i mean", "no sorry", "no wait", "sorry", "wait", "না না", "না সরি", "সরি" };
    /// <summary>RESUME: "যেটা বলছিলাম" after an abandoned phrase (order as in guard.py).</summary>
    internal static readonly string[] Resume = { "যেটা বলছিলাম", "যেটা বলতেছিলাম", "যেটা বলতেছি", "যেটা বলতে চাচ্ছিলাম", "যা বলছিলাম", "what i was saying", "as i was saying" };
    /// <summary>NEVER_STUTTER: "না না" is emphasis or a correction, never a slip.</summary>
    internal static readonly HashSet<string> NeverStutter = new(StringComparer.Ordinal) { "no", "very", "অনেক", "খুব", "না" };
    /// <summary>Q_BN: Bangla question words (anywhere in the sentence).</summary>
    internal static readonly HashSet<string> QuestionWordsBangla = new(StringComparer.Ordinal) { "কই", "কখন", "কখনো", "কখনোই", "কত", "কবে", "কয়টা", "কাকে", "কার", "কি", "কিভাবে", "কিসের", "কী", "কীভাবে", "কে", "কেন", "কেনো", "কেমন", "কোথায়", "কোন", "কোনটা", "কোনদিন", "কোনো", "কোনোদিন", "ক্যান", "জীবনে", "তাই", "নাকি" };
    /// <summary>Q_EN_START: English question openers (first word of a clause).</summary>
    internal static readonly HashSet<string> QuestionStartsEnglish = new(StringComparer.Ordinal) { "am", "are", "aren't", "can", "can't", "could", "couldn't", "did", "didn't", "do", "does", "doesn't", "don't", "has", "have", "how", "is", "isn't", "may", "shall", "should", "shouldn't", "was", "were", "what", "when", "where", "which", "who", "why", "will", "won't", "would", "wouldn't" };
    /// <summary>ORDINAL</summary>
    internal static readonly Dictionary<string, int> Ordinal = new(StringComparer.Ordinal) { ["1st"] = 1, ["first"] = 1, ["firstly"] = 1, ["2nd"] = 2, ["second"] = 2, ["secondly"] = 2, ["3rd"] = 3, ["third"] = 3, ["thirdly"] = 3, ["4th"] = 4, ["fourth"] = 4, ["fourthly"] = 4, ["5th"] = 5, ["fifth"] = 5, ["fifthly"] = 5, ["6th"] = 6, ["sixth"] = 6, ["sixthly"] = 6, ["7th"] = 7, ["seventh"] = 7 };
    /// <summary>CARD</summary>
    internal static readonly Dictionary<string, int> Card = new(StringComparer.Ordinal) { ["1"] = 1, ["one"] = 1, ["2"] = 2, ["two"] = 2, ["3"] = 3, ["three"] = 3, ["4"] = 4, ["four"] = 4, ["5"] = 5, ["five"] = 5, ["6"] = 6, ["six"] = 6, ["7"] = 7, ["seven"] = 7, ["8"] = 8, ["eight"] = 8, ["9"] = 9, ["nine"] = 9, ["10"] = 10, ["ten"] = 10 };
    /// <summary>LAST_W</summary>
    internal static readonly HashSet<string> LastWords = new(StringComparer.Ordinal) { "finally", "lastly" };
    /// <summary>CONNECT</summary>
    internal static readonly HashSet<string> Connect = new(StringComparer.Ordinal) { "also", "and" };
    /// <summary>DET</summary>
    internal static readonly HashSet<string> Determiners = new(StringComparer.Ordinal) { "a", "an", "her", "his", "its", "my", "our", "that", "the", "their", "these", "this", "those", "your" };
    /// <summary>NOT_ITEM_START: an ordinal followed by these is part of the sentence.</summary>
    internal static readonly HashSet<string> NotItemStart = new(StringComparer.Ordinal) { "about", "and", "are", "at", "but", "by", "for", "from", "had", "has", "in", "is", "of", "on", "one", "ones", "or", "person", "place", "priority", "than", "thing", "time", "times", "to", "was", "were", "will", "with", "would" };
    /// <summary>GREET</summary>
    internal static readonly HashSet<string> GreetWords = new(StringComparer.Ordinal) { "dear", "hello", "hey", "hi" };
    /// <summary>SIGNOFF</summary>
    internal static readonly HashSet<string> SignoffWords = new(StringComparer.Ordinal) { "best", "cheers", "kind", "many", "regards", "sincerely", "thank", "thanks", "warm", "warmest" };
    /// <summary>CMD_BLOCK_BEFORE: "a new line", "the new paragraph" are not commands.</summary>
    internal static readonly HashSet<string> CommandBlockBefore = new(StringComparer.Ordinal) { "a", "an", "another", "any", "each", "every", "her", "his", "its", "my", "new", "no", "one", "our", "some", "that", "the", "their", "these", "this", "those", "your" };
    /// <summary>CMD_BLOCK_AFTER: "new line of code", "new paragraph is" are not commands.</summary>
    internal static readonly HashSet<string> CommandBlockAfter = new(StringComparer.Ordinal) { "are", "at", "for", "in", "is", "of", "on", "that", "to", "was", "were", "which" };
    /// <summary>polish.py CORRECTION_MARKS</summary>
    internal static readonly HashSet<string> CorrectionMarks = new(StringComparer.Ordinal) { "actually", "rather", "sorry", "wait", "মানে", "সরি" };
    /// <summary>polish.py: two-word correction markers</summary>
    internal static readonly HashSet<string> CorrectionPairs = new(StringComparer.Ordinal) { "i mean", "no wait", "না না" };
    /// <summary>polish.py NEGATION</summary>
    internal static readonly HashSet<string> NegationWords = new(StringComparer.Ordinal) { "arent", "cannot", "cant", "couldnt", "didnt", "doesnt", "don't", "dont", "isnt", "never", "no", "nobody", "not", "nothing", "shouldnt", "wasnt", "werent", "wont", "wouldnt", "না", "নাই", "নি", "নেই" };
    /// <summary>polish.py NUM_WORDS</summary>
    internal static readonly HashSet<string> NumberWords = new(StringComparer.Ordinal) { "eight", "five", "four", "hundred", "nine", "one", "seven", "six", "ten", "thousand", "three", "two", "আট", "এক", "কোটি", "চার", "ছয়", "তিন", "দশ", "দুই", "নয়", "পঁচিশ", "পাঁচ", "লাখ", "সাত", "হাজার" };
    /// <summary>polish.py sensitive(): number prefixes</summary>
    internal static readonly string[] NumberPrefixes = { "পাঁচ", "ছয়", "তিন", "চার", "দুই", "সাত", "আট", "দশ" };
}

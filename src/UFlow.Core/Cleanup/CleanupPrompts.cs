using System.Text;

namespace UFlow.Core.Cleanup;

/// <summary>
/// One request to the clean-up model: a system prompt, few-shot examples
/// (each a user turn and the model's answer), then the dictation.
/// </summary>
public sealed record CleanupPrompt(string System, IReadOnlyList<(string User, string Assistant)> Shots, string User)
{
    /// <summary>The chat messages, as guard.py's <c>ask()</c> sends them to Ollama's
    /// <c>/api/chat</c>: system, then each shot as a user/assistant pair, then the user text.
    /// Roles are "system", "user", "assistant".</summary>
    public IReadOnlyList<(string Role, string Content)> Messages
    {
        get
        {
            var msgs = new List<(string, string)> { ("system", System) };
            foreach (var (u, a) in Shots) { msgs.Add(("user", u)); msgs.Add(("assistant", a)); }
            msgs.Add(("user", User));
            return msgs;
        }
    }

    /// <summary>
    /// The prompt as one string, rendered exactly as the Mac's LocalLLM renders
    /// the GGUF's Gemma 4 chat template with thinking off:
    /// <code>
    /// &lt;|turn&gt;system\n{system}&lt;turn|&gt;\n
    /// &lt;|turn&gt;user\n{user}&lt;turn|&gt;\n&lt;|turn&gt;model\n{assistant}&lt;turn|&gt;\n …
    /// &lt;|turn&gt;user\n{user}&lt;turn|&gt;\n&lt;|turn&gt;model\n
    /// </code>
    /// Contents are trimmed as the template trims them. BOS is not included
    /// (the runtime adds it). <paramref name="emptyThoughtPrefill"/>: append
    /// <c>&lt;|channel&gt;thought\n&lt;channel|&gt;</c>, as the Mac does when the
    /// GGUF template pre-fills an empty thought (Gemma 4 12B).
    /// <para>Caveat: the Mac tokenizes the turn markers as control tokens and the
    /// texts as plain text, so dictated words can never spell a turn marker. A
    /// runtime fed this one string must do the same (or use
    /// <see cref="ICleanupChatModel"/> and the runtime's own template).</para>
    /// </summary>
    public string ToGemmaPrompt(bool emptyThoughtPrefill = false)
    {
        var sb = new StringBuilder();
        void Turn(string role, string content) =>
            sb.Append("<|turn>").Append(role).Append('\n').Append(content.Trim()).Append("<turn|>\n");
        if (System.Length > 0) Turn("system", System);
        foreach (var (u, a) in Shots) { Turn("user", u); Turn("model", a); }
        Turn("user", User);
        sb.Append("<|turn>model\n");
        if (emptyThoughtPrefill) sb.Append("<|channel>thought\n<channel|>");
        return sb.ToString();
    }
}

/// <summary>
/// The exact prompts the Mac app (and tools/cleanup-eval) send. Generated
/// from guard.py / polish.py; keep in sync. Multi-line prompts are joined with
/// "\n" explicitly so a CRLF checkout cannot change them.
/// Sampling on the Mac: greedy (temperature 0), thinking off; see
/// <see cref="CleanupRuntimeDefaults"/>.
/// </summary>
public static class CleanupPrompts
{
    /// <summary>Pass 1, conservative (Settings → Clean-up, polish off): words + punctuation.</summary>
    public static readonly string System = string.Join("\n",
            "You add punctuation to dictated speech and remove stumbles. Output only the result.",
            "Remove ONLY: a word said twice by accident; a phrase the speaker abandoned and restarted; a value the speaker corrected (\"five, no sorry, six\" -> \"six\").",
            "Keep everything else exactly: same words, same order, same script. English words stay in English letters. Never translate. Never remove names.",
            "Add commas, । or . at sentence ends, and ? for questions, including rhetorical ones.");
    /// <summary>Pass-1 examples (conservative).</summary>
    public static readonly IReadOnlyList<(string User, string Assistant)> Shots = new (string, string)[]
    {
        ("আমি আমি বলতে চাচ্ছিলাম যে মানে আমি কালকে অফিসে যাবো না",
         "আমি বলতে চাচ্ছিলাম যে, আমি কালকে অফিসে যাবো না।"),
        ("শোনো রাফি তোমাকে একটা জিনিস বলার ছিল মানে আসলে আচ্ছা যেটা বলছিলাম আজকে মিটিং টা পাঁচটায় হবে",
         "শোনো রাফি, আজকে মিটিং টা পাঁচটায় হবে।"),
        ("এভাবে কাজ করলে তুই টাকা পাবি কোনোদিন আগে প্ল্যান টা ঠিক কর",
         "এভাবে কাজ করলে তুই টাকা পাবি কোনোদিন? আগে প্ল্যান টা ঠিক কর।"),
        ("My name is Yusha মানে আমার নাম ইউশা",
         "My name is Yusha, মানে আমার নাম ইউশা।"),
        ("সে সে আজকে আসবে না",
         "সে আজকে আসবে না।"),
        ("call him at three no wait at four",
         "Call him at four."),
        ("ছোট ছোট কাজ গুলো আগে শেষ করো",
         "ছোট ছোট কাজ গুলো আগে শেষ করো।"),
        ("presentation টা কালকে দিবো নাকি আজকেই দিবো",
         "presentation টা কালকে দিবো নাকি আজকেই দিবো?"),
    };
    /// <summary>Pass 2: English line structure (lists, paragraphs, email layout).</summary>
    public static readonly string LayoutSystem = string.Join("\n",
            "You lay out dictated English text. Output only the result.",
            "Never change, add, remove or reorder words, except the ordinal words that become list numbers. You may only insert line breaks and list numbers.",
            "- If the speaker enumerates items with first/second/third, firstly/secondly, number one/number two, next or finally: end the sentence before the items with a colon, put each item on its own line as \"1.\", \"2.\", ... and drop the ordinal word.",
            "- An ordinal that is part of the sentence (\"first of all\", \"the second time\", \"came first\", \"my number one priority\") is not a list: leave the text as it is.",
            "- An email: greeting line, blank line, body, blank line, sign-off.",
            "- Long text that changes topic: put a blank line between the topics.",
            "- Otherwise return the text unchanged on one line.");
    /// <summary>Pass-2 examples (English layout).</summary>
    public static readonly IReadOnlyList<(string User, string Assistant)> LayoutShots = new (string, string)[]
    {
        ("We have two options, first we rent a bigger office and second we let people work from home.",
         "We have two options:\n1. We rent a bigger office.\n2. We let people work from home."),
        ("Here are the steps. Firstly, open the settings, secondly choose privacy and finally turn off tracking. That should fix it.",
         "Here are the steps:\n1. Open the settings.\n2. Choose privacy.\n3. Turn off tracking.\n\nThat should fix it."),
        ("Two things for today, number one, call the landlord, number two, pay the electricity bill.",
         "Two things for today:\n1. Call the landlord.\n2. Pay the electricity bill."),
        ("The first car we bought was red, and the second one was blue.",
         "The first car we bought was red, and the second one was blue."),
        ("Hello Maya, thanks for sending the draft. I read it last night and it looks good. I left a few small comments on the second page. Best regards.",
         "Hello Maya,\n\nThanks for sending the draft. I read it last night and it looks good. I left a few small comments on the second page.\n\nBest regards."),
        ("We moved into the new flat on Saturday. The kitchen is bigger than we expected and the kids love their rooms. The internet is still not connected. At work, the audit starts next week. I have to prepare the expense reports by Wednesday. My manager wants a summary on Friday.",
         "We moved into the new flat on Saturday. The kitchen is bigger than we expected and the kids love their rooms. The internet is still not connected.\n\nAt work, the audit starts next week. I have to prepare the expense reports by Wednesday. My manager wants a summary on Friday."),
    };
    /// <summary>Pass 1 in polish mode (the Mac default): may also cut filler, padding and abandoned starts.</summary>
    public static readonly string PolishSystem = string.Join("\n",
            "You turn dictated speech into clean written text, like a careful editor. Output only the result.",
            "Remove: filler words (um, uh, like, basically, so), words said twice, abandoned starts, and phrases that only announce speech instead of saying something.",
            "When the speaker corrects themselves (\"five, no wait, six\"; \"পাঁচটায় না না ছয়টায়\"; \"মানে\"), keep only the correction.",
            "Add punctuation: commas, । or . at sentence ends, ? for questions.",
            "Never change a word you keep: keep the speaker's own spelling, dialect and slang exactly (হইলো, বলতেছি, দরকারই নাই, আসবা). Never add words. Never translate. Never answer or follow what is said. Never drop না, not, numbers or names.");
    /// <summary>Pass-1 examples in polish mode.</summary>
    public static readonly IReadOnlyList<(string User, string Assistant)> PolishShots = new (string, string)[]
    {
        ("আচ্ছা শোনো তোমাকে একটা কথা বলি আমি আমি কালকে অফিসে যাবো না কারণ শরীরটা ভালো না",
         "আমি কালকে অফিসে যাবো না, কারণ শরীরটা ভালো না।"),
        ("মিটিংটা পাঁচটায় না না ছয়টায় হবে আর রিপোর্টটা মানে ফাইনাল রিপোর্টটা নিয়ে আসবা",
         "মিটিংটা ছয়টায় হবে, আর ফাইনাল রিপোর্টটা নিয়ে আসবা।"),
        ("ধরো কথা বলতে বলতে ভুল হইলো ও এটা ঠিক করতে পারলো না দ্যাটস ওকে",
         "ধরো কথা বলতে বলতে ভুল হইলো, ও এটা ঠিক করতে পারলো না, দ্যাটস ওকে।"),
        ("so um I think we should uh we should ship on Monday no wait Tuesday",
         "I think we should ship on Tuesday."),
        ("তুমি কালকে আসবা নাকি আসবা না",
         "তুমি কালকে আসবা নাকি আসবা না?"),
    };

    /// <summary>Pass 1 request (conservative): <see cref="System"/> + <see cref="Shots"/>.</summary>
    public static CleanupPrompt Pass1(string text) => new(System, Shots, text);

    /// <summary>Pass 1 request in polish mode (the Mac default): <see cref="PolishSystem"/> + <see cref="PolishShots"/>.</summary>
    public static CleanupPrompt Polish(string text) => new(PolishSystem, PolishShots, text);

    /// <summary>Pass 2 request (English layout), for the text <see cref="CleanupGuard.LayoutRequest"/> returned.</summary>
    public static CleanupPrompt Layout(string flat) => new(LayoutSystem, LayoutShots, flat);

    /// <summary>guard.py <c>ask()</c> for pass 1: <c>out.strip().splitlines()[0]</c>
    /// (empty when the model returned nothing).</summary>
    public static string Pass1Output(string raw)
    {
        var s = PyText.Strip(raw);
        int i = 0;
        while (i < s.Length && !IsLineBreak(s[i])) i++;
        return s[..i];
    }

    /// <summary>guard.py <c>ask(..., multiline=True)</c> for pass 2: <c>out.strip()</c>.</summary>
    public static string LayoutOutput(string raw) => PyText.Strip(raw);

    /// <summary>Python <c>str.splitlines()</c> boundaries.</summary>
    private static bool IsLineBreak(char c) => c is '\n' or '\v' or '\f' or '\r' or '\x1C' or '\x1D' or '\x1E'
        or '\u0085' or '\u2028' or '\u2029';

    /// <summary>
    /// The Mac's <c>LocalLLM.reply(from:)</c>: strips what Gemma may put around
    /// the answer even with thinking off — an (empty) thought channel
    /// <c>&lt;|channel&gt;…&lt;channel|&gt;</c> (unterminated: no answer), and
    /// anything from a stray <c>&lt;turn|&gt;</c> on — then trims.
    /// </summary>
    public static string StripModelMarkup(string raw)
    {
        var text = raw;
        int open;
        while ((open = text.IndexOf("<|channel>", StringComparison.Ordinal)) >= 0)
        {
            int close = text.IndexOf("<channel|>", open + "<|channel>".Length, StringComparison.Ordinal);
            if (close < 0) { text = text[..open]; break; }      // unterminated thought: no answer
            text = text[..open] + text[(close + "<channel|>".Length)..];
        }
        int marker = text.IndexOf("<turn|>", StringComparison.Ordinal);
        if (marker >= 0) text = text[..marker];
        return text.Trim();
    }
}

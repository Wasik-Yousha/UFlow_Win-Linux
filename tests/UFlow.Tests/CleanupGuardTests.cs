using UFlow.Core.Cleanup;
using Xunit;

namespace UFlow.Tests;

/// <summary>The Mac's own self-check cases (TranscriptProcessor.swift) for the guard
/// and the padding filter, plus the C#-only pieces: Python string semantics,
/// the "needs the model?" gate, prompt rendering and the model table.</summary>
public class CleanupGuardTests
{
    [Theory]
    // a word the model changed (here: transliterated) is reverted to the spoken word
    [InlineData("আমার urgent কাজ আছে", "আমার अर्जেন্ট কাজ আছে।", "আমার urgent কাজ আছে।")]
    // the name after শোনো is never deleted
    [InlineData("শোনো রাফি আজকে মিটিং আছে", "শোনো, আজকে মিটিং আছে।", "শোনো, রাফি আজকে মিটিং আছে।")]
    // "না না" is emphasis, not a stutter
    [InlineData("না না আমি রাগ করিনি", "আমি রাগ করিনি।", "না না আমি রাগ করিনি।")]
    // a real stutter and a proven self-correction are removed
    [InlineData("সে সে আজকে আসবে না", "সে আজকে আসবে না।", "সে আজকে আসবে না।")]
    [InlineData("call him at three no wait at four", "Call him at four.", "Call him at four.")]
    // quotation marks the model wraps around its answer are dropped
    [InlineData("start a new paragraph after the quote", "\"Start a new paragraph after the quote.\"", "Start a new paragraph after the quote.")]
    // a dropped negation comes back
    [InlineData("আমি কালকে অফিসে যাবো না", "আমি কালকে অফিসে যাবো।", "আমি কালকে অফিসে যাবো না।")]
    // an unproven deletion comes back (a number here)
    [InlineData("send me five copies", "Send me copies.", "Send me five copies.")]
    // a "?" the speech engine wrote (rising pitch) survives the model's "." (checked with guard.py)
    [InlineData("are you coming?", "Are you coming.", "Are you coming?")]
    [InlineData("তুমি কি আসবে?", "তুমি কি আসবে।", "তুমি কি আসবে?")]
    // "মানে" alone proves nothing: it comes back
    [InlineData("call me মানে text me later", "Call me, text me later.", "Call me, মানে text me later.")]
    public void GuardKeepsOnlyProvenEdits(string said, string model, string expected) =>
        Assert.Equal(expected, CleanupGuard.Finalize(said, model, null));

    [Theory]
    [InlineData("আমি কালকে যাবো?", "আমি কালকে যাবো।")]
    [InlineData("I will send it?", "I will send it.")]
    [InlineData("তুমি কি কালকে আসবে?", "তুমি কি কালকে আসবে?")]
    [InlineData("Can you send it?", "Can you send it?")]
    [InlineData("It works, right?", "It works, right?")]
    [InlineData("Hey, how are you?", "Hey, how are you?")]
    [InlineData("Done।", "Done.")]
    public void QuestionMarksOnlyWhereTheSentenceAsks(string input, string expected) =>
        Assert.Equal(expected, CleanupGuard.FixQuestions(input));

    [Fact]
    public void SpokenCommands()
    {
        Assert.Equal("Hi team,\n\nThe report is ready.\nThanks",
            CleanupGuard.ApplyCommands("Hi team new paragraph the report is ready new line thanks"));
        Assert.Equal("we need a new line of code", CleanupGuard.ApplyCommands("we need a new line of code"));
    }

    [Theory]
    [InlineData("কিন্তু ধরো তোমাকে একটা কথা বলতে চাচ্ছি সেটা হচ্ছে যে আচ্ছা শোনো যেটা বলতেছিলাম আমাদের কালকে একটা ইভেন্ট আছে",
                "কিন্তু ধরো আমাদের কালকে একটা ইভেন্ট আছে")]
    [InlineData("তোমাকে একটা কথা বলি সেটা হচ্ছে আচ্ছা শোনো কালকে আমাদের একটা event আছে", "কালকে আমাদের একটা event আছে")]
    [InlineData("আমি যেটা বলছিলাম সেটা ভুল ছিল", "আমি যেটা বলছিলাম সেটা ভুল ছিল")]
    [InlineData("সেটা হচ্ছে না আজকে", "সেটা হচ্ছে না আজকে")]
    [InlineData("আচ্ছা শোনো", "আচ্ছা শোনো")]
    [InlineData("The thing is, we need more time.", "We need more time.")]
    [InlineData("Let me tell you something, the build is green.", "The build is green.")]
    public void PaddingDroppedWhenMoreFollows(string input, string expected) =>
        Assert.Equal(expected, PaddingFilter.Apply(input));

    [Fact]
    public void PythonCaseMappings()
    {
        Assert.Equal("i̇", PyText.Lower("İ"));
        Assert.Equal("STRASSE", PyText.Upper("straße"));
        Assert.Equal("I", PyText.Upper("ı"));
        Assert.Equal("οδος", PyText.Lower("ΟΔΟΣ"));
        Assert.Equal("σ", PyText.Lower("Σ"));
        // য় as U+09AF U+09BC and as U+09DF stay different words (no canonical equivalence)
        Assert.NotEqual(CleanupGuard.Norm("য়"), CleanupGuard.Norm("য়"));
        // Python whitespace includes U+001C..U+001F, which .NET's char.IsWhiteSpace does not
        Assert.Equal(new[] { "a", "b" }, PyText.Split("a\u001Cb"));
        Assert.Equal(2, PyText.Len("না"));
        Assert.Equal("😀b", PyText.Suffix("a😀b", 2));
    }

    [Theory]
    [InlineData("Sounds good, see you then.", false)]
    [InlineData("Bye bye, see you then.", false)]
    [InlineData("sounds good see you then", true)]               // no punctuation (Whisper)
    [InlineData("আমি ভালো আছি।", true)]                          // Bangla
    [InlineData("I think the the plan works.", true)]           // repeated word
    [InlineData("I think, I think we should go.", true)]        // repeated phrase
    [InlineData("Call him at three, no wait, at four.", true)]  // correction
    [InlineData("Ami bhalo achi.", true)]                       // Banglish
    [InlineData("First buy milk. Second call mom.", true)]      // spoken list
    public void MightNeedCleanup(string text, bool expected) =>
        Assert.Equal(expected, CleanupPipeline.MightNeedCleanup(text));

    [Fact]
    public void MightNeedCleanupForLayoutOnlyWhenLayoutIsAllowed()
    {
        const string email = "Hi Sam, the report is done and the numbers look fine to me, I sent it to the team this morning as well. Thanks.";
        Assert.True(CleanupGuard.NeedsLayout(email));
        Assert.True(CleanupPipeline.MightNeedCleanup(email, layout: true));
        Assert.False(CleanupPipeline.MightNeedCleanup(email, layout: false));
    }

    [Fact]
    public void BudgetScalesWithLength()
    {
        Assert.Equal(TimeSpan.FromMilliseconds(2400), CleanupPipeline.Budget(10));
        Assert.Equal(TimeSpan.FromSeconds(6), CleanupPipeline.Budget(500));
    }

    [Fact]
    public void GemmaPromptRendering()
    {
        var p = CleanupPrompts.Pass1("hello there friend");
        var s = p.ToGemmaPrompt();
        Assert.StartsWith("<|turn>system\nYou add punctuation to dictated speech", s, StringComparison.Ordinal);
        Assert.Contains("<turn|>\n<|turn>user\nআমি আমি বলতে চাচ্ছিলাম যে মানে আমি কালকে অফিসে যাবো না<turn|>\n<|turn>model\nআমি বলতে চাচ্ছিলাম যে, আমি কালকে অফিসে যাবো না।<turn|>\n", s, StringComparison.Ordinal);
        Assert.EndsWith("<|turn>user\nhello there friend<turn|>\n<|turn>model\n", s, StringComparison.Ordinal);
        Assert.EndsWith("<|turn>model\n<|channel>thought\n<channel|>", p.ToGemmaPrompt(emptyThoughtPrefill: true), StringComparison.Ordinal);
        Assert.Equal(1 + 2 * CleanupPrompts.Shots.Count + 1, p.Messages.Count);
        Assert.Equal(("system", CleanupPrompts.System), p.Messages[0]);
        Assert.Equal(("user", "hello there friend"), p.Messages[^1]);
    }

    [Theory]
    [InlineData("  Hello there.\nSecond line", "Hello there.")]
    [InlineData("", "")]
    [InlineData("\n\nAnswer\r\nmore", "Answer")]
    public void Pass1OutputIsTheFirstLine(string raw, string expected) =>
        Assert.Equal(expected, CleanupPrompts.Pass1Output(raw));

    [Theory]
    [InlineData("<|channel>thought\n<channel|>Call him at four.", "Call him at four.")]
    [InlineData("Call him at four.<turn|>\n<|turn>user", "Call him at four.")]
    [InlineData("<|channel>thinking forever", "")]
    public void ModelMarkupIsStripped(string raw, string expected) =>
        Assert.Equal(expected, CleanupPrompts.StripModelMarkup(raw));

    [Fact]
    public void ModelTable()
    {
        const ulong GiB = 1UL << 30;
        Assert.Equal(new[] { CleanupModels.E2B }, CleanupModels.ChoicesForMemory(8 * GiB));
        Assert.Equal(new[] { CleanupModels.E4B }, CleanupModels.ChoicesForMemory(16 * GiB));
        Assert.Equal(new[] { CleanupModels.E4B, CleanupModels.E12B }, CleanupModels.ChoicesForMemory(24 * GiB));
        Assert.Equal(CleanupModels.E4B, CleanupModels.ActiveModel(CleanupModels.E12B, m => m == CleanupModels.E4B));
        Assert.Null(CleanupModels.ActiveModel(CleanupModels.E2B, m => m == CleanupModels.E4B));
        Assert.Equal("https://huggingface.co/ggml-org/gemma-4-E4B-it-GGUF/resolve/main/gemma-4-E4B-it-Q4_0.gguf", CleanupModels.E4B.Url);
        Assert.Equal(CleanupModels.E12B, CleanupModels.ById("e12b"));
        Assert.Equal(TimeSpan.FromSeconds(60), CleanupRuntimeDefaults.IdleUnloadDelay(8 * GiB));
        Assert.Equal(46, CleanupRuntimeDefaults.MaxTokens(20));
    }
}

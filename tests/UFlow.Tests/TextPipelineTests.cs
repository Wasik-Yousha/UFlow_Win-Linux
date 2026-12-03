using UFlow.Core;
using UFlow.Core.Text;
using Xunit;

namespace UFlow.Tests;

/// <summary>
/// The whole text half of a dictation, in the Mac's order. Each case pins a
/// place where running the steps in another order, or ignoring a flag, would
/// show.
/// </summary>
public class TextPipelineTests
{
    private static readonly CorrectionEngine.Ruleset Rules = CorrectionEngine.Build([
        new DictionaryEntry(DictionaryKind.Fix, "cloud code", "Claude Code"),
        new DictionaryEntry(DictionaryKind.Term, "Supabase"),
        new DictionaryEntry(DictionaryKind.Shortcut, "my sig", "Thanks ,,\nYousha"),
    ]);

    private static TextPipelineResult Run(string raw, TextContext? ctx = null) =>
        TextPipeline.Process(raw, Rules, ctx ?? new TextContext());

    [Fact]
    public void DefaultsAreTheMacs()
    {
        var ctx = new TextContext();
        Assert.True(ctx.DropPadding);
        Assert.True(ctx.FormatForApp);
        Assert.Equal(AppKind.Other, ctx.App);
        Assert.Null(ctx.TextBeforeCursor);
        Assert.Null(ctx.InsertingMidSentence);
    }

    [Fact]
    public void FillersGoThenTheDictionarySeesTheMeantWords()
    {
        var r = Run("I use, um, cloud code with supabase.");
        Assert.Equal("I use Claude Code with Supabase.", r.Text);
        Assert.Equal([new AppliedCorrection("cloud code", "Claude Code", 1),
                      new AppliedCorrection("supabase", "Supabase", 1)], r.Corrections);
    }

    [Fact]
    public void FillersGoEvenWithPaddingOff_TheMacHasNoSwitchForThem() =>
        Assert.Equal("So I think", Run("So, um, I think", new TextContext { DropPadding = false }).Text);

    [Fact]
    public void PaddingGoesOnlyWhenDropPaddingIsOn()
    {
        const string said = "The thing is, we need more time.";
        Assert.Equal("We need more time.", Run(said).Text);
        Assert.Equal(said, Run(said, new TextContext { DropPadding = false }).Text);
    }

    [Fact]
    public void TidyRunsBeforeTheDictionary_SoAShortcutIsTypedExactly()
    {
        var r = Run("Done ,, my sig");
        Assert.Equal("Done, Thanks ,,\nYousha", r.Text);
    }

    [Fact]
    public void ControlCharactersNeverReachTheTarget() =>
        Assert.Equal("ab\tc", Run("a\u001Bb\tc").Text);

    [Fact]
    public void TerminalGetsOneLineAndNoClosingPeriod()
    {
        var r = Run("Please sign it my sig", new TextContext { App = AppKind.Terminal, TextBeforeCursor = "$ ls" });
        Assert.Equal("Please sign it Thanks ,, Yousha", r.Text);
        // A terminal buffer is not a sentence: no cursor fitting there.
        Assert.Equal(r.Text, r.TextToType);
    }

    [Fact]
    public void ChatOneLinerLosesItsPeriod() =>
        Assert.Equal("Sounds good, see you at 6",
            Run("Sounds good, see you at 6.", new TextContext { App = AppKind.Chat }).Text);

    [Fact]
    public void FormatForAppOffLeavesStyleAndCursorAlone()
    {
        var r = Run("Send it today.", new TextContext
        {
            FormatForApp = false, App = AppKind.Chat, TextBeforeCursor = "and", IsOrdinaryWord = _ => true,
        });
        Assert.Equal("Send it today.", r.Text);
        Assert.Equal("Send it today.", r.TextToType);
    }

    [Fact]
    public void MidSentenceDictationFitsTheCursor_HistoryKeepsTheCleanText()
    {
        var ctx = new TextContext { TextBeforeCursor = "and", IsOrdinaryWord = w => w == "send" };
        var r = Run("Send it today.", ctx);
        Assert.True(ctx.InsertingMidSentence);
        Assert.Equal("Send it today.", r.Text);
        Assert.Equal(" send it today.", r.TextToType);
    }

    [Fact]
    public void UnknownAppAndCursorChangeNothingButTheSafeSteps() =>
        Assert.Equal("Hi team,\n\nThe build is green.",
            Run("Hi team,\n\nThe build is green.", new TextContext { App = AppClassifier.Classify("some-unknown-app") }).TextToType);

    [Theory]
    [InlineData("")]
    [InlineData("Um.")]
    [InlineData("  \n ")]
    public void NothingLeftIsEmpty(string raw)
    {
        var r = Run(raw, new TextContext { TextBeforeCursor = "and" });
        Assert.True(r.IsEmpty);
        Assert.Equal(r.Text, r.TextToType);
    }

    [Fact]
    public void DictionaryServiceOverloadReadsTheFile()
    {
        var dir = Path.Combine(Path.GetTempPath(), "uflow-pipeline-" + Guid.NewGuid().ToString("N"));
        try
        {
            var path = Path.Combine(dir, DictionaryStore.FileName);
            DictionaryStore.Save(path, [new DictionaryEntry(DictionaryKind.Shortcut, "my email", "me@example.com")]);
            var r = TextPipeline.Process("Write to my email.", new DictionaryService(path),
                new TextContext { App = AppKind.Chat });
            Assert.Equal("Write to me@example.com.", r.Text);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }
}

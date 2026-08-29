using UFlow.Core;
using Xunit;

namespace UFlow.Tests;

/// <summary>
/// The dictionary contract, pinned by tests: glue-tolerant whole-phrase
/// matching, longest wins, exactly one pass, and a lossless round trip through
/// the text file. Each case is a way the correction pass has to be able to
/// fail, not a restatement of how it is written.
/// </summary>
public class CorrectionEngineTests
{
    private static CorrectionEngine.Ruleset Rules(params (string Heard, string Written)[] pairs) =>
        CorrectionEngine.Build(pairs.Select(p =>
            new DictionaryEntry(DictionaryKind.Fix, p.Heard, p.Written)));

    private static string Apply(CorrectionEngine.Ruleset r, string text) =>
        CorrectionEngine.Apply(r, text).Text;

    [Theory]
    [InlineData("cloud code")]
    [InlineData("Cloud-Code")]
    [InlineData("CloudCode")]
    [InlineData("cloud  code")]
    public void GlueTolerance_MatchesSpacedHyphenatedAndGlued(string input) =>
        Assert.Equal("Claude Code", Apply(Rules(("cloud code", "Claude Code")), input));

    [Theory]
    [InlineData("Cloudflare")]
    [InlineData("the cloud")]
    [InlineData("cloudy")]
    [InlineData("code cloud")]
    [InlineData("mycloudcodex")]
    public void NeverCorruptsWordsThatMerelyStartTheSame(string safe) =>
        Assert.Equal(safe, Apply(Rules(("cloud code", "Claude Code")), safe));

    [Fact]
    public void LongestMatchWinsOverShorterOverlappingRule() =>
        Assert.Equal("Claude Code",
            Apply(Rules(("cloud", "CLOUD"), ("cloud code", "Claude Code")), "cloud code"));

    [Fact]
    public void OnePassOnly_RulesNeverCascade() =>
        Assert.Equal("b c", Apply(Rules(("a b", "b c"), ("b c", "WRONG")), "a b"));

    [Fact]
    public void TermNormalisesCasingAndReportsWhatWasHeard()
    {
        var term = CorrectionEngine.Build([
            new DictionaryEntry(DictionaryKind.Term, "Claude Code")]);
        var (text, corrections) = CorrectionEngine.Apply(term, "saying claude-code twice: claude-code");

        Assert.Equal("saying Claude Code twice: Claude Code", text);
        Assert.Equal([new AppliedCorrection("claude-code", "Claude Code", 2)], corrections);
    }

    [Fact]
    public void PunctuationTerminatedPhrasesStillMatch() =>
        Assert.Equal("our YouTube GO! is working",
            Apply(Rules(("youtube go!", "YouTube GO!")), "our youtube go! is working"));

    [Fact]
    public void TrailingPossessivesSurvive() =>
        Assert.Equal("Wispr Flow's speed",
            Apply(Rules(("wispr flow", "Wispr Flow")), "wispr flow's speed"));

    [Fact]
    public void CanonicalTextIsRewrittenButNotReportedAsNews()
    {
        var (text, corrections) = CorrectionEngine.Apply(
            Rules(("cloud code", "Claude Code")), "Claude Code is fine");
        Assert.Equal("Claude Code is fine", text);
        Assert.Empty(corrections);
    }

    [Fact]
    public void DisabledEntriesDoNotFire() =>
        Assert.Equal("cloud code", Apply(
            CorrectionEngine.Build([
                new DictionaryEntry(DictionaryKind.Fix, "cloud code", "Claude Code", IsEnabled: false)]),
            "cloud code"));

    [Fact]
    public void EmptyDictionaryLeavesTextAlone() =>
        Assert.Equal("anything", Apply(CorrectionEngine.Build([]), "anything"));

    // --- The file is the format of record: round trips must be lossless -----

    [Fact]
    public void DictionaryFileRoundTripIsLossless()
    {
        var written = DictionaryStore.Serialize([
            new DictionaryEntry(DictionaryKind.Term, "Anthropic"),
            new DictionaryEntry(DictionaryKind.Fix, "cloud code", "Claude Code"),
            new DictionaryEntry(DictionaryKind.Term, "Supabase", IsEnabled: false),
        ]);
        var readBack = DictionaryStore.Parse(written);

        Assert.Equal(3, readBack.Count);
        Assert.Equal(DictionaryKind.Term, readBack[0].Kind);
        Assert.Equal("Anthropic", readBack[0].Match);
        Assert.Equal(DictionaryKind.Fix, readBack[1].Kind);
        Assert.Equal("cloud code", readBack[1].Match);
        Assert.Equal("Claude Code", readBack[1].Written);
        Assert.Equal("Supabase", readBack[2].Match);
        Assert.False(readBack[2].IsEnabled);
    }

    [Fact]
    public void ArrowFormAlsoAccepted_BecausePeopleTypeIt() =>
        Assert.Equal("Vercel", DictionaryStore.Parse("vercell -> Vercel")[0].Written);

    [Fact]
    public void CommentsAndBlankLinesAreIgnored() =>
        Assert.Single(DictionaryStore.Parse("# a comment\n\n   \nAnthropic\n"));

    [Fact]
    public void OrdinaryEnglishWordsAreFlaggedAsRisky()
    {
        Assert.True(DictionaryStore.IsRiskyTerm("the"));
        Assert.False(DictionaryStore.IsRiskyTerm("Anthropic"));
    }
}

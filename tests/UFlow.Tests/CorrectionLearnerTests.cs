using UFlow.Core;
using UFlow.Core.Text;
using Xunit;

namespace UFlow.Tests;

/// <summary>
/// "Learn from my corrections": (field after paste, field later, dictated) →
/// proposed fixes. The Mac's self-check cases, verbatim.
/// </summary>
public class CorrectionLearnerTests
{
    private static readonly HashSet<string> Ordinary =
        ["daily", "weekly", "there", "their", "great", "awesome", "it's", "its"];

    private static IReadOnlyList<LearnedFix> Learned(string before, string after, string dictated) =>
        CorrectionLearner.Suggestions(before, after, dictated, Ordinary.Contains);

    private const string Said = "I use cloud code daily.";

    public static TheoryData<string, string, LearnedFix[]> Cases => new()
    {
        // The example: the neighbour that only changed case joins the fix.
        { "Notes: " + Said, "Notes: I use Claude Code daily.", [new("cloud code", "Claude Code")] },
        // Found inside a field the user also edited elsewhere, and typed on after.
        { "Dear team, " + Said, "Hi all, I use Claude Code daily. More later.", [new("cloud code", "Claude Code")] },
        // Two words merged into one.
        { "We deploy on super base today", "We deploy on Supabase today", [new("super base", "Supabase")] },
        // Not learnable: unchanged, casing only, punctuation only.
        { Said, Said, [] },
        { Said, "I use Cloud Code daily.", [] },
        { Said, "I use cloud code, daily!", [] },
        // Not learnable: unrelated word, plain-English swap, added word, rewrite.
        { Said, "I use cloud code awesome.", [] },
        { Said, "I use cloud code weekly.", [] },
        { Said, "I use cloud code nearly daily.", [] },
        { Said, "Totally different sentence here now.", [] },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void LearnsOnlyRealVocabularyFixes(string before, string after, LearnedFix[] expected)
    {
        var dictated = before.EndsWith(Said, StringComparison.Ordinal) ? Said : before;
        Assert.Equal(expected, Learned(before, after, dictated));
    }

    [Fact]
    public void AOneWordDictationHasNothingToAnchorIt() =>
        Assert.Empty(Learned("Vercell", "Vercel", "Vercell"));

    [Fact]
    public void FindsTheDictationInALongDocument()
    {
        var filler = string.Concat(Enumerable.Repeat("Lorem ipsum dolor sit amet. ", 300));
        var before = filler + Said + " " + filler;
        var after = filler + "I use Claude Code daily." + " " + filler;
        Assert.Equal([new LearnedFix("cloud code", "Claude Code")], Learned(before, after, Said));
    }

    [Fact]
    public void FixesTheDictionaryAlreadyMakesAreNotProposedAgain()
    {
        var rules = CorrectionEngine.Build([new DictionaryEntry(DictionaryKind.Fix, "cloud code", "Claude Code")]);
        LearnedFix[] fixes = [new("cloud code", "Claude Code"), new("super base", "Supabase")];
        Assert.Equal([new LearnedFix("super base", "Supabase")], CorrectionLearner.NotYetKnown(fixes, rules));
    }

    [Theory]
    [InlineData("kitten", "sitting", 1 - 3.0 / 7)]
    [InlineData("same", "same", 1.0)]
    [InlineData("", "x", 0.0)]
    public void SimilarityIsOneMinusNormalisedEditDistance(string a, string b, double expected) =>
        Assert.Equal(expected, SoundAlike.Similarity(a, b), 6);

    [Fact]
    public void SoundKeysMatchAcrossSpellings()
    {
        Assert.Equal(SoundAlike.Key("phone"), SoundAlike.Key("fone"));
        Assert.Equal("", SoundAlike.Key("আমি"));
    }
}

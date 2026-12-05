using UFlow.Core;
using Xunit;

namespace UFlow.Tests;

/// <summary>
/// Voice shortcuts in dictionary.txt: "@said => typed", \n for a new line,
/// lossless round trip, expansion in place, never biased — the Mac's format and
/// self-check cases, plus the compatibility edges of the Windows parser.
/// </summary>
public class VoiceShortcutTests
{
    private static readonly DictionaryEntry Address =
        new(DictionaryKind.Shortcut, "my address", "12 Lake Road\nDhaka 1212");

    [Fact]
    public void ShortcutRoundTripsThroughTheFile()
    {
        var file = DictionaryStore.Serialize([Address]);
        Assert.Contains("@my address => 12 Lake Road\\nDhaka 1212\n", file);

        var back = DictionaryStore.Parse(file);
        Assert.Single(back);
        Assert.Equal(DictionaryKind.Shortcut, back[0].Kind);
        Assert.Equal("my address", back[0].Match);
        Assert.Equal("12 Lake Road\nDhaka 1212", back[0].Written);
    }

    [Fact]
    public void EscapedNewlineBecomesARealOne() =>
        Assert.Equal("Best,\nYousha", DictionaryStore.Parse("@sig => Best,\\nYousha")[0].Written);

    [Fact]
    public void ShortcutExpandsInPlace() =>
        Assert.Equal("Send it to 12 Lake Road\nDhaka 1212 please",
            CorrectionEngine.Apply(CorrectionEngine.Build([Address]), "Send it to my address please").Text);

    [Fact]
    public void DisabledShortcutRoundTripsAndDoesNotFire()
    {
        var back = DictionaryStore.Parse(DictionaryStore.Serialize([Address with { IsEnabled = false }]));
        Assert.Equal(DictionaryKind.Shortcut, back[0].Kind);
        Assert.False(back[0].IsEnabled);
        Assert.Equal("my address", CorrectionEngine.Apply(CorrectionEngine.Build(back), "my address").Text);
    }

    [Fact]
    public void ShortcutTextKeepsAHash_TermsAndFixesStillDropTrailingComments()
    {
        var entries = DictionaryStore.Parse(
            "@team channel => see #general\n" +
            "cloud code => Claude Code # the usual mishearing\n");
        Assert.Equal("see #general", entries[0].Written);
        Assert.Equal("Claude Code", entries[1].Written);
        Assert.Equal("see #general", DictionaryStore.Parse(DictionaryStore.Serialize([entries[0]]))[0].Written);
    }

    [Theory]
    [InlineData("vercell -> Vercel")]
    [InlineData("vercell → Vercel")]
    [InlineData("vercell => Vercel")]
    public void AllThreeArrowsAccepted(string line)
    {
        var e = DictionaryStore.Parse(line)[0];
        Assert.Equal(DictionaryKind.Fix, e.Kind);
        Assert.Equal("vercell", e.Match);
        Assert.Equal("Vercel", e.Written);
    }

    [Theory]
    [InlineData("@ => something")]
    [InlineData("@   => something")]
    [InlineData("@said =>")]
    public void IncompleteShortcutLinesAreSkipped(string line) =>
        Assert.Empty(DictionaryStore.Parse(line));

    [Fact]
    public void AnOldFileStillReadsTheSame()
    {
        // Written by the previous Windows build: terms, fixes, a disabled entry, comments.
        const string old =
            "# UFlow dictionary. One entry per line.\n" +
            "Anthropic\n" +
            "cloud code => Claude Code\n" +
            "!clawed code => Claude Code\n" +
            "vercell -> Vercel # typo\n";
        var e = DictionaryStore.Parse(old);
        Assert.Equal(4, e.Count);
        Assert.All(e, x => Assert.NotEqual(DictionaryKind.Shortcut, x.Kind));
        Assert.False(e[2].IsEnabled);
        Assert.Equal("Vercel", e[3].Written);
    }

    [Fact]
    public void ShortcutsAreNeverBiasTerms()
    {
        var terms = DictionaryStore.BiasTerms([
            new DictionaryEntry(DictionaryKind.Term, "Anthropic"),
            new DictionaryEntry(DictionaryKind.Fix, "cloud code", "Claude Code"),
            new DictionaryEntry(DictionaryKind.Fix, "clawed code", "Claude Code"),
            new DictionaryEntry(DictionaryKind.Term, "Supabase", IsEnabled: false),
            Address,
        ]);
        Assert.Equal(["Anthropic", "Claude Code"], terms);
    }

    [Fact]
    public void LongerFixBeatsAShortcutInsideIt_OnePass()
    {
        var rules = CorrectionEngine.Build([
            new DictionaryEntry(DictionaryKind.Shortcut, "my email", "me@example.com"),
            new DictionaryEntry(DictionaryKind.Fix, "my email list", "My Email List"),
        ]);
        Assert.Equal("send My Email List and me@example.com",
            CorrectionEngine.Apply(rules, "send my email list and my email").Text);
    }
}

using UFlow.Core.Text;
using Xunit;

namespace UFlow.Tests;

/// <summary>
/// Filler, spoken padding and punctuation tidy — the Mac's self-check cases
/// (TranscriptProcessor.swift, CorrectionEngine.selfCheck) carried over verbatim.
/// </summary>
public class TextFilterTests
{
    // Filler removal: fillers go, punctuation and capitals are repaired.
    [Theory]
    [InlineData("So, um, I think", "So I think")]
    [InlineData("The build is, uh, ready", "The build is ready")]
    [InlineData("Um, hello", "Hello")]
    [InlineData("I think, um.", "I think.")]
    [InlineData("Uhhh, ummm, yes", "Yes")]
    [InlineData("Yes. Hmm. Okay", "Yes. Okay")]
    [InlineData("Wait... uh, what?", "Wait... what?")]
    [InlineData("Ah, I see", "I see")]
    [InlineData("Aa, I mean it, aah", "I mean it")]
    [InlineData("Um.", "")]
    public void FillersGo_PunctuationAndCapitalsRepaired(string input, string expected) =>
        Assert.Equal(expected, FillerFilter.Apply(input));

    // Real words that look like fillers survive untouched.
    [Theory]
    [InlineData("uh-huh that's right")]
    [InlineData("The ER doctor, err on it")]
    [InlineData("5 mm and AA batteries")]
    [InlineData("Ahmed said aha")]
    [InlineData("an umbrella, a hum")]
    [InlineData("Hello there. Okay")]
    [InlineData("আমি কালকে যাবো")]
    public void RealWordsThatLookLikeFillersSurvive(string safe) =>
        Assert.Equal(safe, FillerFilter.Apply(safe));

    // Spoken padding: dropped when more follows, never the message itself.
    [Theory]
    [InlineData("কিন্তু ধরো তোমাকে একটা কথা বলতে চাচ্ছি সেটা হচ্ছে যে আচ্ছা শোনো যেটা বলতেছিলাম আমাদের কালকে একটা ইভেন্ট আছে",
                "কিন্তু ধরো আমাদের কালকে একটা ইভেন্ট আছে")]
    [InlineData("তোমাকে একটা কথা বলি সেটা হচ্ছে আচ্ছা শোনো কালকে আমাদের একটা event আছে",
                "কালকে আমাদের একটা event আছে")]
    [InlineData("আমি যেটা বলছিলাম সেটা ভুল ছিল", "আমি যেটা বলছিলাম সেটা ভুল ছিল")]
    [InlineData("সেটা হচ্ছে না আজকে", "সেটা হচ্ছে না আজকে")]
    [InlineData("আচ্ছা শোনো", "আচ্ছা শোনো")]
    [InlineData("The thing is, we need more time.", "We need more time.")]
    [InlineData("Let me tell you something, the build is green.", "The build is green.")]
    public void SpokenPaddingGoesOnlyWhenMoreFollows(string input, string expected) =>
        Assert.Equal(expected, PaddingFilter.Apply(input));

    [Fact]
    public void PaddingSentenceEndMovesToTheTextBeforeIt() =>
        Assert.Equal("Okay, here it is. The build is green now",
            PaddingFilter.Apply("Okay, here it is, the thing is. The build is green now"));

    [Fact]
    public void PunctuationTidy_English() =>
        Assert.Equal("That's okay, plus the punctuation. okay.",
            PunctuationTidy.Apply("That's okay,,, plus the punctuation,. okay."));

    [Fact]
    public void PunctuationTidy_Bangla() =>
        Assert.Equal("আমি যাব, তুমি আসো।", PunctuationTidy.Apply("আমি যাব , তুমি আসো ।"));
}

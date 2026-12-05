using UFlow.Core;
using UFlow.Core.Bangla;
using UFlow.Core.Text;
using Xunit;

namespace UFlow.Tests;

/// <summary>The romanizer, on the examples the Mac's source documents.</summary>
public class BanglaRomanizerTests
{
    [Theory]
    [InlineData("আমরা কালকে যাবো", "amra kalke jabo")]
    [InlineData("মানে আমার নাম ইউশা", "mane amar nam iusha")]
    // The -e / -er suffix keeps the stem's vowel.
    [InlineData("জীবনে", "jibone")]
    [InlineData("শহরে", "shohore")]
    [InlineData("সময়ের", "shomoyer")]
    // Consonant suffixes on a bare stem.
    [InlineData("বলতে", "bolte")]
    [InlineData("করলে", "korle")]
    [InlineData("করবে", "korbe")]
    [InlineData("লোকদের", "lokder")]
    // Word-initial ya-phala is spoken "e"; no digraph across a dropped vowel.
    [InlineData("ব্যবসা", "bebsha")]
    [InlineData("ব্যস্ত", "besto")]
    [InlineData("ব্যবহার", "bebohar")]
    // Joined final consonants keep their vowel.
    [InlineData("শব্দ", "shobdo")]
    // Exceptions and the future without its ো.
    [InlineData("কেন", "keno")]
    [InlineData("ভাল", "bhalo")]
    [InlineData("করব", "korbo")]
    [InlineData("যাব", "jabo")]
    [InlineData("সামনে", "shamne")]
    // স before a virama is a plain s.
    [InlineData("স্কুল", "skul")]
    public void RomanizesLikeTheMac(string bangla, string banglish) =>
        Assert.Equal(banglish, BanglaRomanizer.Apply(bangla));

    [Fact]
    public void EnglishWordsDigitsAndPunctuationPassThrough()
    {
        Assert.Equal("My name is Yusha mane amar nam iusha.",
            BanglaRomanizer.Apply("My name is Yusha মানে আমার নাম ইউশা।"));
        Assert.Equal("ami 25 ta meeting korbo", BanglaRomanizer.Apply("আমি ২৫ টা meeting করবো"));
    }

    [Fact]
    public void TextWithoutBanglaIsReturnedUnchanged()
    {
        const string english = "Hello, world — ready?";
        Assert.Same(english, BanglaRomanizer.Apply(english));
    }

    [Fact]
    public void DecomposedNuktaIsFolded() =>
        Assert.Equal(BanglaRomanizer.Apply("বড়"), BanglaRomanizer.Apply("বড়"));
}

public class WhisperOutputFilterTests
{
    [Theory]
    [InlineData("Thank you.", 0.6f, "")]
    [InlineData("ধন্যবাদ।", 0.3f, "")]
    [InlineData("Thanks for watching!", 0.9f, "")]
    // Whisper sure someone spoke: a real "thank you" still types.
    [InlineData("Thank you.", 0.1f, "Thank you.")]
    // Not exactly a phantom phrase.
    [InlineData("Thank you for the help.", 0.9f, "Thank you for the help.")]
    public void PhantomPhrasesDropOnlyWhenWhisperDoubtedSpeech(string text, float noSpeech, string expected) =>
        Assert.Equal(expected, WhisperOutputFilter.Apply(text, "", noSpeech));

    [Fact]
    public void NonSpeechTagsAndReplacementCharactersGo() =>
        Assert.Equal("আমি যাবো.", WhisperOutputFilter.Apply("[BLANK_AUDIO] আমি (music) যাবো ♪ �."));

    [Fact]
    public void RepetitionLoopsKeepOneCopy()
    {
        Assert.Equal("ami jabo", WhisperOutputFilter.Apply("ami jabo ami jabo ami jabo ami jabo"));
        // Two in a row is speech, not a loop.
        Assert.Equal("na na", WhisperOutputFilter.Apply("na na"));
    }

    [Fact]
    public void PromptEchoIsDropped() =>
        Assert.Equal("", WhisperOutputFilter.Apply("UFlow GitHub Parakeet", "Terms: UFlow GitHub Parakeet, Whisper"));
}

public class LanguageRoutingTests
{
    private static EnglishTranscript En(string text) => LanguageRouter.FromParakeet(text);

    [Fact]
    public void ModesMatchTheMac()
    {
        Assert.False(LanguageMode.English.UsesWhisper());
        Assert.Equal(WhisperModelKind.CodeSwitch, LanguageMode.Banglish.WhisperModel());
        Assert.Equal(WhisperModelKind.CodeSwitch, LanguageMode.Bangla.WhisperModel());
        Assert.Equal(WhisperModelKind.Bangla, LanguageMode.BanglaOnly.WhisperModel());
        Assert.Equal(WhisperModelKind.Bangla, LanguageMode.Auto.WhisperModel());
        Assert.False(LanguageMode.BanglaOnly.UsesEnglishCompanion());
        Assert.True(LanguageMode.Auto.UsesEnglishCompanion());
        Assert.True(LanguageMode.Banglish.Romanizes());
        Assert.Equal("Automatic (English + Bangla)", LanguageMode.Auto.Label());
        Assert.Equal("EN+বাংলা", LanguageMode.Bangla.ShortLabel());
        foreach (var m in LanguageModes.All) Assert.Equal(m, LanguageModes.Parse(m.CliName()));
        Assert.Null(LanguageModes.Parse("klingon"));
    }

    [Fact]
    public void ParakeetOnEnglishIsSureAndOnBanglaIsNot()
    {
        // Parakeet's real outputs on FLEURS en_us / bn_in test clips.
        var english = En("However, due to the slow communication channels, styles in the west could lag behind by 25 to 30 years.");
        var bangla = En("Agjon Shudumatro Ashtar Jokotepare A. Herje Jokon Noton Ki Su Ashe Tohon Keyboard Kirokom Hare.");
        Assert.True(english.Confidence >= LanguageRouter.EnglishConfidence);
        Assert.True(bangla.Confidence < LanguageRouter.ShortEnglishConfidence);
        Assert.Equal(EnglishVerdict.English, LanguageRouter.Judge(LanguageMode.Banglish, english, 0));
        Assert.Equal(EnglishVerdict.Whisper, LanguageRouter.Judge(LanguageMode.Banglish, bangla, 0));
        Assert.Equal(EnglishVerdict.English, LanguageRouter.Judge(LanguageMode.Auto, english, 0));
        Assert.Equal(EnglishVerdict.Whisper, LanguageRouter.Judge(LanguageMode.Auto, bangla, 0));
    }

    [Fact]
    public void SureEnglishWithSignsOfDroppedBanglaGetsAMixedCheck()
    {
        var english = En("I will send the report tomorrow morning okay.");
        Assert.Equal(EnglishVerdict.English, LanguageRouter.Judge(LanguageMode.Bangla, english, 0.1));
        Assert.Equal(EnglishVerdict.CheckMixed, LanguageRouter.Judge(LanguageMode.Bangla, english, 0.8));
        // Automatic has no mixed route: unheard speech means Bangla.
        Assert.Equal(EnglishVerdict.Whisper, LanguageRouter.Judge(LanguageMode.Auto, english, 0.8));
    }

    [Fact]
    public void EnglishSpelledInBanglaScriptIsNotBanglaSpeech()
    {
        // Measured on a FLEURS English clip: Whisper wrote "are kept" as "আর ক্ষেপ্ত".
        var english = En("but old versions are kept online to serve as a scrapbook");
        Assert.True(LanguageRouter.WhisperHeardBangla("but olth versions আর ক্ষেপ্ত online to services grappoc"));
        Assert.False(LanguageRouter.WhisperHeardBangla(LanguageMode.Bangla,
            "but olth versions আর ক্ষেপ্ত online to services grappoc", english));
        // Bangla the English model dropped stays Bangla.
        var dropped = En("I will send the report okay");
        Assert.True(LanguageRouter.WhisperHeardBangla(LanguageMode.Bangla,
            "I will send the report কালকে সকালে okay", dropped));
    }

    [Fact]
    public void TwoNonWordsInASureSentenceGetAMixedCheckButOneNameDoesNot()
    {
        // Bangla Parakeet turned into sound-alike non-words, inside English.
        var mixed = En("Please send me the full quarterly sales report and the budget Kalke Shokale before the big meeting with the client okay.");
        Assert.Equal(EnglishVerdict.CheckMixed, LanguageRouter.Judge(LanguageMode.Bangla, mixed, 0));
        // Shorter, the Bangla pulls the mean under the bar: straight to Whisper.
        var shorter = En("Send the report Kalke Shokale okay.");
        Assert.Equal(EnglishVerdict.Whisper, LanguageRouter.Judge(LanguageMode.Bangla, shorter, 0));
        // A name is a non-word too, but alone it is just English.
        var named = En("The hospital in Sintra followed protocol for infection control.");
        Assert.Equal(EnglishVerdict.English, LanguageRouter.Judge(LanguageMode.Bangla, named, 0));
    }

    [Fact]
    public void ShortEnglishRepliesGoToTheEnglishModelButBanglaLookAlikesDoNot()
    {
        Assert.Equal(EnglishVerdict.English, LanguageRouter.Judge(LanguageMode.Banglish, En("Got it."), 0));
        Assert.False(LanguageRouter.IsShortEnglish("Bolo."));
        Assert.False(LanguageRouter.IsShortEnglish("ki"));
        Assert.Equal(EnglishVerdict.Whisper, LanguageRouter.Judge(LanguageMode.Banglish, En("Bolo."), 0));
    }

    [Fact]
    public void BanglaOnlyAlwaysUsesWhisper() =>
        Assert.Equal(EnglishVerdict.Whisper, LanguageRouter.Judge(LanguageMode.BanglaOnly, En("Hello there, how are you?"), 0));

    [Fact]
    public void WhisperWithoutBanglaScriptMeansEnglishSoTheEnglishModelSpells()
    {
        var english = En("Meet me on Friday afternoon.");
        Assert.Equal("Meet me on Friday afternoon.",
            LanguageRouter.Route(LanguageMode.Banglish, "meet me on fridy afternoune", english));
    }

    [Fact]
    public void MixedSentenceKeepsBanglaAndTakesEnglishSpelling()
    {
        var english = En("I will send the report Kalke Shokale okay.");
        var routed = LanguageRouter.Route(LanguageMode.Bangla, "I will send the riport কালকে সকালে okay", english);
        Assert.Equal("I will send the report কালকে সকালে okay", routed);
    }

    [Fact]
    public void MixedSentencePutsBackADroppedEnglishWord()
    {
        // "আজকে client এর সাথে কথা হয়েছে" came back without "client".
        var english = En("Ajke client er shathe kotha hoyeche.");
        var routed = LanguageRouter.Route(LanguageMode.Bangla, "আজকে এর সাথে কথা হয়েছে", english);
        Assert.Equal("আজকে client এর সাথে কথা হয়েছে", routed);
    }

    [Fact]
    public void AutomaticAndBanglaOnlyKeepWhispersText()
    {
        var english = En("Meeting.");
        Assert.Equal("মিটিং", LanguageRouter.Route(LanguageMode.Auto, "মিটিং", english));
        Assert.Equal("মিটিং", LanguageRouter.Route(LanguageMode.BanglaOnly, "মিটিং", EnglishTranscript.Empty));
    }

    [Fact]
    public void AutomaticShortEnglishSoundsLikeTheBanglaModelsText()
    {
        Assert.True(LanguageRouter.AutoShortEnglishAfterWhisper(En("Got it."), "গট ইট"));
        Assert.False(LanguageRouter.AutoShortEnglishAfterWhisper(En("Got it."), "আমি কালকে যাবো"));
    }

    [Fact]
    public void BanglaWordCount()
    {
        Assert.Equal(2, LanguageRouter.BanglaWordCount("I will send কালকে সকালে okay"));
        Assert.False(LanguageRouter.WhisperHeardBangla("I will send the মিটিং"));
    }

    [Fact]
    public void WordSpansComeFromParakeetTokens()
    {
        var e = LanguageRouter.FromParakeet("Hello world.",
            [" Hel", "lo", " world", "."], [0.5f, 0.7f, 1.2f, 2.4f], [0.2f, 0.2f, 0.4f, 0.1f]);
        Assert.Equal(2, e.Spans.Count);
        Assert.Equal(0.5, e.Spans[0].Start, 3);
        Assert.Equal(0.7, e.Spans[0].End, 3);
        Assert.Equal(1.2, e.Spans[1].End, 3); // the late full stop doesn't stretch "world"
    }

    [Fact]
    public void GarbageDurationsAreIgnored()
    {
        // sherpa-onnx hands back durations like 1e-30 or 1e20, different on each run.
        var e = LanguageRouter.FromParakeet("the aspect ratio",
            [" the", " as", "pect", " ratio"], [0.64f, 1.12f, 1.36f, 3.5f], [1e-30f, 1e20f, 1.9f, float.NaN]);
        Assert.Equal([(0.64, 0.64), (1.12, 1.36), (3.5, 3.5)],
            e.Spans.Select(s => (Math.Round(s.Start, 2), Math.Round(s.End, 2))).ToArray());
    }
}

public class AudioGateTests
{
    private static float[] Tone(double seconds, float amp)
    {
        var a = new float[(int)(seconds * 16000)];
        for (var i = 0; i < a.Length; i++) a[i] = amp * MathF.Sin(i * 0.2f);
        return a;
    }

    [Fact]
    public void SilenceIsNotWorthTranscribing()
    {
        Assert.False(AudioGate.WorthTranscribing(new float[16000]));
        Assert.False(AudioGate.WorthTranscribing(Tone(0.2, 0.1f)));      // too short
        Assert.True(AudioGate.WorthTranscribing(Tone(1.0, 0.1f)));
    }

    [Fact]
    public void TheStartClickIsNotSpeech()
    {
        var a = new float[16000];
        Tone(0.12, 0.3f).CopyTo(a, 0);
        Assert.True(AudioGate.WorthTranscribing(a));
        Assert.False(AudioGate.WorthTranscribing(a, [(0, 16000 / 4)]));
    }

    [Fact]
    public void UnheardSpeechIsSpeechNoWordCovers()
    {
        var a = Tone(3.0, 0.2f);
        Assert.Equal(0, AudioGate.UnheardSpeechSeconds(a, [new WordSpan(0, 3, 6)]), 2);
        // The last word's sound runs on 1.0 s (+0.2 slack) past its last token.
        Assert.InRange(AudioGate.UnheardSpeechSeconds(a, [new WordSpan(0, 1, 2)]), 0.7, 0.9);
        // Speech between two words is the first one running on, up to 0.4 s.
        Assert.InRange(AudioGate.UnheardSpeechSeconds(a, [new WordSpan(0, 0.5, 1), new WordSpan(2.6, 2.6, 1)]), 1.2, 1.4);
    }
}

public class LanguageSettingsTests
{
    [Fact]
    public void LanguageDefaultsToEnglishAndPersistsByName()
    {
        var dir = Directory.CreateTempSubdirectory("uflow-lang").FullName;
        try
        {
            var path = Path.Combine(dir, "settings.json");
            Assert.Equal(LanguageMode.English, Settings.Load(path).Language);
            Assert.True(Settings.Load(path).ChunkBanglaWhileTalking);
            new Settings { Language = LanguageMode.Banglish, ChunkBanglaWhileTalking = false }.Save(path);
            Assert.Contains("\"Banglish\"", File.ReadAllText(path));
            var loaded = Settings.Load(path);
            Assert.Equal(LanguageMode.Banglish, loaded.Language);
            Assert.False(loaded.ChunkBanglaWhileTalking);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void FilesFromBeforeTheLanguageSettingAreEnglish()
    {
        var dir = Directory.CreateTempSubdirectory("uflow-lang").FullName;
        try
        {
            var path = Path.Combine(dir, "settings.json");
            File.WriteAllText(path, "{ \"Sounds\": false }");
            Assert.Equal(LanguageMode.English, Settings.Load(path).Language);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void BanglishIsRomanizedAfterCleanUpAndBeforeTheDictionary()
    {
        var rules = CorrectionEngine.Build([]);
        var context = new TextContext { Romanize = true, FormatForApp = false };
        var result = TextPipeline.Process("আচ্ছা শোনো, আমি কালকে meeting এ যাবো।", rules, context);
        Assert.Equal("ami kalke meeting e jabo.", result.Text);
        var bangla = TextPipeline.Process("আমি কালকে যাবো।", rules, context with { Romanize = false });
        Assert.Equal("আমি কালকে যাবো।", bangla.Text);
    }
}

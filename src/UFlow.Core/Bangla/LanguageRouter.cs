namespace UFlow.Core.Bangla;

/// <summary>Time span of one or more English-model words, in seconds.</summary>
public readonly record struct WordSpan(double Start, double End, int Words);

/// <summary>
/// What the English model (Parakeet) made of a recording, with the stand-in
/// for Apple's per-word confidence that the Mac's routing is tuned on.
/// </summary>
public sealed record EnglishTranscript(string Text, IReadOnlyList<EnglishWord> Words, IReadOnlyList<WordSpan> Spans)
{
    public static readonly EnglishTranscript Empty = new("", [], []);

    /// <summary>Letter-weighted mean word confidence, as the Mac computes Apple's;
    /// null with no words.</summary>
    public double? Confidence
    {
        get
        {
            double sum = 0; var weight = 0;
            foreach (var w in Words)
            {
                var letters = w.Text.Count(c => !char.IsWhiteSpace(c));
                sum += w.Confidence * letters;
                weight += letters;
            }
            return weight == 0 ? null : sum / weight;
        }
    }

    /// <summary>The words that are real English (lower-cased, bare): the Mac's
    /// <c>realEnglishWords</c>.</summary>
    public IReadOnlySet<string> RealEnglish =>
        Words.Where(w => EnglishLexicon.IsRealEnglish(w.Text)).Select(w => EnglishLexicon.Bare(w.Text)).Where(b => b.Length >= 2).ToHashSet();
}

/// <summary>What the English model's transcript says about the language.</summary>
public enum EnglishVerdict
{
    /// <summary>English: type the English model's text, skip Whisper.</summary>
    English,
    /// <summary>The English model is sure, but there are signs of Bangla it
    /// dropped or turned into English: give Whisper a short wait to say.</summary>
    CheckMixed,
    /// <summary>Not English (or not sure): Whisper decides.</summary>
    Whisper,
}

/// <summary>
/// The Mac's routing between the English model and Whisper
/// (<c>SpeechEngine.pick</c> / <c>route</c>), as pure decisions.
///
/// The Mac decides on Apple's per-word confidence. Parakeet reports none, so
/// each word gets a stand-in: <see cref="RealWordConfidence"/> when it is a real
/// English word (<see cref="EnglishLexicon"/>), <see cref="OtherWordConfidence"/>
/// otherwise. On Bangla speech Parakeet writes sound-alike non-words
/// ("Agjon Shudumatro Ashtar Jokotepare"), so the stand-in separates the
/// languages the way Apple's confidence does; the Mac's thresholds are kept.
/// </summary>
public static class LanguageRouter
{
    public const double RealWordConfidence = 0.9;
    public const double OtherWordConfidence = 0.3;

    /// <summary>Mean confidence that marks an utterance as English (Mac: 0.82).</summary>
    public const double EnglishConfidence = 0.82;
    /// <summary>The bar for 1–3 word replies that are all real English words (Mac: 0.70).</summary>
    public const double ShortEnglishConfidence = 0.70;
    /// <summary>A word less sure than this before the last one suggests Bangla
    /// turned into English (Mac: 0.70).</summary>
    public const double DoubtfulWord = 0.70;
    /// <summary>
    /// Doubtful words (before the last) that send a sure-English sentence to
    /// the mixed check. The Mac uses one; with the word-list stand-in every name
    /// and product name is "doubtful" ("Sintra", "Kubernetes"), and on a CPU the
    /// check costs a full Whisper decode, so it takes two — Bangla dropped into
    /// an English sentence is rarely a single word ("kalke shokale").
    /// </summary>
    public const int DoubtfulWordsForMixedCheck = 2;

    /// <summary>This much speech with no English word over it means the English
    /// model dropped something — usually Bangla (Mac: 0.35 s).</summary>
    public const double UnheardSpeech = 0.35;

    /// <summary>Builds the transcript from Parakeet's text and token timings.
    /// Tokens starting with a space begin a new word (SentencePiece).</summary>
    public static EnglishTranscript FromParakeet(string text, IReadOnlyList<string>? tokens = null,
        IReadOnlyList<float>? timestamps = null, IReadOnlyList<float>? durations = null)
    {
        var words = WordsOf(text);
        var spans = new List<WordSpan>();
        if (tokens is not null && timestamps is not null && tokens.Count == timestamps.Count)
        {
            // Durations are ignored: sherpa-onnx's C# binding hands back
            // uninitialised values (1e20, 1e-30, and different ones on each
            // run of the same clip). Timestamps — where each token begins —
            // are sound. A word spans its first to its last token; how far
            // the sound runs on is AudioGate's business. Punctuation tokens
            // come late (the full stop after the pause) and are skipped.
            double? begin = null; double last = 0;
            for (var i = 0; i < tokens.Count; i++)
            {
                var t = timestamps[i];
                if (!float.IsFinite(t) || t < 0) continue;
                var token = tokens[i] ?? "";
                if (token.Trim().Length == 0 || token.Trim().All(char.IsPunctuation)) continue;
                if (token.StartsWith(' ') || begin is null)
                {
                    if (begin is { } b) spans.Add(new WordSpan(b, last, 1));
                    begin = t;
                }
                last = t;
            }
            if (begin is { } final) spans.Add(new WordSpan(final, last, 1));
        }
        return new EnglishTranscript(text.Trim(), words, spans);
    }

    /// <summary>Each word with its stand-in confidence. Numbers count as sure:
    /// Parakeet writes them only for spoken numbers.</summary>
    public static IReadOnlyList<EnglishWord> WordsOf(string text) =>
        WhisperOutputFilter.Words(text ?? "")
            .Select(w => new EnglishWord(w, IsSure(w) ? RealWordConfidence : OtherWordConfidence))
            .ToList();

    /// <remarks>Look-alikes ("to", "he") count as sure here, as Apple's
    /// confidence in them is high on English speech; the Mac excludes them only
    /// from its spell-checker questions (<see cref="IsShortEnglish"/>,
    /// <see cref="EnglishTranscript.RealEnglish"/>), and so does this port.</remarks>
    private static bool IsSure(string word)
    {
        var bare = EnglishLexicon.Bare(word);
        if (bare.Length == 0) return false;
        if (bare.All(c => char.IsDigit(c) || c is '.' or ',' or '%' or ':')) return true;
        return bare.All(c => c is >= 'a' and <= 'z' or '\'') && EnglishLexicon.Contains(bare);
    }

    /// <summary>
    /// The Mac's <c>pick</c> before Whisper has spoken.
    /// </summary>
    /// <param name="unheardSeconds"><see cref="AudioGate.UnheardSpeechSeconds"/> over the English words.</param>
    public static EnglishVerdict Judge(LanguageMode mode, EnglishTranscript english, double unheardSeconds)
    {
        if (!mode.UsesEnglishCompanion() || english.Text.Length == 0) return EnglishVerdict.Whisper;
        var confidence = english.Confidence;
        if (mode == LanguageMode.Auto)
        {
            // The Bangla model writes English speech in Bangla script too, so
            // "Whisper heard Bangla" can't tell the languages apart; the English
            // model's own certainty does.
            if (AutoIsEnglish(english, unheardSeconds)) return EnglishVerdict.English;
            if (confidence >= ShortEnglishConfidence && IsShortEnglish(english.Text)) return EnglishVerdict.English;
            return EnglishVerdict.Whisper;
        }
        if (confidence >= EnglishConfidence)
        {
            // Sure — about the words it understood. Bangla inside an English
            // sentence it drops or turns into English, and the rest keeps the
            // confidence high: only on signs of that does Whisper get a say.
            var doubtful = english.Words.Take(english.Words.Count - 1).Count(w => w.Confidence < DoubtfulWord) >= DoubtfulWordsForMixedCheck
                           || unheardSeconds >= UnheardSpeech;
            return doubtful ? EnglishVerdict.CheckMixed : EnglishVerdict.English;
        }
        if (confidence >= ShortEnglishConfidence && IsShortEnglish(english.Text)) return EnglishVerdict.English;
        return EnglishVerdict.Whisper;
    }

    /// <summary>Automatic mode's English test: mean ≥ 0.70, ≥ 75% of words sure,
    /// and no stretch of speech the English model wrote nothing for.</summary>
    public static bool AutoIsEnglish(EnglishTranscript e, double unheardSeconds)
    {
        if (e.Confidence is not { } mean || e.Text.Length == 0 || e.Words.Count == 0) return false;
        var sure = e.Words.Count(w => w.Confidence >= 0.5) / (double)e.Words.Count;
        return mean >= 0.70 && sure >= 0.75 && unheardSeconds < UnheardSpeech;
    }

    /// <summary>After a <see cref="EnglishVerdict.CheckMixed"/> wait: Whisper heard
    /// Bangla too (two or more Bangla-script words), so the sentence is mixed.</summary>
    public static bool WhisperHeardBangla(string heard) => BanglaWordCount(heard) >= 2;

    /// <summary>
    /// The mixed check's question, asked of the text the mixed route would
    /// type: Bangla words that are only English words Whisper spelled in
    /// Bangla script ("ক্ষেপ্ত" for "kept") get Parakeet's spelling back there,
    /// so they are not Bangla speech. Without Apple's confidence a name can
    /// trigger the check in a plain English sentence; this keeps Whisper's
    /// stray "আর" (for "are") out of it. The Mac counts Whisper's raw words.
    /// </summary>
    public static bool WhisperHeardBangla(LanguageMode mode, string heard, EnglishTranscript english) =>
        WhisperHeardBangla(heard) && BanglaWordCount(Route(mode, heard, english)) >= 2;

    /// <summary>
    /// Automatic mode, after Whisper: short replies are where the English
    /// model's certainty says least. The Bangla model writes English speech as
    /// English sounds in Bangla script ("গ্যারেট"); read back in Latin letters,
    /// that sounds like the English words when the speech was English.
    /// </summary>
    public static bool AutoShortEnglishAfterWhisper(EnglishTranscript english, string heard) =>
        english.Words.Count is > 0 and <= 4
        && (english.Confidence ?? 0) >= 0.45
        && AllRealEnglish(english.Text)
        && EnglishSpelling.Similarity(EnglishSpelling.Key(BanglaRomanizer.Apply(heard)), EnglishSpelling.Key(english.Text)) >= 0.5;

    /// <summary>
    /// The Mac's <c>routeChoice</c>: Whisper's transcript, unless it holds no
    /// Bangla script at all — then the speech was English and the English
    /// model spells English far better. In a mixed sentence the English words
    /// take the English model's spelling one by one. Automatic mode keeps the
    /// Bangla model's text as is (it writes English words in Bangla script by
    /// design; re-spelling would duplicate them).
    /// </summary>
    public static string Route(LanguageMode mode, string heard, EnglishTranscript english)
    {
        if (mode == LanguageMode.Auto || !mode.UsesEnglishCompanion()) return heard;
        if (!BanglaRomanizer.ContainsBangla(heard) && english.Text.Length > 0) return english.Text;
        return EnglishSpelling.Apply(heard, english.Words, english.RealEnglish);
    }

    /// <summary>Words in Bangla script. Two or more means Whisper really heard
    /// Bangla; a single one can be an English word it spelled phonetically.</summary>
    public static int BanglaWordCount(string text) =>
        WhisperOutputFilter.Words(text ?? "").Count(w => w.Any(BanglaRomanizer.IsBangla));

    /// <summary>1–3 words, every one a real English word and none a Bangla look-alike.</summary>
    public static bool IsShortEnglish(string text)
    {
        var words = WhisperOutputFilter.Words(text ?? "").Select(EnglishLexicon.Bare).Where(w => w.Length > 0).ToList();
        return words.Count is >= 1 and <= 3 && words.All(EnglishLexicon.IsRealEnglish);
    }

    /// <summary>Every word a real English word and none a Bangla look-alike.</summary>
    public static bool AllRealEnglish(string text)
    {
        var words = WhisperOutputFilter.Words(text ?? "").Select(EnglishLexicon.Bare).Where(w => w.Length > 0).ToList();
        return words.Count > 0 && words.All(EnglishLexicon.IsRealEnglish);
    }
}

/// <summary>Loudness tests on 16 kHz mono audio (the Mac's silence gate).</summary>
public static class AudioGate
{
    public const int Rate = 16000;

    /// <summary>A 20 ms slice quieter than this RMS is room noise — and
    /// near-silence is exactly where Whisper invents text. About -55 dBFS.</summary>
    public const float SilenceRms = 0.0018f;

    /// <summary>Less audible sound than this is not speech (a quick "হ্যাঁ" is 0.16 s).</summary>
    public const double MinimumAudibleSeconds = 0.06;

    /// <summary>Shorter than this is not sent to Whisper at all (Mac: 0.3 s).</summary>
    public const double MinimumSeconds = 0.3;

    /// <summary>A piece (of a longer recording) quieter than this is skipped (Mac: 0.3 s).</summary>
    public const double MinimumAudiblePieceSeconds = 0.3;

    /// <summary>Louder than this is speech rather than room noise (about -40 dBFS).</summary>
    public const float SpeechRms = 0.01f;

    /// <summary>Seconds louder than room noise, in 20 ms slices, not counting
    /// <paramref name="ignoring"/> (sample ranges of the app's own clicks).</summary>
    public static double AudibleSeconds(ReadOnlySpan<float> samples, IReadOnlyList<(int Start, int End)>? ignoring = null)
    {
        const int window = Rate / 50;
        var loud = 0;
        for (var start = 0; start < samples.Length; start += window)
        {
            var end = Math.Min(start + window, samples.Length);
            if (ignoring is not null && ignoring.Any(r => r.Start < end && start < r.End)) continue;
            if (Rms(samples[start..end]) >= SilenceRms) loud++;
        }
        return loud * (double)window / Rate;
    }

    /// <summary>Whether Whisper should see this recording at all: long enough
    /// and with something audible in it.</summary>
    public static bool WorthTranscribing(ReadOnlySpan<float> samples, IReadOnlyList<(int Start, int End)>? ignoring = null) =>
        samples.Length >= (int)(Rate * MinimumSeconds) && AudibleSeconds(samples, ignoring) >= MinimumAudibleSeconds;

    /// <summary>How far a word's sound runs past its last token's start
    /// (a syllable or two), the last word's, and how early the first starts.</summary>
    private const double WordTailSeconds = 0.4, LastWordTailSeconds = 1.0, LeadInSeconds = 0.3;

    /// <summary>Generous time for one spoken English word.</summary>
    private const double SecondsPerWord = 0.6;

    /// <summary>
    /// Seconds of clearly spoken audio that no English word covers — speech
    /// the English model dropped (usually Bangla). Words get 0.2 s of slack on
    /// both sides; a span far longer than its words take to say also counts.
    /// </summary>
    public static double UnheardSpeechSeconds(ReadOnlySpan<float> samples, IReadOnlyList<WordSpan> spans)
    {
        if (spans.Count == 0 || samples.Length == 0) return 0;
        const int window = Rate / 50;
        const double slack = 0.2;
        var stretched = spans.Sum(s => Math.Max(0, s.End - s.Start - (SecondsPerWord * Math.Max(s.Words, 1) + 0.3)));
        // Parakeet's spans run from a word's first token to its last token's
        // start, so a word's sound runs on past End: up to the next word, at
        // most WordTail; the last word LastWordTail (FLEURS readers trail on
        // ~1 s past the last token; a shorter tail sent clean English to the
        // Bangla model in Automatic mode). Its first token also comes a little
        // after the speech starts. The Mac's Apple spans cover the whole word and need none.
        var covered = new (double From, double To)[spans.Count];
        for (var i = 0; i < spans.Count; i++)
        {
            var s = spans[i];
            var runOn = i + 1 < spans.Count
                ? Math.Max(s.End, Math.Min(s.End + WordTailSeconds, spans[i + 1].Start))
                : s.End + LastWordTailSeconds;
            covered[i] = (s.Start - slack - (i == 0 ? LeadInSeconds : 0), runOn + slack);
        }
        var unheard = 0;
        for (var start = 0; start < samples.Length; start += window)
        {
            var end = Math.Min(start + window, samples.Length);
            if (Rms(samples[start..end]) < SpeechRms) continue;
            var t = (start + window / 2.0) / Rate;
            if (!covered.Any(c => t >= c.From && t <= c.To)) unheard++;
        }
        return unheard * (double)window / Rate + stretched;
    }

    private static float Rms(ReadOnlySpan<float> chunk)
    {
        if (chunk.Length == 0) return 0;
        double sum = 0;
        foreach (var x in chunk) sum += x * x;
        return (float)Math.Sqrt(sum / chunk.Length);
    }
}

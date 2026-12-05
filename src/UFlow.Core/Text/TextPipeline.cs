namespace UFlow.Core.Text;

/// <summary>
/// Everything about the dictation's destination and the user's settings that
/// the text steps need. Defaults are the Mac's defaults.
/// </summary>
public sealed record TextContext
{
    /// <summary>
    /// Settings → Clean-up → "Leave out spoken padding". Mac key
    /// <c>cleanup.dropPadding</c>, default <b>on</b>. When on, fillers and
    /// spoken padding go before anything else.
    /// </summary>
    public bool DropPadding { get; init; } = true;

    /// <summary>
    /// Settings → Clean-up → "Format for the app I'm in". Mac key
    /// <c>cleanup.formatForApp</c>, default <b>on</b>. Off means the app is
    /// treated as <see cref="AppKind.Other"/> and the cursor is not consulted.
    /// </summary>
    public bool FormatForApp { get; init; } = true;

    /// <summary>The app that was in front when the dictation began
    /// (<see cref="AppClassifier.Classify"/>). <see cref="AppKind.Other"/> when unknown,
    /// and for dictations started from UFlow's own window.</summary>
    public AppKind App { get; init; } = AppKind.Other;

    /// <summary>
    /// The few characters just before the insertion point (the Mac reads up to
    /// three), read just before the paste. <c>null</c> = unknown (no text API,
    /// password field, or the origin app is no longer in front), <c>""</c> = at
    /// the very start of the field. Unknown leaves the text exactly as it is.
    /// </summary>
    public string? TextBeforeCursor { get; init; }

    /// <summary>Whether the cursor is known to sit inside a sentence; null when
    /// unknown. Derived from <see cref="TextBeforeCursor"/>, for logging and UI.</summary>
    public bool? InsertingMidSentence => CursorContext.IsMidSentence(TextBeforeCursor);

    /// <summary>
    /// True for a plain dictionary word, asked of the lower-cased first word
    /// when dictating mid-sentence: only an ordinary word loses its capital, so
    /// names, "I" and acronyms keep theirs. The Mac asks the system spell
    /// checker; with none (null) the capital is always kept, while the
    /// missing-space fix still applies.
    /// </summary>
    public Func<string, bool>? IsOrdinaryWord { get; init; }

    /// <summary>English + Banglish mode: Bangla script is romanized
    /// (<see cref="Bangla.BanglaRomanizer"/>) after the clean-up steps, which work
    /// best on Bangla script, and before the dictionary. Off by default.</summary>
    public bool Romanize { get; init; }
}

/// <summary>The outcome of <see cref="TextPipeline.Process(string, CorrectionEngine.Ruleset, TextContext)"/>.</summary>
/// <param name="Text">The finished dictation: what history records. On the Mac,
/// <c>finalText</c>.</param>
/// <param name="TextToType">What to paste: <paramref name="Text"/> fitted to the
/// cursor (lower-cased first word mid-sentence, a leading space if words would
/// touch). Also what "learn from my corrections" should get as <c>dictated</c>.</param>
/// <param name="Corrections">Every dictionary entry (term, fix or shortcut) that fired.</param>
public sealed record TextPipelineResult(
    string Text,
    string TextToType,
    IReadOnlyList<AppliedCorrection> Corrections)
{
    /// <summary>Nothing left to type or record: leave the clipboard and history alone.</summary>
    public bool IsEmpty => string.IsNullOrWhiteSpace(Text);
}

/// <summary>The text half of a dictation, from raw transcript to pasted text.</summary>
public static class TextPipeline
{
    /// <summary>
    /// Runs the Mac's text steps, in the Mac's order (SpeechEngine.finish, then
    /// AppState's session tail):
    /// <list type="number">
    /// <item>If <see cref="TextContext.DropPadding"/>: <see cref="FillerFilter"/>, then
    /// <see cref="PaddingFilter"/>.</item>
    /// <item>(Mac only, not ported: the on-device LLM clean-up.)</item>
    /// <item><see cref="PunctuationTidy"/> — always, and before the dictionary, so it never
    /// rewrites a shortcut's text.</item>
    /// <item>If <see cref="TextContext.Romanize"/>: <see cref="Bangla.BanglaRomanizer"/> (English + Banglish).</item>
    /// <item><see cref="FillerFilter"/> — always (the Mac has no switch for it), so the
    /// dictionary sees the words the user meant.</item>
    /// <item>The dictionary: terms, fixes and voice shortcuts in <b>one</b>
    /// <see cref="CorrectionEngine"/> pass, so the longest entry wins and no entry's output
    /// is re-matched by another.</item>
    /// <item><see cref="TranscriptSanitizer.StripControlCharacters"/> (newlines and tabs kept).</item>
    /// <item>If <see cref="TextContext.FormatForApp"/>: <see cref="AppFormatter.Apply"/> for
    /// <see cref="TextContext.App"/> → <see cref="TextPipelineResult.Text"/>.</item>
    /// <item>If <see cref="TextContext.FormatForApp"/>, the app is not a terminal, and
    /// <see cref="TextContext.TextBeforeCursor"/> is known: <see cref="CursorContext.Fit"/> →
    /// <see cref="TextPipelineResult.TextToType"/>.</item>
    /// </list>
    /// </summary>
    public static TextPipelineResult Process(string raw, CorrectionEngine.Ruleset rules, TextContext context) =>
        Process(raw, text => CorrectionEngine.Apply(rules, text), context);

    /// <summary>As above, using (and hot-reloading) the user's dictionary file.</summary>
    public static TextPipelineResult Process(string raw, DictionaryService dictionary, TextContext context) =>
        Process(raw, dictionary.Correct, context);

    /// <summary>
    /// The full Mac order including the on-device clean-up model: fillers and
    /// padding, then <paramref name="cleanup"/> (the LLM edit, already checked
    /// by CleanupGuard; it returns its input unchanged when it has nothing to
    /// do or runs out of time), then the rest exactly as <see cref="Process(string, DictionaryService, TextContext)"/>.
    /// </summary>
    public static async Task<TextPipelineResult> ProcessAsync(string raw, DictionaryService dictionary, TextContext context,
        Func<string, CancellationToken, Task<string>>? cleanup, CancellationToken ct)
    {
        var text = Pre(raw, context);
        if (cleanup is not null && text.Length > 0)
        {
            try { text = await cleanup(text, ct); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { /* budget: keep text */ }
        }
        return Post(text, dictionary.Correct, context);
    }

    private static string Pre(string? raw, TextContext context)
    {
        var text = raw ?? "";
        if (context.DropPadding && text.Length > 0)
            text = PaddingFilter.Apply(FillerFilter.Apply(text));
        return text;
    }

    private static TextPipelineResult Process(
        string raw,
        Func<string, (string Text, IReadOnlyList<AppliedCorrection> Corrections)> correct,
        TextContext context) => Post(Pre(raw, context), correct, context);

    private static TextPipelineResult Post(
        string text,
        Func<string, (string Text, IReadOnlyList<AppliedCorrection> Corrections)> correct,
        TextContext context)
    {
        // SpeechEngine.finish (after the clean-up model)
        text = PunctuationTidy.Apply(text);
        if (context.Romanize) text = Bangla.BanglaRomanizer.Apply(text);

        // AppState, after the engine hands the transcript over.
        var (corrected, corrections) = correct(FillerFilter.Apply(text));
        var app = context.FormatForApp ? context.App : AppKind.Other;
        var final = AppFormatter.Apply(app, TranscriptSanitizer.StripControlCharacters(corrected));

        var typed = final;
        if (context.FormatForApp && app != AppKind.Terminal && !string.IsNullOrWhiteSpace(final))
            typed = CursorContext.Fit(final, context.TextBeforeCursor, context.IsOrdinaryWord);

        return new TextPipelineResult(final, typed, corrections);
    }
}

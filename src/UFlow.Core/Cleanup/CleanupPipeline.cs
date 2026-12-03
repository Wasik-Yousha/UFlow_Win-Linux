using System.Diagnostics;

namespace UFlow.Core.Cleanup;

/// <summary>
/// A local language model that rewrites one dictation (llama.cpp, or a local
/// server such as Ollama). No runtime ships in UFlow.Core; this is the seam.
/// </summary>
public interface ICleanupModel
{
    /// <summary>
    /// One completion for <paramref name="prompt"/>, which
    /// <see cref="CleanupPipeline"/> renders with
    /// <see cref="CleanupPrompt.ToGemmaPrompt"/> (Gemma 4 chat template, no BOS,
    /// ending with the open model turn). Decode greedily (see
    /// <see cref="CleanupRuntimeDefaults"/>) up to the end of the model's turn.
    /// Return null when there is no usable answer: model not loaded, prompt
    /// too long, reply cut off at the token cap, or <paramref name="ct"/>
    /// cancelled (the pipeline's time budget). Throwing is also tolerated:
    /// the dictation is then typed as transcribed.
    /// </summary>
    Task<string?> CompleteAsync(string prompt, CancellationToken ct);
}

/// <summary>
/// Optional: a runtime that takes chat messages (e.g. Ollama <c>/api/chat</c>,
/// llama-server <c>/v1/chat/completions</c>, as tools/cleanup-eval does) and
/// applies the model's own chat template. When a model implements this, the
/// pipeline calls it instead of <see cref="ICleanupModel.CompleteAsync"/>.
/// </summary>
public interface ICleanupChatModel : ICleanupModel
{
    /// <summary>One chat completion for <see cref="CleanupPrompt.Messages"/>; same contract as
    /// <see cref="ICleanupModel.CompleteAsync"/>.</summary>
    Task<string?> CompleteChatAsync(CleanupPrompt prompt, CancellationToken ct);
}

/// <summary>Settings for one clean-up run.</summary>
public sealed record CleanupOptions
{
    /// <summary>Polish (the Mac default, Settings → Clean-up): the model may also cut
    /// filler, padding and abandoned starts, checked by <see cref="CleanupGuard.Polish"/>.
    /// Off: the conservative pass — only proven slips go.</summary>
    public bool Polish { get; init; } = true;

    /// <summary>False where lists and paragraphs don't belong (code editors, terminals);
    /// the layout pass is then never run.</summary>
    public bool Layout { get; init; } = true;

    /// <summary>Overrides the length-scaled <see cref="CleanupPipeline.Budget"/>
    /// (the Mac uses this for voice notes, where nobody waits).</summary>
    public TimeSpan? Budget { get; init; }

    /// <summary>Passed to <see cref="CleanupPrompt.ToGemmaPrompt"/>: the GGUF template
    /// pre-fills an empty thought (Gemma 4 12B).</summary>
    public bool EmptyThoughtPrefill { get; init; }

    public static CleanupOptions Default { get; } = new();
}

/// <summary>What <see cref="CleanupPipeline.RunAsync"/> did.</summary>
public enum CleanupOutcome
{
    /// <summary>Fewer than <see cref="CleanupPipeline.MinimumWords"/> words: typed as said.</summary>
    TooShort,
    /// <summary>No model available (not downloaded, or skipped by the caller).</summary>
    NoModel,
    /// <summary><see cref="CleanupPipeline.MightNeedCleanup"/> said the text is already clean.</summary>
    NotNeeded,
    /// <summary>The model gave no answer in time (or null): typed as transcribed.</summary>
    NoAnswer,
    /// <summary>The model threw: typed as transcribed (see <see cref="CleanupResult.Error"/>).</summary>
    ModelFailed,
    /// <summary>Pass 1 went through the guard.</summary>
    Cleaned,
    /// <summary>Pass 1 and the layout pass went through the guard.</summary>
    CleanedWithLayout,
}

/// <summary>The text to type, and how it came about (for logs).</summary>
public sealed record CleanupResult(string Text, CleanupOutcome Outcome, Exception? Error = null);

/// <summary>
/// The on-device clean-up step, end to end (the Mac's <c>TextCleaner</c>):
/// the local model suggests a cleaned version of the dictation and
/// <see cref="CleanupGuard"/> decides what survives. Never in the way: no
/// model, a dictation too short or already clean, or a pass that runs past
/// the budget, and the text goes through exactly as transcribed.
/// </summary>
public static class CleanupPipeline
{
    /// <summary>Below this many words there is nothing to clean but punctuation, and a
    /// one- or two-word reply ("ok", "thik ache") is better left as said.</summary>
    public const int MinimumWords = 3;

    /// <summary>Both passes together, scaled with length: min(2 s + 40 ms × words, 6 s).
    /// An answer has to be written word by word, so a fixed limit cut long
    /// dictations off; short replies stay quick. (Per-word cost measured on an
    /// M4 Pro with 12B; slower machines should run smaller models.)</summary>
    public static TimeSpan Budget(int words) =>
        TimeSpan.FromMilliseconds(Math.Min(2000 + 40L * words, 6000));

    /// <summary>
    /// Whether the model could improve <paramref name="text"/> at all. Punctuated,
    /// capitalised English gains nothing from the model but a wait, so it is
    /// typed at once. The model runs when there is something it can fix: Bangla
    /// or unpunctuated text (Whisper writes almost no punctuation), a repeated
    /// word, a correction or restart word, a spoken list or command, or a
    /// dictation long enough to want paragraphs.
    /// </summary>
    public static bool MightNeedCleanup(string text, bool layout = true)
    {
        if (PyText.HasBangla(text)) return true;
        var trimmed = text.Trim();
        if (trimmed.Length == 0 || ".?!।".IndexOf(trimmed[^1]) < 0) return true;
        var words = SwiftText.SplitWhitespace(PyText.Lower(text)).Select(SwiftText.TrimPunctuation).ToArray();
        // A word or phrase said twice in a row: "the the", "I think, I think".
        for (int n = 1; n <= 3; n++)
        {
            if (words.Length < 2 * n) continue;
            for (int i = 0; i <= words.Length - 2 * n; i++)
            {
                if (!words.AsSpan(i, n).SequenceEqual(words.AsSpan(i + n, n))) continue;
                if (n == 1 && RepeatOk.Contains(words[i])) continue;
                return true;
            }
        }
        var joined = " " + string.Join(" ", words) + " ";
        if (Signals.Any(s => joined.Contains(" " + s + " ", StringComparison.Ordinal))) return true;
        // Romanized Bangla written by the Whisper route.
        if (words.Any(BanglishWords.Contains)) return true;
        return layout && CleanupGuard.NeedsLayout(text);
    }

    /// <summary>Words that are fine said twice ("no no", "very very", "bye bye").</summary>
    private static readonly HashSet<string> RepeatOk = new(StringComparer.Ordinal)
        { "no", "very", "so", "na", "bye", "bar", "choto" };

    /// <summary>Words and phrases that mean the model has work to do.</summary>
    private static readonly string[] Signals =
    {
        "no wait", "wait no", "sorry", "i mean", "actually", "scratch that", "no no", "rather", "or rather",
        "let me rephrase", "start over", "never mind", "new line", "new paragraph",
        "first", "firstly", "second", "secondly", "1st", "2nd", "3rd", "number one", "finally",
        "um", "uh", "like like",
    };

    private static readonly HashSet<string> BanglishWords = new(StringComparer.Ordinal)
        { "mane", "acha", "achcha", "na", "ami", "tumi", "ki", "keno", "ar", "kintu", "tarpor", "bhai", "je" };

    /// <summary>
    /// Cleans one dictation. <paramref name="model"/> null means no model is
    /// available (not installed, or the caller skips clean-up under memory
    /// pressure / on battery, as the Mac does): the text is returned as is.
    /// Running out of the time budget, a null reply or a model exception also
    /// return the text unchanged. Cancelling <paramref name="ct"/> throws
    /// <see cref="OperationCanceledException"/>.
    /// </summary>
    public static async Task<CleanupResult> RunAsync(
        string text, ICleanupModel? model, CleanupOptions? options = null, CancellationToken ct = default)
    {
        options ??= CleanupOptions.Default;
        int words = SwiftText.SplitWhitespace(text).Length;
        if (words < MinimumWords) return new(text, CleanupOutcome.TooShort);
        if (model is null) return new(text, CleanupOutcome.NoModel);
        if (!MightNeedCleanup(text, options.Layout)) return new(text, CleanupOutcome.NotNeeded);

        var clock = Stopwatch.StartNew();
        var budget = options.Budget ?? Budget(words);
        var pass1Prompt = options.Polish ? CleanupPrompts.Polish(text) : CleanupPrompts.Pass1(text);
        var (pass1, error) = await AskAsync(model, pass1Prompt, budget, options, ct).ConfigureAwait(false);
        if (pass1 is null)
            return new(text, error is null ? CleanupOutcome.NoAnswer : CleanupOutcome.ModelFailed, error);
        var raw = CleanupPrompts.Pass1Output(pass1);

        string final;
        string? layoutRaw = null;
        if (options.Polish)
        {
            // polish.py: the polish check, or the conservative projection when the
            // model cut too much; then questions, then the English layout pass on
            // the polished words.
            var polished = CleanupGuard.FixQuestions(CleanupGuard.Polish(text, raw) ?? CleanupGuard.Project(text, raw));
            if (options.Layout && CleanupGuard.LayoutRequest(polished, polished) is { } request)
                layoutRaw = await LayoutPassAsync(model, request, budget - clock.Elapsed, options, ct).ConfigureAwait(false);
            final = layoutRaw is null ? polished : CleanupGuard.Finalize(polished, polished, layoutRaw);
        }
        else
        {
            if (options.Layout && CleanupGuard.LayoutRequest(text, raw) is { } request)
                layoutRaw = await LayoutPassAsync(model, request, budget - clock.Elapsed, options, ct).ConfigureAwait(false);
            final = CleanupGuard.Finalize(text, raw, layoutRaw);
        }
        if (final.Trim().Length == 0) return new(text, CleanupOutcome.NoAnswer);
        return new(final, layoutRaw is null ? CleanupOutcome.Cleaned : CleanupOutcome.CleanedWithLayout);
    }

    private static async Task<string?> LayoutPassAsync(
        ICleanupModel model, string request, TimeSpan left, CleanupOptions options, CancellationToken ct)
    {
        if (left <= CleanupRuntimeDefaults.MinimumLayoutTimeLeft) return null;
        var (pass2, _) = await AskAsync(model, CleanupPrompts.Layout(request), left, options, ct).ConfigureAwait(false);
        return pass2 is null ? null : CleanupPrompts.LayoutOutput(pass2);
    }

    /// <summary>One model call within <paramref name="timeout"/>: the reply with Gemma's
    /// markup stripped, or null (no answer in time) with the exception if it threw.</summary>
    private static async Task<(string? Reply, Exception? Error)> AskAsync(
        ICleanupModel model, CleanupPrompt prompt, TimeSpan timeout, CleanupOptions options, CancellationToken ct)
    {
        if (timeout <= TimeSpan.Zero) return (null, null);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try
        {
            var task = model is ICleanupChatModel chat
                ? chat.CompleteChatAsync(prompt, cts.Token)
                : model.CompleteAsync(prompt.ToGemmaPrompt(options.EmptyThoughtPrefill), cts.Token);
            // A runtime that ignores the token still cannot hold the dictation past the budget.
            var reply = await task.WaitAsync(timeout, ct).ConfigureAwait(false);
            return (reply is null ? null : CleanupPrompts.StripModelMarkup(reply), null);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return (null, null);                                    // budget ran out
        }
        catch (TimeoutException)
        {
            return (null, null);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return (null, e);
        }
    }
}

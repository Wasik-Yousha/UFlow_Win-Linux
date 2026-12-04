using System.Diagnostics;
using UFlow.Core.Bangla;

namespace UFlow.Core.Speech;

/// <summary>
/// Runs one recording (or one piece of a long one) through the models its
/// language mode calls for, and routes between them the way the Mac does
/// (<see cref="LanguageRouter"/>): English sentences are typed by Parakeet,
/// anything with Bangla goes to Whisper, and in a mixed sentence the English
/// words keep Parakeet's spelling.
///
/// Differences from the Mac, forced by the platform:
/// <list type="bullet">
/// <item>Parakeet runs first and Whisper only when Parakeet's words say the
/// speech was not plain English. The Mac runs both at once (Apple's model on
/// the Neural Engine, Whisper on the GPU); on a CPU they would slow each other
/// down, and an English sentence would wait for a Whisper decode it never uses.</item>
/// <item>Parakeet has no word confidence; <see cref="LanguageRouter"/> uses an
/// English word list in its place.</item>
/// </list>
/// The output is in the script it was spoken in; Banglish romanization happens
/// later, in the text pipeline, after clean-up.
/// </summary>
public sealed class LanguageTranscriber : IDisposable
{
    private readonly ParakeetEngine _english;
    private readonly Dictionary<WhisperModelKind, WhisperEngine> _whisper = new();

    /// <summary>
    /// How long a sure-English dictation with signs of Bangla waits for
    /// Whisper's opinion before Parakeet's text goes out. The Mac gives Whisper
    /// 2.5 s on a GPU and cancels it after. Here the wait is unbounded by
    /// default: cancelling does not reliably stop whisper.cpp mid-encoder on a
    /// CPU (measured: a decode cancelled at 1 s ran on to completion), so an
    /// abandoned decode would only make the next dictation queue behind it.
    /// <c>UFLOW_MIXED_WAIT_MS</c> sets a cap.
    /// </summary>
    public static TimeSpan MixedCheckWait { get; } =
        int.TryParse(Environment.GetEnvironmentVariable("UFLOW_MIXED_WAIT_MS"), out var ms) && ms >= 0
            ? TimeSpan.FromMilliseconds(ms) : Timeout.InfiniteTimeSpan;

    public LanguageTranscriber(ParakeetEngine english, string whisperDir)
    {
        _english = english;
        foreach (var info in new[] { WhisperModels.Bangla, WhisperModels.CodeSwitch })
            _whisper[info.Kind] = new WhisperEngine(info, whisperDir);
    }

    /// <summary>Where the Whisper models live: &lt;data&gt;/models/whisper.</summary>
    public static string ModelDir(AppPaths paths) => Path.Combine(paths.ModelsRoot, "whisper");

    public WhisperEngine Engine(WhisperModelKind kind) => _whisper[kind];

    public WhisperEngine? EngineFor(LanguageMode mode) => mode.WhisperModel() is { } k ? _whisper[k] : null;

    /// <summary>The mode's model is downloaded (English needs none of these).</summary>
    public bool IsInstalled(LanguageMode mode) => EngineFor(mode)?.ModelOnDisk() ?? true;

    /// <summary>~600 MB back now rather than after the idle delay — unless the
    /// new mode runs the same model (English + Bangla ↔ English + Banglish).</summary>
    public void ModeChanged(LanguageMode old, LanguageMode now)
    {
        if (EngineFor(old) is { } before && before != EngineFor(now)) before.Unload();
    }

    /// <summary>Key-down: load what this mode needs while the user talks.</summary>
    public void Preload(LanguageMode mode)
    {
        EngineFor(mode)?.Preload();
    }

    /// <summary>Downloads and loads everything the mode needs.</summary>
    public async Task EnsureReadyAsync(LanguageMode mode, CancellationToken ct)
    {
        if (mode.UsesEnglishCompanion() || mode == LanguageMode.English) await _english.EnsureReadyAsync(ct);
        if (EngineFor(mode) is { } w) await w.EnsureReadyAsync(ct);
    }

    /// <summary>The text and how each piece was routed (for logs and the CLI).</summary>
    public sealed record Result(string Text, IReadOnlyList<string> Trace);

    /// <summary>
    /// Transcribes a recording in <paramref name="mode"/>. Audio longer than
    /// <see cref="WhisperModels.MaxPiece"/> is cut at pauses first (the
    /// fine-tunes loop past ~30 s), and each piece is routed on its own.
    /// </summary>
    /// <param name="ignoring">Sample ranges of the app's own clicks: not speech
    /// for the silence gate (the audio itself is untouched).</param>
    public async Task<Result> TranscribeAsync(float[] samples, LanguageMode mode,
        IReadOnlyList<(int Start, int End)>? ignoring, CancellationToken ct)
    {
        var trace = new List<string>();
        if (mode == LanguageMode.English)
        {
            await _english.EnsureReadyAsync(ct);
            return new Result(await _english.DecodeAsync(samples, ct), ["english"]);
        }
        var pieces = samples.Length > WhisperModels.MaxPiece.TotalSeconds * AudioGate.Rate
            ? PauseCutter.Split(samples, WhisperModels.MaxPiece)
            : [(0, samples.Length)];
        var parts = new List<string>();
        foreach (var (start, end) in pieces)
        {
            ct.ThrowIfCancellationRequested();
            var slice = samples[start..end];
            if (pieces.Count > 1 && AudioGate.AudibleSeconds(slice) < AudioGate.MinimumAudiblePieceSeconds) continue;
            var (text, how) = await RoutePieceAsync(slice, mode, pieces.Count == 1 ? ignoring : null, ct);
            trace.Add(how);
            if (!string.IsNullOrWhiteSpace(text)) parts.Add(text.Trim());
        }
        return new Result(string.Join(' ', parts), trace);
    }

    private async Task<(string Text, string How)> RoutePieceAsync(float[] piece, LanguageMode mode,
        IReadOnlyList<(int Start, int End)>? ignoring, CancellationToken ct)
    {
        var whisper = EngineFor(mode)!;
        // Load the Bangla model while Parakeet decodes, so a Bangla sentence
        // doesn't then wait for the load too.
        whisper.Preload();
        var english = EnglishTranscript.Empty;
        if (mode.UsesEnglishCompanion())
        {
            try
            {
                await _english.EnsureReadyAsync(ct);
                english = await _english.DecodeDetailedAsync(piece, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Optional: without it Whisper writes everything, as on the Mac.
                Log.Warn("bangla", $"English companion unavailable: {ex.GetType().Name}");
            }
        }
        var unheard = AudioGate.UnheardSpeechSeconds(piece, english.Spans);
#if DEBUG
        // The Mac's UFLOW_TRACE: what routing saw, on stderr (never in the log).
        if (Environment.GetEnvironmentVariable("UFLOW_TRACE") is not null)
            Console.Error.WriteLine($"SPANS\t{english.Words.Count} words\t" + string.Join(" ",
                english.Spans.Select(sp => $"{sp.Start:F2}-{sp.End:F2}")));
#endif
        var verdict = LanguageRouter.Judge(mode, english, unheard);
        // Logs record events, never dictated words (Log's contract): the
        // doubtful word goes only into the trace the CLI prints.
        var conf = (english.Confidence is { } c ? c.ToString("F2") : "-") + $" unheard={unheard:F2}";
        var traced = conf + (english.Words.Take(english.Words.Count - 1)
            .FirstOrDefault(w => w.Confidence < LanguageRouter.DoubtfulWord) is { Text: { } d } ? $" doubtful={d}" : "");
        if (verdict == EnglishVerdict.English)
        {
            Log.Info("bangla", $"routed to English (stand-in confidence {conf}, unheard {unheard:F2} s)");
            return (english.Text, $"english conf={traced}");
        }

        // The silence gate guards Whisper only (as on the Mac): near-silence is
        // exactly where it invents text ("Thank you", or words from the click).
        if (!AudioGate.WorthTranscribing(piece, ignoring))
        {
            Log.Info("bangla", "too short or silent for Whisper");
            var nothing = LanguageRouter.Route(mode, "", english);
            return (nothing, $"silent→{(nothing.Length > 0 ? "english" : "nothing")} conf={traced}");
        }

        using var decode = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var whisperTask = whisper.TranscribeAsync(piece, decode.Token);
        if (verdict == EnglishVerdict.CheckMixed)
        {
            var finished = await Task.WhenAny(whisperTask, Task.Delay(MixedCheckWait, ct));
            if (finished == whisperTask && whisperTask.IsCompletedSuccessfully
                && LanguageRouter.WhisperHeardBangla(mode, whisperTask.Result.Text, english))
            {
                Log.Info("bangla", $"English sure ({conf}) but Whisper heard Bangla too — mixed sentence");
                return (LanguageRouter.Route(mode, whisperTask.Result.Text, english), $"mixed conf={traced} heard=[{whisperTask.Result.Text}]");
            }
            // Stop a decode that ran over, or the next dictation queues behind it.
            decode.Cancel();
            try { await whisperTask; } catch { }
            Log.Info("bangla", $"routed to English after the mixed check ({conf})");
            return (english.Text, $"english(checked) conf={traced}");
        }

        var heard = (await whisperTask).Text;
        if (mode == LanguageMode.Auto && LanguageRouter.AutoShortEnglishAfterWhisper(english, heard))
        {
            Log.Info("bangla", "Auto: short English (sounds like the Bangla model's text)");
            return (english.Text, $"english(short) conf={traced}");
        }
        Log.Info("bangla", $"routed to Whisper ({mode}, English stand-in confidence {conf}, {english.Words.Count} words)");
        return (LanguageRouter.Route(mode, heard, english), $"whisper conf={traced}");
    }

    public void Dispose()
    {
        foreach (var w in _whisper.Values) w.Dispose();
    }
}

using System.Runtime.InteropServices;
using SherpaOnnx;
using UFlow.Core;

namespace UFlow.Core.Speech;

public enum EngineState
{
    /// <summary>Model not on disk yet; first dictation will trigger download.</summary>
    AwaitingDownload,
    Downloading,
    Initializing,
    /// <summary>Recognizer resident; decode requests are served immediately.</summary>
    Ready,
    Failed,
}

/// <summary>
/// Parakeet TDT 0.6B v2 (int8 ONNX) via sherpa-onnx .NET bindings.
/// English-only. Batch decode: the full utterance is decoded after stop —
/// matching UFlow's UX where text lands when you finish speaking.
///
/// The model pages in lazily: nothing is loaded until the first dictation
/// (contract bar: ≤100 MB idle RAM before first use).
/// </summary>
public sealed class ParakeetEngine : IDisposable
{
    private readonly string _modelDir;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private OfflineRecognizer? _recognizer;

    public EngineState State { get; private set; } = EngineState.AwaitingDownload;
    public string? FailureReason { get; private set; }

    public event Action<EngineState>? StateChanged;

    public FirstRunModelDownloader? ActiveDownloader { get; private set; }

    public ParakeetEngine(string modelDir)
    {
        _modelDir = modelDir;
        // State stays AwaitingDownload until the first dictation triggers
        // EnsureReadyAsync — nothing loads at startup (idle-RAM bar).
    }

    private void SetState(EngineState state)
    {
        if (State == state) return;
        State = state;
        Log.Info("engine", $"state={state}");
        try { StateChanged?.Invoke(state); } catch { }
    }

    /// <summary>True when the artifacts are on disk and verified.</summary>
    public bool ModelOnDisk() => ModelManifest.IsComplete(_modelDir);

    /// <summary>
    /// Ensures the engine is usable: downloads the model if needed, then loads
    /// it. Concurrent callers queue on a gate; repeated calls are cheap no-ops.
    /// </summary>
    public async Task EnsureReadyAsync(CancellationToken ct, IProgress<ModelDownloadProgress>? progress = null)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (State == EngineState.Ready) return;

            FailureReason = null;

            if (!ModelManifest.IsComplete(_modelDir))
            {
                SetState(EngineState.Downloading);
                var downloader = new FirstRunModelDownloader(_modelDir);
                ActiveDownloader = downloader;
                if (progress is not null)
                    downloader.Progress += p => progress.Report(p);
                try
                {
                    await downloader.EnsureModelAsync(ct);
                }
                finally
                {
                    ActiveDownloader = null;
                }
            }

            SetState(EngineState.Initializing);
            var encoder = ModelManifest.PathFor(_modelDir, ModelManifest.EncoderFileName);
            var decoder = ModelManifest.PathFor(_modelDir, ModelManifest.DecoderFileName);
            var joiner = ModelManifest.PathFor(_modelDir, ModelManifest.JoinerFileName);
            var tokens = ModelManifest.PathFor(_modelDir, ModelManifest.TokensFileName);

            await Task.Run(() =>
            {
                NativeSearchPath.EnsureExtractedNativesResolvable();

                var config = new OfflineRecognizerConfig();
                config.ModelConfig = new OfflineModelConfig();
                config.ModelConfig.Transducer = new OfflineTransducerModelConfig
                {
                    Encoder = encoder,
                    Decoder = decoder,
                    Joiner = joiner,
                };
                config.ModelConfig.Tokens = tokens;
                config.ModelConfig.NumThreads = int.TryParse(Environment.GetEnvironmentVariable("UFLOW_THREADS"), out var nt) && nt > 0
                    ? nt
                    : Math.Clamp(Environment.ProcessorCount / 2, 1, 4); // measured: more threads are slower on a 20-core i7
                config.ModelConfig.Debug = 0;
                config.ModelConfig.Provider = "cpu";

                // Throws on corrupt/missing files; surfaced as Failed + reason.
                _recognizer = new OfflineRecognizer(config);
            }, ct);

            SetState(EngineState.Ready);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            FailureReason = $"{ex.GetType().Name}: {ex.Message}";
            SetState(EngineState.Failed);
            Log.Error("engine", $"init failed: {FailureReason}");
            throw;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Decodes one full utterance (16 kHz mono float). Callers must have
    /// awaited EnsureReadyAsync at least once.
    /// </summary>
    public async Task<string> DecodeAsync(float[] samples16kMono, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var recognizer = _recognizer
                ?? throw new InvalidOperationException("Decode requested before initialization");
            return await Task.Run(() =>
            {
                using var stream = recognizer.CreateStream();
                stream.AcceptWaveform(16000, samples16kMono);
                recognizer.Decode(stream);
                return (stream.Result.Text ?? string.Empty).Trim();
            }, ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// As <see cref="DecodeAsync"/>, with the token timings the Bangla modes'
    /// routing reads (which stretches of speech Parakeet wrote nothing for).
    /// </summary>
    public async Task<UFlow.Core.Bangla.EnglishTranscript> DecodeDetailedAsync(float[] samples16kMono, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var recognizer = _recognizer
                ?? throw new InvalidOperationException("Decode requested before initialization");
            return await Task.Run(() =>
            {
                using var stream = recognizer.CreateStream();
                stream.AcceptWaveform(16000, samples16kMono);
                recognizer.Decode(stream);
                var r = stream.Result;
                return UFlow.Core.Bangla.LanguageRouter.FromParakeet((r.Text ?? "").Trim(), r.Tokens, r.Timestamps, r.Durations);
            }, ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Clears failure so the next EnsureReadyAsync retries from scratch.</summary>
    public void ResetFailure()
    {
        if (State != EngineState.Failed) return;
        _recognizer?.Dispose();
        _recognizer = null;
        SetState(ModelOnDisk() ? EngineState.Initializing : EngineState.AwaitingDownload);
        Log.Info("engine", "failure reset; will retry on next use");
    }

    public void Dispose()
    {
        _recognizer?.Dispose();
        _recognizer = null;
        _gate.Dispose();
    }
}

using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using UFlow.Core.Audio;
using UFlow.Core.Bangla;
using Whisper.net;
using Whisper.net.LibraryLoader;

namespace UFlow.Core.Speech;

/// <summary>
/// On-device Whisper for the Bangla modes: the Mac's <c>WhisperEngine</c> on
/// Whisper.net (whisper.cpp, CPU). Not streaming: a recording (or a piece of a
/// long one) is transcribed once.
///
/// Decode settings are the Mac's, measured there: language forced to Bengali;
/// no timestamps (these fine-tunes never trained timestamp tokens); no initial
/// prompt; suppress_nst off; no temperature retries; logprob threshold -1.25;
/// beam 3 on the code-switch model, greedy on the Bangla one. Invented text is
/// handled by the silence gate (<see cref="AudioGate"/>), and
/// <see cref="WhisperOutputFilter"/> (loops, tags, phantom "Thank you").
///
/// The model (~600 MB resident) loads lazily — on the first Bangla dictation,
/// or at key-down via <see cref="Preload"/> — and is freed after an idle spell
/// or at once when the user switches away from the mode.
/// </summary>
public sealed class WhisperEngine : IDisposable
{
    private readonly string _dir;
    private readonly SemaphoreSlim _gate = new(1, 1);   // load/unload/decode, one at a time
    private readonly SemaphoreSlim _install = new(1, 1);
    private WhisperFactory? _factory;
    private WhisperProcessor? _processor;

    /// <summary>
    /// The Mac's slow-machine rule: a beam-search model (the code-switch one)
    /// drops to greedy for good once two real dictations in a row decode
    /// slower than 0.3× their length. Greedy is ~25% faster on this CPU; the
    /// Mac measured code-mixed WER unchanged and pure Bangla ~0.7 points worse.
    /// <c>UFLOW_WHISPER_GREEDY=1</c> starts greedy.
    /// </summary>
    private bool _greedy = Environment.GetEnvironmentVariable("UFLOW_WHISPER_GREEDY") == "1";
    private int _slowDecodes;
    private const double SlowRealTimeFactor = 0.3;

    /// <summary>Decoding greedily (beam search dropped on a slow machine).</summary>
    public bool Greedy => _greedy || Model.BeamSize <= 1;
    private Timer? _idleTimer;

    public WhisperEngine(WhisperModelInfo model, string modelDir)
    {
        Model = model;
        _dir = modelDir;
    }

    public WhisperModelInfo Model { get; }

    public string ModelPath => Path.Combine(_dir, Model.FileName);
    private string PartPath => ModelPath + ".part";

    public EngineState State { get; private set; } = EngineState.AwaitingDownload;
    public string? FailureReason { get; private set; }
    public event Action<EngineState>? StateChanged;

    /// <summary>Download progress while <see cref="EnsureReadyAsync"/> fetches the model.</summary>
    public event Action<ModelDownloadProgress>? DownloadProgress;

    /// <summary>Last reported download progress, for surfaces that open mid-download.</summary>
    public ModelDownloadProgress? LastProgress { get; private set; }

    /// <summary>
    /// Threads per decode. Measured on a 14-core/20-thread i7-12700H: see the
    /// commit notes; <c>UFLOW_WHISPER_THREADS</c> overrides.
    /// </summary>
    public static int Threads { get; } =
        int.TryParse(Environment.GetEnvironmentVariable("UFLOW_WHISPER_THREADS"), out var t) && t > 0
            ? t
            : Math.Clamp(Environment.ProcessorCount / 2, 2, 10);

    /// <summary>
    /// Encode only as much of Whisper's 30 s window as the audio fills (plus
    /// ~1.3 s), instead of 30 s of padding: on a CPU the encoder is most of a
    /// short dictation's decode. <c>UFLOW_WHISPER_AUDIO_CTX=0</c> turns it off.
    /// </summary>
    public static bool TrimAudioContext { get; } = Environment.GetEnvironmentVariable("UFLOW_WHISPER_AUDIO_CTX") != "0";

    /// <summary>Encoder positions for <paramref name="samples"/> of 16 kHz audio
    /// (50 per second; 1500 = the full 30 s window).</summary>
    public static int AudioContextFor(int samples) =>
        Math.Min(1500, (int)Math.Ceiling(samples / 16000.0 * 50) + 64);

    /// <summary>Freed after this long unused; sooner on small-memory machines (the Mac's rule).</summary>
    private static readonly TimeSpan IdleUnload =
        GC.GetGCMemoryInfo().TotalAvailableMemoryBytes < 15L * 1024 * 1024 * 1024
            ? TimeSpan.FromSeconds(90)
            : TimeSpan.FromMinutes(5);

    /// <summary>Installed: on disk at the expected size (verified by SHA-256 when downloaded).</summary>
    public bool ModelOnDisk()
    {
        try { return new FileInfo(ModelPath) is { Exists: true } f && f.Length == Model.Bytes; }
        catch { return false; }
    }

    /// <summary>Loaded and able to decode right now.</summary>
    public bool IsLoaded => _processor is not null;

    private void SetState(EngineState state)
    {
        if (State == state) return;
        State = state;
        Log.Info("whisper", $"{Model.Kind}: state={state}");
        try { StateChanged?.Invoke(state); } catch { }
    }

    /// <summary>
    /// Downloads (once, resumable) and verifies the model, then loads it.
    /// Concurrent callers share the work; repeated calls are cheap.
    /// </summary>
    public async Task EnsureReadyAsync(CancellationToken ct)
    {
        await InstallAsync(ct);
        await _gate.WaitAsync(ct);
        try { LoadLocked(); }
        finally { _gate.Release(); }
        ScheduleIdleUnload();
    }

    /// <summary>Downloads and verifies the model without loading it (Settings' "Download").</summary>
    public async Task InstallAsync(CancellationToken ct)
    {
        if (ModelOnDisk()) { if (State is EngineState.AwaitingDownload or EngineState.Downloading) SetState(EngineState.Initializing); return; }
        await _install.WaitAsync(ct);
        try
        {
            if (ModelOnDisk()) return;
            FailureReason = null;
            SetState(EngineState.Downloading);
            await WhisperModelDownload.RunAsync(Model, PartPath, ModelPath, p =>
            {
                LastProgress = p;
                try { DownloadProgress?.Invoke(p); } catch { }
            }, ct);
            SetState(EngineState.Initializing);
        }
        catch (OperationCanceledException)
        {
            SetState(EngineState.AwaitingDownload);
            throw;
        }
        catch (Exception ex)
        {
            FailureReason = ex.Message;
            SetState(EngineState.Failed);
            Log.Error("whisper", $"{Model.Kind}: install failed: {ex.GetType().Name}: {ex.Message}");
            throw;
        }
        finally { _install.Release(); }
    }

    /// <summary>Loads while the user is still speaking, so the release doesn't
    /// wait on it. Cheap no-op when loaded; nothing happens before install.</summary>
    public void Preload()
    {
        if (!ModelOnDisk()) return;
        _ = Task.Run(async () =>
        {
            try
            {
                await _gate.WaitAsync();
                try { LoadLocked(); }
                finally { _gate.Release(); }
                ScheduleIdleUnload();
            }
            catch (Exception ex) { Log.Warn("whisper", $"{Model.Kind}: preload failed: {ex.GetType().Name}"); }
        });
    }

    private void LoadLocked()
    {
        _idleTimer?.Dispose();
        _idleTimer = null;
        if (_processor is not null) return;
        if (!ModelOnDisk()) throw new FileNotFoundException("Bangla model is not downloaded.", ModelPath);
        var sw = Stopwatch.StartNew();
        try
        {
            WhisperNatives.Configure();
            _factory = WhisperFactory.FromPath(ModelPath, new WhisperFactoryOptions { UseGpu = false });
            _processor = BuildProcessor(_factory);
            SetState(EngineState.Ready);
            Log.Info("whisper", $"{Model.Kind}: loaded in {sw.ElapsedMilliseconds} ms ({Threads} threads, {WhisperFactory.GetRuntimeInfo()?.Split('\n')[0].Trim()})");
        }
        catch (Exception ex)
        {
            _processor?.Dispose(); _processor = null;
            _factory?.Dispose(); _factory = null;
            Log.Error("whisper", $"{Model.Kind}: load failed: {ex.GetType().Name}: {ex.Message}");
            if (IsMissingNative(ex))
            {
                // whisper.cpp itself couldn't load: say what the machine lacks
                // instead of Whisper.net's bare "Native Library not found".
                FailureReason = OperatingSystem.IsWindows()
                    ? "Bangla needs the Microsoft Visual C++ 2015–2022 Redistributable (x64). Install it from aka.ms/vs/17/release/vc_redist.x64.exe, then try again."
                    : "Bangla needs a newer Linux (glibc 2.34 and libgomp1, as in Ubuntu 22.04 or later). English dictation is unaffected.";
                SetState(EngineState.Failed);
                throw new FeatureUnavailableException(FailureReason, ex);
            }
            FailureReason = $"{ex.GetType().Name}: {ex.Message}";
            SetState(EngineState.Failed);
            throw;
        }
    }

    private static bool IsMissingNative(Exception ex) =>
        ex is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException
        || ex.Message.Contains("Native Library", StringComparison.OrdinalIgnoreCase)
        || (ex.InnerException is { } inner && IsMissingNative(inner));

    private WhisperProcessor BuildProcessor(WhisperFactory factory)
    {
        var builder = factory.CreateBuilder()
            .WithLanguage("bn")
            .WithThreads(Threads)
            .WithNoContext()
            .WithTemperature(0)
            .WithTemperatureInc(0)          // no retries: never more accurate, much slower worst case
            .WithLogProbThreshold(-1.25f);  // with no-speech, drops silent segments
        builder = !Greedy
            ? builder.WithBeamSearchSamplingStrategy(s => ((BeamSearchSamplingStrategyBuilder)s).WithBeamSize(Model.BeamSize))
            : builder.WithGreedySamplingStrategy(s => ((GreedySamplingStrategyBuilder)s).WithBestOf(1));
        var processor = builder.Build();
        DisableTimestamps(processor);
        return processor;
    }

    /// <summary>
    /// whisper.cpp's <c>no_timestamps</c>: these fine-tunes never trained
    /// timestamp tokens, and the Mac sets it. Whisper.net 1.9.1 has no builder
    /// option for it, so it is set on the processor's native parameter block.
    /// </summary>
    private static void DisableTimestamps(WhisperProcessor processor)
    {
        if (!SetParam(processor, "NoTimestamps", (byte)1))
            Log.Warn("whisper", "no_timestamps not settable on this Whisper.net; decoding with timestamps");
    }

    /// <summary>Sets one field of the processor's native whisper_full_params
    /// (Whisper.net 1.9.1 builds them once, in the processor's constructor).</summary>
    private static bool SetParam(WhisperProcessor processor, string name, object value)
    {
        try
        {
            var field = typeof(WhisperProcessor).GetField("whisperParams", BindingFlags.Instance | BindingFlags.NonPublic);
            var boxed = field?.GetValue(processor);
            var flag = boxed?.GetType().GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (field is null || boxed is null || flag is null) return false;
            flag.SetValue(boxed, value);
            field.SetValue(processor, boxed);
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn("whisper", $"param {name}: {ex.GetType().Name}");
            return false;
        }
    }

    /// <summary>Raw output of one decode, before filtering (for the CLI and tests).</summary>
    public sealed record Decoded(string Text, string Raw, float NoSpeech, long Milliseconds);

    /// <summary>
    /// Transcribes 16 kHz mono samples (at most ~30 s; callers cut longer audio
    /// at pauses). Returns Whisper's text in Bangla script (and English letters,
    /// on the code-switch model), filtered; romanizing is the caller's job.
    /// Cancelling stops the decode inside whisper.cpp.
    /// </summary>
    public async Task<Decoded> TranscribeAsync(float[] samples, CancellationToken ct)
    {
        await EnsureReadyAsync(ct);
        await _gate.WaitAsync(ct);
        try
        {
            LoadLocked();
            var processor = _processor!;
            if (TrimAudioContext) SetParam(processor, "AudioContextSize", AudioContextFor(samples.Length));
            var sw = Stopwatch.StartNew();
            var text = new System.Text.StringBuilder();
            float noSpeech = 0;
            await foreach (var segment in processor.ProcessAsync(samples, ct).WithCancellation(ct))
            {
                text.Append(segment.Text);
                noSpeech = Math.Max(noSpeech, segment.NoSpeechProbability);
            }
            ct.ThrowIfCancellationRequested();
            var raw = text.ToString().Trim();
            var ms = sw.ElapsedMilliseconds;
            Log.Info("whisper", $"{Model.Kind}: decode {ms} ms for {samples.Length / 16} ms of audio{(Greedy ? " (greedy)" : "")}");
            // Clips under 3 s are dominated by the fixed encoder pass; only
            // longer ones say anything about this machine's speed.
            var audioMs = samples.Length / 16;
            if (!Greedy && audioMs >= 3000)
            {
                _slowDecodes = ms > audioMs * SlowRealTimeFactor ? _slowDecodes + 1 : 0;
                if (_slowDecodes >= 2)
                {
                    _greedy = true;
                    Log.Info("whisper", $"{Model.Kind}: slow on this machine — switching to greedy decoding");
                    await _processor!.DisposeAsync();
                    _processor = BuildProcessor(_factory!);
                }
            }
            return new Decoded(WhisperOutputFilter.Apply(raw, "", noSpeech), raw, noSpeech, ms);
        }
        finally
        {
            _gate.Release();
            ScheduleIdleUnload();
        }
    }

    private void ScheduleIdleUnload()
    {
        var timer = new Timer(_ => Unload("idle"), null, IdleUnload, Timeout.InfiniteTimeSpan);
        Interlocked.Exchange(ref _idleTimer, timer)?.Dispose();
    }

    /// <summary>Frees the model now (mode switch) instead of after the idle delay.</summary>
    public void Unload(string why = "mode switch")
    {
        _ = Task.Run(async () =>
        {
            await _gate.WaitAsync();
            try
            {
                if (_processor is null) return;
                // A cancelled decode can still be finishing inside whisper.cpp.
                await _processor.DisposeAsync(); _processor = null;
                _factory?.Dispose(); _factory = null;
                if (State == EngineState.Ready) SetState(EngineState.Initializing);
                Log.Info("whisper", $"{Model.Kind}: unloaded ({why})");
            }
            catch (Exception ex) { Log.Warn("whisper", $"unload: {ex.GetType().Name}"); }
            finally { _gate.Release(); }
        });
    }

    /// <summary>Clears a failed state so the next use retries from scratch.</summary>
    public void ResetFailure()
    {
        if (State != EngineState.Failed) return;
        SetState(ModelOnDisk() ? EngineState.Initializing : EngineState.AwaitingDownload);
    }

    public void Dispose()
    {
        _idleTimer?.Dispose();
        try
        {
            // Waits for a cancelled decode still inside whisper.cpp to notice
            // the abort; disposing under it would crash the process on exit.
            _processor?.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(10));
            _factory?.Dispose();
        }
        catch (Exception ex) { Log.Warn("whisper", $"dispose: {ex.GetType().Name}"); }
        _processor = null;
        _factory = null;
    }

    /// <summary>SHA-256 of a file, lower-case hex.</summary>
    public static string Sha256Of(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }
}

/// <summary>
/// Where Whisper.net finds whisper.cpp. In a single-file publish the natives
/// are bundled and self-extract (with the app's other native libraries) to a
/// temp directory that Whisper.net's own search doesn't look in; the host
/// lists it in NATIVE_DLL_SEARCH_DIRECTORIES, so point Whisper.net there.
/// </summary>
internal static class WhisperNatives
{
    private static bool _done;

    public static void Configure()
    {
        if (_done) return;
        _done = true;
        try
        {
            RuntimeOptions.RuntimeLibraryOrder = [RuntimeLibrary.Cpu, RuntimeLibrary.CpuNoAvx];
            var rid = (OperatingSystem.IsWindows() ? "win-" : OperatingSystem.IsMacOS() ? "macos-" : "linux-")
                      + System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();
            var lib = OperatingSystem.IsWindows() ? "whisper.dll" : OperatingSystem.IsMacOS() ? "libwhisper.dylib" : "libwhisper.so";
            var candidates = (AppContext.GetData("NATIVE_DLL_SEARCH_DIRECTORIES") as string ?? "")
                .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
                .Append(AppContext.BaseDirectory);
            foreach (var dir in candidates)
            {
                if (!File.Exists(Path.Combine(dir, "runtimes", rid, lib))) continue;
                // Whisper.net searches <dirname(LibraryPath)>/runtimes/<rid>/.
                RuntimeOptions.LibraryPath = Path.Combine(dir, lib);
                Log.Info("whisper", "natives found");
                return;
            }
            Log.Warn("whisper", $"whisper.cpp natives for {rid} not found next to the app");
        }
        catch (Exception ex) { Log.Warn("whisper", $"native setup: {ex.GetType().Name}"); }
    }
}

/// <summary>
/// One model download: resumable (HTTP Range into a .part file), retried on
/// network trouble (the Mac's 8 attempts), checked against the pinned size and
/// SHA-256 before it is installed. A .part that is already complete (an
/// earlier run got every byte but was stopped before verifying) is verified
/// and installed without touching the network.
/// </summary>
public static class WhisperModelDownload
{
    private const int MaxAttempts = 8;
    private static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(60);

    public static async Task RunAsync(WhisperModelInfo model, string partPath, string finalPath,
        Action<ModelDownloadProgress>? progress, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(finalPath)!);
        var name = Path.GetFileName(finalPath);
        for (var attempt = 1; ; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            var have = File.Exists(partPath) ? new FileInfo(partPath).Length : 0;
            if (have > model.Bytes) { File.Delete(partPath); have = 0; }
            if (have < model.Bytes)
            {
                try
                {
                    await FetchAsync(model, partPath, have, name, progress, ct);
                }
                catch (Exception ex) when (ex is HttpRequestException or IOException or TimeoutException
                                           || (ex is TaskCanceledException && !ct.IsCancellationRequested))
                {
                    if (attempt >= MaxAttempts)
                        throw new HttpRequestException("Couldn't download the Bangla model. Check your internet connection and try again.", ex);
                    Log.Warn("whisper", $"download interrupted (attempt {attempt}): {ex.GetType().Name}; resuming");
                    await Task.Delay(TimeSpan.FromSeconds(Math.Min(2 * attempt, 15)), ct);
                    continue;
                }
                if (new FileInfo(partPath).Length < model.Bytes) continue;   // connection closed early: resume
            }

            progress?.Invoke(new ModelDownloadProgress(name, model.Bytes, model.Bytes));
            Log.Info("whisper", $"verifying {name}");
            var sha = await Task.Run(() => WhisperEngine.Sha256Of(partPath), ct);
            if (!string.Equals(sha, model.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                // A truncated or corrupted file would load as garbage or crash
                // whisper.cpp, so nothing is installed unless it matches exactly.
                File.Delete(partPath);
                throw new InvalidDataException("The Bangla model download was corrupted. Try again.");
            }
            File.Move(partPath, finalPath, overwrite: true);
            Log.Info("whisper", $"installed {name}");
            return;
        }
    }

    private static async Task FetchAsync(WhisperModelInfo model, string partPath, long have, string name,
        Action<ModelDownloadProgress>? progress, CancellationToken ct)
    {
        using var http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = true, MaxAutomaticRedirections = 10 })
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("UFlow/0.5");
        using var request = new HttpRequestMessage(HttpMethod.Get, model.Url);
        if (have > 0) request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(have, null);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.StatusCode == System.Net.HttpStatusCode.RequestedRangeNotSatisfiable) return; // complete already
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"Bangla model download failed (HTTP {(int)response.StatusCode}).");
        var resumed = response.StatusCode == System.Net.HttpStatusCode.PartialContent;
        if (have > 0 && !resumed) have = 0;   // server ignored the range: start over
        Log.Info("whisper", $"downloading {name} from {(have > 0 ? $"{have / 1_000_000} MB" : "the start")}");

        await using var source = await response.Content.ReadAsStreamAsync(ct);
        await using var file = new FileStream(partPath, have > 0 ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20);
        var buffer = new byte[1 << 16];
        var done = have;
        var lastReport = 0L;
        while (true)
        {
            using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
            stall.CancelAfter(StallTimeout);
            int n;
            try { n = await source.ReadAsync(buffer, stall.Token); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new TimeoutException("Model download stalled.");
            }
            if (n == 0) break;
            await file.WriteAsync(buffer.AsMemory(0, n), ct);
            done += n;
            if (done - lastReport >= 4_000_000)
            {
                lastReport = done;
                progress?.Invoke(new ModelDownloadProgress(name, done, model.Bytes));
            }
        }
    }
}

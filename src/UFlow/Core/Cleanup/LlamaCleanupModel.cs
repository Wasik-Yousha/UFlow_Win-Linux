using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using LLama.Native;

namespace UFlow.Core.Cleanup;

/// <summary>
/// Runs a Gemma 4 GGUF with llama.cpp (through LLamaSharp's native bindings)
/// to rewrite one dictation. The port of the Mac's <c>LocalLLM</c>: this only
/// generates; the prompts and the guard that decides what to trust are in
/// UFlow.Core (<see cref="CleanupPipeline"/>, <see cref="CleanupGuard"/>).
///
/// As on the Mac:
/// <list type="bullet">
/// <item>every llama call runs on one worker thread (a context is not thread-safe);</item>
/// <item>weights are memory-mapped, never locked: clean file pages the OS can drop;</item>
/// <item>greedy decoding (temperature 0), the GGUF's own Gemma 4 chat template rendered by
/// hand with thinking off, markers tokenized as control tokens and texts as plain text
/// (dictated words can never spell a turn marker);</item>
/// <item>a fixed 2048-token context; a prompt that doesn't fit is refused, a reply that runs
/// into its cap (1.5 × the dictation's tokens + 16) without ending is no answer;</item>
/// <item>the KV cache keeps the prefix the next prompt shares (system prompt and examples), so
/// only the dictation is evaluated each time;</item>
/// <item>freed after <see cref="IdleUnloadDelay"/> without use.</item>
/// </list>
/// Different from the Mac (CPU only here): each system prompt keeps its own
/// context, so the layout pass doesn't evict the clean-up prefix and the
/// other way round (on a CPU, re-evaluating either costs seconds); and
/// <see cref="Preload"/> evaluates that prefix ahead of time, while the user
/// is still talking, instead of the Mac's one-token Metal warm-up.
/// </summary>
public sealed unsafe class LlamaCleanupModel : ICleanupChatModel, IDisposable
{
    public const int ContextSize = CleanupRuntimeDefaults.ContextSize;
    /// <summary>At most this many prompt prefixes stay cached (one context each).</summary>
    private const int MaxSlots = 2;

    public CleanupModelInfo Info { get; }
    public string Path { get; }
    public int Threads { get; }
    public TimeSpan IdleUnloadDelay { get; }

    private readonly BlockingCollection<Action> _work = new();
    private readonly Thread _worker;
    private readonly int* _abort;            // polled by ggml between compute steps
    private Timer? _idleTimer;
    private int _idleGeneration;
    private volatile bool _disposed;

    // Worker-thread only.
    private SafeLlamaModelHandle? _model;
    private readonly List<Slot> _slots = new();
    private int _swa;
    private bool _emptyThoughtPrefill;
    private volatile bool _loaded;

    private sealed class Slot(string key, SafeLLamaContextHandle context)
    {
        public string Key { get; } = key;
        public SafeLLamaContextHandle Context { get; } = context;
        public List<LLamaToken> Cached { get; } = new();
        public long LastUsed { get; set; }
    }

    /// <summary>Timings of the last generation (for --cleanup-eval and the log).</summary>
    public readonly record struct Stats(int PromptTokens, int ReusedTokens, int GeneratedTokens,
        double PromptMs, double GenerateMs, double LoadMs);

    private Stats _last;
    public Stats LastStats => _last;

    public LlamaCleanupModel(CleanupModelInfo info, string path, int? threads = null, TimeSpan? idleUnloadDelay = null)
    {
        Info = info;
        Path = path;
        Threads = threads ?? DefaultThreads();
        IdleUnloadDelay = idleUnloadDelay ?? CleanupRuntimeDefaults.IdleUnloadDelay(SystemMemory.Total);
        _abort = (int*)NativeMemory.AllocZeroed(sizeof(int));
        _worker = new Thread(WorkLoop) { IsBackground = true, Name = "uflow-llm" };
        _worker.Start();
    }

    /// <summary>Loaded (weights mapped, a context made).</summary>
    public bool IsLoaded => _loaded;

    /// <summary>
    /// Threads for llama.cpp. The Mac uses its performance cores (2…8). Linux on
    /// a hybrid Intel CPU lists them in /sys/devices/cpu_core/cpus: one thread
    /// per P-core is fastest there (measured on an i7-12700H, 6 P + 8 E cores,
    /// E2B, polish.json: 6 threads p50 0.84 s, 42 ms/token; 4, 8 and 10 were
    /// slower; threads on E-cores hold the barrier up). Elsewhere half the logical CPUs (one
    /// per physical core with SMT), 2…8. UFLOW_LLM_THREADS overrides.
    /// </summary>
    public static int DefaultThreads()
    {
        if (int.TryParse(Environment.GetEnvironmentVariable("UFLOW_LLM_THREADS"), out var forced) && forced > 0)
            return forced;
        if (OperatingSystem.IsLinux() && PerformanceCores() is { } p) return Math.Clamp(p, 2, 8);
        return Math.Clamp(Environment.ProcessorCount / 2, 2, 8);
    }

    private static int? PerformanceCores()
    {
        try
        {
            const string list = "/sys/devices/cpu_core/cpus";
            if (!File.Exists(list)) return null;
            int logical = 0;
            foreach (var part in File.ReadAllText(list).Trim().Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                var ends = part.Split('-');
                logical += ends.Length == 2 ? int.Parse(ends[1]) - int.Parse(ends[0]) + 1 : 1;
            }
            // With SMT each P-core shows up twice.
            var smt = File.Exists("/sys/devices/system/cpu/smt/active")
                      && File.ReadAllText("/sys/devices/system/cpu/smt/active").Trim() == "1";
            return logical > 0 ? (smt ? Math.Max(1, logical / 2) : logical) : null;
        }
        catch { return null; }
    }

    // ------------------------------------------------------------------
    // Loading
    // ------------------------------------------------------------------

    /// <summary>
    /// Loads in the background (on key-down, while the user is still talking)
    /// so the release doesn't wait for it, then evaluates each
    /// <paramref name="warm"/> prompt's system prompt and examples into its
    /// cache, in order. Cheap when already loaded and warm. A warm-up never
    /// holds up a dictation: a generation that arrives meanwhile stops it at
    /// the next compute step (and the remaining warm-ups are skipped).
    /// </summary>
    public void Preload(params CleanupPrompt[] warm) => Post(() =>
    {
        if (!Load()) return;
        foreach (var w in warm) WarmPrefix(w);
        ScheduleIdleUnload();
    });

    /// <summary><see cref="Preload"/>, awaited. False when the file is missing or won't load.</summary>
    public Task<bool> LoadAsync(params CleanupPrompt[] warm) => Run(() =>
    {
        var ok = Load();
        if (ok) foreach (var w in warm) WarmPrefix(w);
        if (ok) ScheduleIdleUnload();
        return ok;
    });

    // A warm-up in progress, and generations waiting for the worker (which
    // pre-empt warm-ups). The flag is only raised for a warm-up under the
    // gate, so it can never stop the generation that follows it.
    private readonly object _warmGate = new();
    private bool _warming;
    private int _waitingGenerations;

    private void PreemptWarmUp()
    {
        Interlocked.Increment(ref _waitingGenerations);
        lock (_warmGate)
            if (_warming) Volatile.Write(ref *_abort, 1);
    }

    /// <summary>Frees the model (Settings switch, low memory, Remove). Async.</summary>
    public void Unload()
    {
        Volatile.Write(ref *_abort, 1);
        Post(Free);
    }

    /// <summary>Frees the model and waits until it is (before deleting the file:
    /// Windows can't delete a mapped file).</summary>
    public Task UnloadAsync()
    {
        Volatile.Write(ref *_abort, 1);
        return _disposed ? Task.CompletedTask : Run(() => { Free(); return true; });
    }

    private bool Load()
    {
        CancelIdleUnload();
        if (_model is not null) return true;
        if (!File.Exists(Path)) { Log.Warn("llm", $"{Info.File} is not installed"); return false; }
        if (!LlamaRuntime.EnsureLoaded(out _)) return false;
        InstallLog();
        var clock = Stopwatch.StartNew();
        try
        {
            var mp = LLamaModelParams.Default();
            mp.n_gpu_layers = 0;
            mp.load_mode = LLamaLoadMode.MemoryMap;   // never mlock
            // No CPU repacking: it copies the weights into anonymous memory
            // (+~1 GB for E2B, measured) for ~1/3 faster prompts; the mapped
            // file pages stay reclaimable instead, as on the Mac.
            mp.use_extra_bufts = false;
            var model = SafeLlamaModelHandle.LoadFromFile(Path, mp);
            // The prompt is built by hand from the GGUF's Gemma 4 template;
            // refuse a file whose template is something else.
            var template = model.GetTemplate(null, false) ?? "";
            if (!template.Contains("<|turn>") || !template.Contains("<turn|>"))
            {
                Log.Error("llm", $"unexpected chat template in {Info.File}");
                model.Dispose();
                return false;
            }
            _model = model;
            _swa = (int)model.SWACount;
            _emptyThoughtPrefill = template.Contains("'<|channel>thought\\n<channel|>'");
            _loaded = true;
            var loadMs = clock.Elapsed.TotalMilliseconds;
            _last = _last with { LoadMs = loadMs };
            Log.Info("llm", $"loaded {Info.File} in {loadMs:F0} ms (CPU, {Threads} threads, {LlamaRuntime.Variant})");
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("llm", $"{Info.File} failed to load: {ex.GetType().Name}: {ex.Message}");
            Free();
            return false;
        }
    }

    private Slot GetSlot(string key)
    {
        var slot = _slots.FirstOrDefault(s => s.Key == key);
        if (slot is null)
        {
            if (_slots.Count >= MaxSlots)
            {
                var oldest = _slots.MinBy(s => s.LastUsed)!;
                oldest.Context.Dispose();
                _slots.Remove(oldest);
            }
            var cp = LLamaContextParams.Default();
            cp.n_ctx = ContextSize;
            cp.n_batch = ContextSize;   // any prompt that fits fits in one batch
            cp.n_seq_max = 1;
            cp.n_threads = Threads;
            cp.n_threads_batch = Threads;
            cp.no_perf = true;
            cp.llama_flash_attn_type = LLamaFlashAttentionType.LLAMA_FLASH_ATTENTION_TYPE_AUTO;
            cp.offload_kqv = false;
            cp.op_offload = false;
            cp.abort_callback = (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, byte>)&AbortRequested;
            cp.abort_callback_user_data = (IntPtr)_abort;
            slot = new Slot(key, SafeLLamaContextHandle.Create(_model!, cp));
            _slots.Add(slot);
        }
        slot.LastUsed = Stopwatch.GetTimestamp();
        return slot;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static byte AbortRequested(IntPtr flag) => Volatile.Read(ref *(int*)flag) != 0 ? (byte)1 : (byte)0;

    private void Free()
    {
        CancelIdleUnload();
        foreach (var s in _slots) s.Context.Dispose();
        _slots.Clear();
        _model?.Dispose();
        _model = null;
        _loaded = false;
    }

    private void ScheduleIdleUnload()
    {
        var generation = Interlocked.Increment(ref _idleGeneration);
        _idleTimer?.Dispose();
        _idleTimer = new Timer(_ => Post(() =>
        {
            if (generation != Volatile.Read(ref _idleGeneration) || _model is null) return;
            Free();
            Log.Info("llm", "clean-up model unloaded after idle");
        }), null, IdleUnloadDelay, Timeout.InfiniteTimeSpan);
    }

    private void CancelIdleUnload()
    {
        Interlocked.Increment(ref _idleGeneration);
        _idleTimer?.Dispose();
        _idleTimer = null;
    }

    private static int _logInstalled;

    private static void InstallLog()
    {
        if (Interlocked.Exchange(ref _logInstalled, 1) != 0) return;
        // llama.cpp logs every tensor at load; only errors are worth keeping.
        NativeLogConfig.llama_log_set((level, message) =>
        {
            if (level == LLamaLogLevel.Error && !string.IsNullOrWhiteSpace(message))
                Log.Warn("llama", message.TrimEnd());
        });
    }

    // ------------------------------------------------------------------
    // Generation
    // ------------------------------------------------------------------

    public Task<string?> CompleteChatAsync(CleanupPrompt prompt, CancellationToken ct) =>
        Generate(prompt.System, prompt.Shots, prompt.User, ct);

    /// <summary>A prompt already rendered with <see cref="CleanupPrompt.ToGemmaPrompt"/>
    /// (no BOS). Not used by the pipeline, which prefers the chat form.</summary>
    public Task<string?> CompleteAsync(string prompt, CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return Task.FromResult<string?>(null);
        PreemptWarmUp();
        return Run(() => Within(ct, waiting: true, () =>
        {
            if (!Load()) return null;
            var tokens = new List<LLamaToken>();
            if (_model!.Vocab.ShouldAddBOS && _model.Vocab.BOS is { } bos) tokens.Add(bos);
            tokens.AddRange(Tokenize(prompt, special: true));
            // The cap counts the dictation: the last user turn's text.
            var open = prompt.LastIndexOf("<|turn>user\n", StringComparison.Ordinal);
            var close = open < 0 ? -1 : prompt.IndexOf("<turn|>", open, StringComparison.Ordinal);
            var user = open < 0 || close < 0 ? prompt : prompt[(open + "<|turn>user\n".Length)..close];
            var cap = CleanupRuntimeDefaults.MaxTokens(Tokenize(user.Trim(), special: false).Count);
            // Keyed by everything before that turn, so the shared prefix is reused.
            return Decode(open < 0 ? "raw" : prompt[..open], tokens, cap);
        }));
    }

    private Task<string?> Generate(string system, IReadOnlyList<(string User, string Assistant)> shots, string user,
        CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return Task.FromResult<string?>(null);
        PreemptWarmUp();
        return Run(() => Within(ct, waiting: true, () =>
        {
            if (!Load()) return null;
            // Loading can take seconds: past the deadline the dictation goes out as transcribed.
            if (ct.IsCancellationRequested) return null;
            var tokens = Render(system, shots, user);
            var cap = CleanupRuntimeDefaults.MaxTokens(Tokenize(user.Trim(), special: false).Count);
            return Decode(system, tokens, cap);
        }));
    }

    /// <summary>Runs <paramref name="body"/> with the abort flag tied to <paramref name="ct"/>,
    /// then schedules the idle unload.</summary>
    private string? Within(CancellationToken ct, bool waiting, Func<string?> body)
    {
        if (waiting) Interlocked.Decrement(ref _waitingGenerations);
        if (_disposed) return null;
        Volatile.Write(ref *_abort, 0);
        using var reg = ct.Register(() => Volatile.Write(ref *_abort, 1));
        try { return ct.IsCancellationRequested || _disposed ? null : body(); }
        finally { if (_model is not null) ScheduleIdleUnload(); }
    }

    private void WarmPrefix(CleanupPrompt warm)
    {
        lock (_warmGate)
        {
            if (_disposed || Volatile.Read(ref _waitingGenerations) > 0) return;
            _warming = true;
            Volatile.Write(ref *_abort, 0);
        }
        try { WarmPrefixCore(warm); }
        finally { lock (_warmGate) _warming = false; }
    }

    private void WarmPrefixCore(CleanupPrompt warm)
    {
        var prefix = Render(warm.System, warm.Shots, user: null);
        var slot = GetSlot(warm.System);
        var reuse = Reusable(slot, prefix);
        if (reuse == prefix.Count) return;
        if (!Restart(slot, reuse)) reuse = 0;
        var clock = Stopwatch.StartNew();
        if (Evaluate(slot, prefix, reuse))
        {
            slot.Cached.Clear();
            slot.Cached.AddRange(prefix);
            Log.Info("llm", $"warmed {prefix.Count - reuse} prompt tokens in {clock.ElapsedMilliseconds} ms");
        }
    }

    /// <summary>Evaluates <paramref name="prompt"/> (reusing the cached prefix) and decodes
    /// greedily to the end of the model's turn. Null on abort, failure, a prompt that doesn't
    /// fit, or a reply that runs into <paramref name="cap"/>.</summary>
    private string? Decode(string key, List<LLamaToken> prompt, int cap)
    {
        if (cap <= 0 || prompt.Count + cap > ContextSize)
        {
            Log.Warn("llm", $"clean-up prompt too long ({prompt.Count} + {cap} tokens)");
            return null;
        }
        var slot = GetSlot(key);
        var started = Stopwatch.StartNew();
        // Keep the prefix this prompt shares with the cache; at least one token
        // is evaluated, to get logits.
        var reuse = Math.Min(Reusable(slot, prompt), prompt.Count - 1);
        if (!Restart(slot, reuse)) reuse = 0;
        slot.Cached.RemoveRange(reuse, slot.Cached.Count - reuse);

        if (!Evaluate(slot, prompt, reuse)) return null;
        slot.Cached.Clear();
        slot.Cached.AddRange(prompt);
        var promptMs = started.Elapsed.TotalMilliseconds;
        started.Restart();

        var vocab = _model!.Vocab;
        var bytes = new List<byte>(256);
        Span<byte> piece = stackalloc byte[256];
        var batch = new LLamaBatch();
        int generated = 0;
        bool ended = false;
        while (generated < cap)
        {
            if (Volatile.Read(ref *_abort) != 0) break;
            var token = Greedy(slot.Context);
            if (token.IsEndOfGeneration(vocab)) { ended = true; break; }
            generated++;
            var n = (int)_model.TokenToSpan(token, piece, 0, true);
            if (n > 0) bytes.AddRange(piece[..Math.Min(n, piece.Length)].ToArray());
            batch.Clear();
            batch.Add(token, slot.Cached.Count, (LLamaSeqId)0, true);
            var rc = slot.Context.Decode(batch);
            if (rc != DecodeResult.Ok)
            {
                // Aborted: llama.cpp dropped just this token, and Cached already lacks it.
                if (rc != DecodeResult.ComputeAborted) KeepEvaluated(slot, slot.Cached, aborted: false);
                break;
            }
            slot.Cached.Add(token);
        }
        _last = new Stats(prompt.Count, reuse, generated, promptMs, started.Elapsed.TotalMilliseconds, _last.LoadMs);
        if (!ended)
        {
            Log.Info("llm", Volatile.Read(ref *_abort) != 0
                ? $"clean-up timed out or was cancelled after {generated} tokens"
                : $"clean-up hit its {cap}-token cap without finishing");
            return null;
        }
        return Encoding.UTF8.GetString(bytes.ToArray()).Trim();
    }

    /// <summary>How much of the cache the prompt shares, as positions still held.</summary>
    private int Reusable(Slot slot, List<LLamaToken> prompt)
    {
        int reuse = 0;
        int max = Math.Min(slot.Cached.Count, prompt.Count);
        while (reuse < max && slot.Cached[reuse] == prompt[reuse]) reuse++;
        // Sliding-window layers keep only the last `swa` positions; if the kept
        // prefix reaches back past what they hold, start over.
        if (reuse > 0 && _swa > 0)
        {
            var oldest = (int)slot.Context.MemorySequenceMinPosition((LLamaSeqId)0);
            if (oldest > Math.Max(0, reuse - _swa)) reuse = 0;
        }
        return reuse;
    }

    /// <summary>Drops cached positions from <paramref name="keep"/> on (all of them at 0).
    /// LLamaSharp doesn't pass llama_memory_seq_rm's result on; dropping a tail
    /// always succeeds for a non-recurrent model like Gemma, whose SWA layers
    /// keep the full context (LLamaSharp's default, swa_full).</summary>
    private static bool Restart(Slot slot, int keep)
    {
        if (keep > 0)
        {
            slot.Context.MemorySequenceRemove((LLamaSeqId)0, keep, -1);
            return true;
        }
        slot.Context.MemoryClear(true);
        slot.Cached.Clear();
        return true;
    }

    /// <summary>Evaluates tokens [start..] at positions start…, logits for the last only.
    /// The cache must hold exactly tokens [..start). On failure the slot is left holding
    /// what llama.cpp kept, so the next call still reuses it.</summary>
    private bool Evaluate(Slot slot, List<LLamaToken> tokens, int start)
    {
        var batch = new LLamaBatch();
        for (int i = start; i < tokens.Count; i += ContextSize)
        {
            batch.Clear();
            int end = Math.Min(tokens.Count, i + ContextSize);
            for (int j = i; j < end; j++) batch.Add(tokens[j], j, (LLamaSeqId)0, j == tokens.Count - 1);
            var rc = slot.Context.Decode(batch);
            if (rc != DecodeResult.Ok)
            {
                if (rc != DecodeResult.ComputeAborted) Log.Warn("llm", $"prompt evaluation failed ({rc})");
                KeepEvaluated(slot, tokens, rc == DecodeResult.ComputeAborted);
                return false;
            }
        }
        return true;
    }

    /// <summary>After an aborted evaluation llama.cpp keeps the micro-batches it finished
    /// and drops the rest (llama.h, llama_decode), so the cache still matches the start of
    /// <paramref name="tokens"/>. Keeping it matters: a timed-out dictation or a preempted
    /// warm-up would otherwise throw the system prompt away, and the next dictation would
    /// spend seconds re-reading it, time out too, and throw it away again. Any other
    /// failure leaves the state unknown, so nothing is reused.</summary>
    private static void KeepEvaluated(Slot slot, List<LLamaToken> tokens, bool aborted)
    {
        int held = aborted
            ? Math.Clamp((int)slot.Context.MemorySequenceMaxPosition((LLamaSeqId)0) + 1, 0, tokens.Count)
            : 0;
        Restart(slot, held);
        slot.Cached.Clear();
        slot.Cached.AddRange(tokens.GetRange(0, held));
    }

    private static LLamaToken Greedy(SafeLLamaContextHandle context)
    {
        var logits = context.GetLogitsIth(-1);
        int best = 0;
        float max = float.NegativeInfinity;
        for (int i = 0; i < logits.Length; i++)
            if (logits[i] > max) { max = logits[i]; best = i; }
        return (LLamaToken)best;
    }

    // ------------------------------------------------------------------
    // Prompt
    // ------------------------------------------------------------------

    /// <summary>
    /// The GGUF's Gemma 4 chat template, rendered for plain text turns without
    /// thinking (<c>enable_thinking</c> off), exactly as the Mac renders it:
    /// <code>
    /// &lt;bos&gt;&lt;|turn&gt;system\n{system}&lt;turn|&gt;\n
    /// &lt;|turn&gt;user\n{user}&lt;turn|&gt;\n&lt;|turn&gt;model\n{assistant}&lt;turn|&gt;\n …
    /// &lt;|turn&gt;user\n{user}&lt;turn|&gt;\n&lt;|turn&gt;model\n
    /// </code>
    /// plus <c>&lt;|channel&gt;thought\n&lt;channel|&gt;</c> when the template pre-fills an
    /// empty thought (12B). With <paramref name="user"/> null: the shared prefix
    /// only (system and examples), for <see cref="Preload"/>.
    /// </summary>
    private List<LLamaToken> Render(string system, IReadOnlyList<(string User, string Assistant)> shots, string? user)
    {
        var tokens = new List<LLamaToken>();
        if (_model!.Vocab.ShouldAddBOS && _model.Vocab.BOS is { } bos) tokens.Add(bos);
        void Marker(string s) => tokens.AddRange(Tokenize(s, special: true));
        void Text(string s) => tokens.AddRange(Tokenize(s.Trim(), special: false));
        void Turn(string role, string content)
        {
            Marker($"<|turn>{role}\n");
            Text(content);
            Marker("<turn|>\n");
        }
        if (system.Length > 0) Turn("system", system);
        foreach (var (u, a) in shots)
        {
            Turn("user", u);
            Turn("model", a);
        }
        if (user is null) return tokens;
        Turn("user", user);
        Marker("<|turn>model\n");
        if (_emptyThoughtPrefill) Marker("<|channel>thought\n<channel|>");
        return tokens;
    }

    private List<LLamaToken> Tokenize(string text, bool special) =>
        text.Length == 0 ? new() : _model!.Tokenize(text, false, special, Encoding.UTF8).ToList();

    // ------------------------------------------------------------------
    // Worker
    // ------------------------------------------------------------------

    private void WorkLoop()
    {
        foreach (var item in _work.GetConsumingEnumerable())
        {
            try { item(); }
            catch (Exception ex) { Log.Error("llm", $"worker: {ex.GetType().Name}: {ex.Message}"); }
        }
        try { Free(); } catch { }
    }

    private void Post(Action action)
    {
        if (_disposed) return;
        try { _work.Add(action); } catch (InvalidOperationException) { }
    }

    private Task<T> Run<T>(Func<T> body)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (_disposed) { tcs.SetException(new ObjectDisposedException(nameof(LlamaCleanupModel))); return tcs.Task; }
        Post(() =>
        {
            try { tcs.SetResult(body()); }
            catch (Exception ex) { tcs.SetException(ex); }
        });
        return tcs.Task;
    }

    /// <summary>Stops a generation in progress (at the next compute step), frees the
    /// model and ends the worker. Waits up to a few seconds.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Volatile.Write(ref *_abort, 1);
        _idleTimer?.Dispose();
        _work.CompleteAdding();
        if (!_worker.Join(TimeSpan.FromSeconds(5))) return;   // leaked: the worker may still poll the flag
        NativeMemory.Free(_abort);
        _work.Dispose();
    }
}

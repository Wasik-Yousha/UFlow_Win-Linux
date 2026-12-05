using System.Threading.Channels;
using UFlow.Core.Audio;
using UFlow.Core.Cleanup;
using UFlow.Core.Bangla;
using UFlow.Core.Hooking;
using UFlow.Core.Injection;
using UFlow.Core.Speech;
using UFlow.Core.Text;

namespace UFlow.Core;

/// <summary>Everything the tray (and later the HUD) reports about the agent.</summary>
public sealed record AgentStatus(
    DictationPhase Phase,
    EngineState Engine,
    int ModelDownloadPercent,
    bool ModelOnDisk,
    string? LastError)
{
    public override string ToString()
    {
        var line = Phase switch
        {
            DictationPhase.Idle => "Ready",
            DictationPhase.Recording => "Recording",
            DictationPhase.Transcribing => "Transcribing",
            _ => "Unknown",
        };
        return $"{line} · engine={Engine} · model={(ModelOnDisk ? "on disk" : $"downloading {ModelDownloadPercent}%")}"
               + (LastError is null ? "" : $" · last error: {LastError}");
    }
}

/// <summary>
/// Coordinates one dictation session end-to-end:
/// toggle → capture → stop → decode → paste, with guards so a rapid
/// double-tap can never corrupt a session.
///
/// All transitions happen on ONE worker loop consuming hook pings; the hook
/// thread only ever writes to a channel and returns.
/// </summary>
public sealed class SessionController : IDisposable
{
    private readonly IAudioCapture _audio;
    private readonly ITextInjector? _paster;
    private HotkeyService? _hotkey;
    private readonly ParakeetEngine _engine;
    private readonly DictionaryService _dictionary;
    private readonly HistoryStore _history;
    private readonly Channel<byte> _toggles;
    private readonly CancellationTokenSource _lifetime = new();

    private readonly object _stateLock = new();
    private DictationPhase _phase = DictationPhase.Idle;
    private nint _foregroundAtStart;
    /// <summary>The mic was opened on a hold's down edge, before the hold was
    /// confirmed; a tap or shortcut drops it again.</summary>
    private bool _armed;
    private DateTimeOffset _armedAt;
    private Task _inFlight = Task.CompletedTask;
    private string? _lastError;
    private int _downloadPercent;

    /// <summary>Fired on state changes; handlers must be cheap.</summary>
    public event Action<AgentStatus>? StatusChanged;

    /// <summary>Phase transitions, raised synchronously on the session loop.
    /// Handlers must not block (the HUD marshals to the UI thread itself).</summary>
    public event Action<DictationPhase>? PhaseChanged;

    /// <summary>Live mic level 0..1 (~30 Hz) while recording; capture thread.</summary>
    public event Action<float>? MicLevel;

    /// <summary>When the current recording started; null when idle.</summary>
    public DateTimeOffset? RecordingStartedAt { get; private set; }

    /// <summary>A finished dictation landed in history; the window refreshes on it.</summary>
    public event Action<TranscriptEntry>? TranscriptAdded;

    public SessionController(ParakeetEngine engine, DictionaryService dictionary, HistoryStore history,
        IAudioCapture? audio = null, ITextInjector? injector = null)
    {
        _audio = audio ?? Platform.PlatformServices.CreateAudioCapture();
        _paster = injector;
        _engine = engine;
        _dictionary = dictionary;
        _history = history;
        _toggles = Channel.CreateUnbounded<byte>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = true,
        });
        _audio.LevelChanged += level => MicLevel?.Invoke(level);
        StartToggleLoop(_toggles.Reader); // window's own RECORD/STOP keys
    }

    /// <summary>The clean-up switches from Settings, read at each dictation.</summary>
    public Func<TextContext>? TextOptions { get; set; }

    /// <summary>The on-device clean-up model ("Clean up what I say"); null: none.</summary>
    public ICleanupHook? Cleanup { get; set; }

    /// <summary>"Keep recordings on this computer": read once per dictation.</summary>
    public Func<bool>? KeepRecordings { get; set; }

    // ---- Language modes (Bangla) --------------------------------------------
    /// <summary>The language mode, read at key-down: a switch mid-recording
    /// applies to the next one (the Mac's rule). Null = English.</summary>
    public Func<LanguageMode>? Language { get; set; }

    /// <summary>Whisper and the English/Bangla routing for the Bangla modes.</summary>
    public LanguageTranscriber? Languages { get; set; }

    /// <summary>Settings → Language → "Transcribe long Bangla while I talk".</summary>
    public Func<bool>? ChunkBanglaWhileTalking { get; set; }

    /// <summary>A Bangla dictation found its model not downloaded yet: the host
    /// starts (or shows) the download.</summary>
    public event Action<LanguageMode>? ModelNeeded;

    private LanguageMode _sessionMode = LanguageMode.English;
    /// <summary>Where the start click falls in this recording (sample index).</summary>
    private int _cueSample = -1;

    private bool SessionIsBangla => _sessionMode.UsesWhisper() && Languages is not null;

    /// <summary>The start click, relative to <paramref name="offset"/>: not speech
    /// for the Bangla silence gate (Whisper turns a lone click into words).</summary>
    private IReadOnlyList<(int, int)>? CueFrom(int offset)
    {
        if (_cueSample < 0) return null;
        var (start, end) = (_cueSample - 320 - offset, _cueSample + 4000 - offset); // -20 ms … +250 ms
        return end > 0 ? [(Math.Max(0, start), end)] : null;
    }

    public void AttachToHotkey(HotkeyService hotkey)
    {
        _hotkey = hotkey;
        hotkey.RepasteRequested += () => _ = RepasteLastAsync();
        StartToggleLoop(hotkey.Signals);
    }

    private void StartToggleLoop(ChannelReader<byte> reader)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                await foreach (var signal in reader.ReadAllAsync(_lifetime.Token))
                {
                    // This loop is the one chokepoint both the hotkey and the
                    // window route through: an unhandled exception here would
                    // otherwise kill the loop permanently, silently deafening
                    // the app to every future toggle until restart.
                    try { HandleSignal((HotkeySignal)signal); }
                    catch (Exception ex)
                    {
                        Log.Error("session", $"toggle handling failed: {ex.GetType().Name}");
                        lock (_stateLock) { _phase = DictationPhase.Idle; }
                        SetError("Dictation failed unexpectedly. Try again.");
                    }
                }
            }
            catch (OperationCanceledException) { }
        }, _lifetime.Token);
    }

    /// <summary>Manual start/stop from the window's RECORD / STOP keys. Text from
    /// a window-started recording goes to history instead of being pasted —
    /// pasting into ourselves is not what anyone wants.</summary>
    public void ToggleNow(DictationSource source = DictationSource.Window)
    {
        _pendingSource = source;
        _toggles.Writer.TryWrite((byte)HotkeySignal.Toggle);
    }

    private DictationSource _pendingSource = DictationSource.Hotkey;
    private DictationSource _sessionSource = DictationSource.Hotkey;

    /// <summary>Keyboard hook could not start: surface it, keep the agent alive.</summary>
    public void ReportHookFailure(string reason)
    {
        SetError(reason);
    }

    private void HandleSignal(HotkeySignal signal)
    {
        lock (_stateLock)
        {
            switch (signal)
            {
                case HotkeySignal.Arm:
                    // Modifiers went down; the hold isn't confirmed yet. Open
                    // the mic now so the first word isn't lost to the delay.
                    if (_phase == DictationPhase.Idle && !_armed)
                    {
                        _foregroundAtStart = _paster?.CaptureTarget() ?? 0;
                        try
                        {
                            _audio.Start();
                            _armed = true;
                            _armedAt = DateTimeOffset.UtcNow;
                            Cleanup?.WarmUp(); // loads in the background while they talk
                        }
                        catch (MicUnavailableException) { /* Start reports it properly */ }
                    }
                    return;

                case HotkeySignal.Disarm:
                    // A tap or a shortcut (Ctrl+C): drop the audio, touch nothing.
                    if (_armed && _phase == DictationPhase.Idle)
                    {
                        _armed = false;
                        try { _audio.Stop(); } catch { }
                    }
                    return;

                case HotkeySignal.Start:
                    // Hold's down edge: only ever starts.
                    if (_phase == DictationPhase.Idle)
                    {
                        _sessionSource = DictationSource.Hotkey;
                        BeginRecording();
                    }
                    break;

                case HotkeySignal.Stop:
                    // Hold's up edge: only ever stops.
                    if (_phase == DictationPhase.Recording)
                        BeginStopAndTranscribe();
                    break;

                default: // Toggle
                    switch (_phase)
                    {
                        case DictationPhase.Idle:
                            _sessionSource = _pendingSource;
                            _pendingSource = DictationSource.Hotkey; // hotkey pings carry no source
                            BeginRecording();
                            break;

                        case DictationPhase.Recording:
                            BeginStopAndTranscribe();
                            break;

                        case DictationPhase.Transcribing:
                            Log.Info("session", "toggle ignored while transcribing");
                            break;
                    }
                    break;
            }
            PublishStatus();
        }
    }

    private void BeginRecording()
    {
        if (_armed)
        {
            // The mic has been open since the keys went down.
            _armed = false;
            _phase = DictationPhase.Recording;
            RecordingStartedAt = _armedAt;
            Log.Info("session", "recording (armed)");
            Sounds.Play(Sfx.RecordDown);
            StartProgressive();
            RaisePhase(DictationPhase.Recording);
            return;
        }

        // Snapshot where the words should land BEFORE anything else.
        _foregroundAtStart = _paster?.CaptureTarget() ?? 0;
        try
        {
            _audio.Start(); // instant; model work waits until stop
            _phase = DictationPhase.Recording;
            RecordingStartedAt = DateTimeOffset.UtcNow;
            Log.Info("session", "recording");
            Sounds.Play(Sfx.RecordDown);
            StartProgressive();
            RaisePhase(DictationPhase.Recording);
        }
        catch (MicUnavailableException m)
        {
            _phase = DictationPhase.Idle;
            SetError(m.Message);
        }
    }

    private void BeginStopAndTranscribe()
    {
        _phase = DictationPhase.Transcribing;
        Log.Info("session", "stop requested");
        Sounds.Play(Sfx.StopDown);
        RaisePhase(DictationPhase.Transcribing);

        _inFlight = Task.Run(async () =>
        {
            try
            {
                var samples = _audio.Stop();
                var (pieces, committed) = await FinishProgressiveAsync();
                var seconds = samples.Length / 16000.0; // capture is 16 kHz mono
                if (samples.Length < 1600 / 2) // < ~50 ms: treat as empty tap
                {
                    Log.Info("session", "empty dictation; touching nothing");
                    Finish(DictationPhase.Idle);
                    return;
                }

                using var cts = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
                var mode = _sessionMode;
                var bangla = SessionIsBangla;
                if (bangla && !Languages!.IsInstalled(mode))
                {
                    Log.Info("session", $"{mode}: Bangla model not downloaded yet");
                    try { ModelNeeded?.Invoke(mode); } catch { }
                    SetError("The Bangla model is still downloading. Dictate again once it's ready (Settings → Language).");
                    Finish(DictationPhase.Idle);
                    return;
                }
                if (bangla) await Languages!.EnsureReadyAsync(mode, cts.Token);
                else await _engine.EnsureReadyAsync(cts.Token);

                var decodeStart = DateTime.UtcNow;
                var tail = committed < samples.Length ? samples[committed..] : Array.Empty<float>();
                var tailText = tail.Length < 1600 ? ""
                    : bangla ? (await Languages!.TranscribeAsync(tail, mode, CueFrom(committed), cts.Token)).Text
                    : await _engine.DecodeAsync(tail, cts.Token);
                if (!string.IsNullOrWhiteSpace(tailText)) pieces.Add(tailText);
                var text = string.Join(" ", pieces);
                Log.Info("session",
                    $"decoded {seconds:F1} s in {pieces.Count} piece(s); after-stop wait {(DateTime.UtcNow - decodeStart).TotalMilliseconds:F0} ms");
                if (string.IsNullOrWhiteSpace(text))
                {
                    Log.Info("session", "transcript empty; no paste, no clipboard change");
                    Finish(DictationPhase.Idle);
                    return;
                }

                // The Mac's text pipeline: fillers and spoken padding out,
                // punctuation tidied, the dictionary (terms, fixes, voice
                // shortcuts) applied, control characters stripped, then
                // formatted for the app the words land in.
                var app = _sessionSource == DictationSource.Window
                    ? AppKind.Other
                    : AppClassifier.Classify(_paster?.DescribeTarget(_foregroundAtStart));
                var options = (TextOptions?.Invoke() ?? new TextContext()) with { App = app, Romanize = mode.Romanizes() };
                var processed = await TextPipeline.ProcessAsync(text, _dictionary, options,
                    SessionCleanup.Step(Cleanup, options), cts.Token);
                var corrections = processed.Corrections;
                if (corrections.Count > 0)
                    Log.Info("session", $"dictionary applied {corrections.Count} correction(s)");
                if (app != AppKind.Other) Log.Info("session", $"formatted for {app}");
                var corrected = processed.Text;
                var toType = processed.TextToType;
                if (processed.IsEmpty)
                {
                    Log.Info("session", "nothing left after clean-up; touching nothing");
                    Finish(DictationPhase.Idle);
                    return;
                }

                Record(corrected, corrections, seconds, samples);

                if (_sessionSource == DictationSource.Window)
                {
                    Log.Info("session", "window-started dictation; kept in history, nothing pasted");
                    SetError(null);
                    Finish(DictationPhase.Idle);
                    return;
                }

                if (_paster is null)
                {
                    SetError(null);
                    Finish(DictationPhase.Idle);
                    return;
                }
                // Never paste while the chord's Ctrl/Alt is still down: the
                // app would see Ctrl+Shift+Insert or Alt+V instead.
                if (_hotkey is not null)
                    await _hotkey.WaitForChordReleaseAsync(TimeSpan.FromSeconds(1));
                _lastPasted = toType;
                var result = _paster.Paste(toType, _foregroundAtStart);
                if (result == PasteResult.Failed && _paster.Unavailable is { } why)
                    SetError($"Couldn't type the text ({why}). It's on the clipboard: paste it with Ctrl+V.");
                Log.Info("session", $"paste result={result}");
                if (result != PasteResult.Failed) SetError(null);
                Finish(DictationPhase.Idle);
            }
            catch (OperationCanceledException)
            {
                Finish(DictationPhase.Idle);
            }
            catch (Exception ex)
            {
                Log.Error("session", $"failed: {ex.GetType().Name}");
                SetError(Friendly(ex));
                try { _audio.Stop(); } catch { }
                Finish(DictationPhase.Idle);
            }
        });
    }

    private string? _lastPasted;

    // ---- Transcribing while the person is still talking --------------------
    // Like the Mac: after 10 s, every finished stretch of speech (cut at a
    // real pause) is decoded in the background, so letting go only waits for
    // the last few seconds instead of the whole recording.
    private static readonly TimeSpan ProgressiveAfter = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan MinPause = TimeSpan.FromMilliseconds(450);
    private static readonly TimeSpan MinPiece = TimeSpan.FromSeconds(2.5);
    private readonly List<string> _pieces = new();
    private int _committed;
    private Task _progressive = Task.CompletedTask;
    private CancellationTokenSource? _progressiveStop;

    private void StartProgressive()
    {
        _pieces.Clear();
        _committed = 0;
        _sessionMode = Language?.Invoke() ?? LanguageMode.English;
        _cueSample = RecordingStartedAt is { } began
            ? Math.Max(0, (int)((DateTimeOffset.UtcNow - began).TotalSeconds * PauseCutter.Rate))
            : -1;
        _progressiveStop = new CancellationTokenSource();
        var stop = _progressiveStop.Token;
        var mode = _sessionMode;
        var bangla = SessionIsBangla;
        // Load the model while the person talks (the Mac does the same), so the
        // first dictation after launch doesn't wait for it at the end.
        _ = Task.Run(async () =>
        {
            Cleanup?.WarmUp();
            try
            {
                if (bangla) Languages!.Preload(mode);
                if (!bangla || mode.UsesEnglishCompanion()) await _engine.EnsureReadyAsync(_lifetime.Token);
            }
            catch (Exception ex) { Log.Warn("engine", $"preload failed: {ex.GetType().Name}"); }
        });
        // Bangla: the Mac's chunker — cuts only after 10 s, at a 0.4 s pause,
        // and only with "Transcribe long Bangla while I talk" on.
        var minPiece = bangla ? WhisperModels.MinChunk : MinPiece;
        var minPause = bangla ? WhisperModels.Pause : MinPause;
        if (bangla && ChunkBanglaWhileTalking?.Invoke() == false) { _progressive = Task.CompletedTask; return; }
        _progressive = Task.Run(async () =>
        {
            while (true)
            {
                try { await Task.Delay(700, stop); }
                catch (OperationCanceledException) { return; }
                try
                {
                    var total = _audio.SampleCount;
                    if (total < ProgressiveAfter.TotalSeconds * PauseCutter.Rate) continue;
                    if (bangla ? !Languages!.IsInstalled(mode) : _engine.State != EngineState.Ready) continue;
                    if (total - _committed < (minPiece.TotalSeconds + 1) * PauseCutter.Rate) continue;
                    var window = _audio.Slice(_committed, total);
                    if (PauseCutter.FindCut(window, minPause, minPiece) is not { } cut) continue;
                    var text = bangla
                        ? (await Languages!.TranscribeAsync(window[..cut], mode, CueFrom(_committed), _lifetime.Token)).Text
                        : await _engine.DecodeAsync(window[..cut], _lifetime.Token);
                    if (!string.IsNullOrWhiteSpace(text)) _pieces.Add(text);
                    _committed += cut;
                    Log.Info("session", $"piece decoded while talking ({cut / (double)PauseCutter.Rate:F1} s)");
                }
                catch (OperationCanceledException) { return; }
                catch (Exception ex)
                {
                    // The final pass decodes everything not committed, so a
                    // failed piece costs time, never words.
                    Log.Warn("session", $"piece decode failed: {ex.GetType().Name}");
                    return;
                }
            }
        });
    }

    /// <summary>Stops background decoding and returns the pieces done so far
    /// plus where the undecoded tail starts.</summary>
    private async Task<(List<string> pieces, int committed)> FinishProgressiveAsync()
    {
        _progressiveStop?.Cancel();
        try { await _progressive; } catch { }
        return (new List<string>(_pieces), _committed);
    }

    /// <summary>Pastes the last dictation again (Ctrl+Alt+V).</summary>
    public async Task RepasteLastAsync()
    {
        var text = _lastPasted ?? _history.All().FirstOrDefault()?.Text;
        if (string.IsNullOrEmpty(text) || _paster is null) return;
        lock (_stateLock) { if (_phase != DictationPhase.Idle) return; }
        if (_hotkey is not null) await _hotkey.WaitForModifiersReleaseAsync(TimeSpan.FromSeconds(2));
        var result = _paster.Paste(text, _paster.CaptureTarget());
        Log.Info("session", $"re-paste result={result}");
    }

    /// <summary>The Mac's limit for voice notes.</summary>
    public static readonly TimeSpan MaxVoiceNote = TimeSpan.FromMinutes(15);

    /// <summary>
    /// Transcribes a voice note or audio file through the same model and
    /// text pipeline as dictation, in pieces cut at pauses so long notes stay
    /// complete. The text goes to history (and the caller puts it on the
    /// clipboard); nothing is typed anywhere.
    /// </summary>
    public async Task<TranscriptEntry?> TranscribeFileAsync(string path, IProgress<string>? progress, CancellationToken ct)
    {
        progress?.Report($"Reading {Path.GetFileName(path)}…");
        var samples = await AudioFileDecoder.DecodeAsync(path, ct);
        var seconds = samples.Length / 16000.0;
        if (seconds > MaxVoiceNote.TotalSeconds)
            throw new InvalidOperationException("That recording is longer than 15 minutes.");
        Cleanup?.WarmUp();
        // Voice notes use the chosen language mode too.
        var mode = Language?.Invoke() ?? LanguageMode.English;
        var bangla = mode.UsesWhisper() && Languages is not null;
        if (bangla)
        {
            if (!Languages!.IsInstalled(mode)) progress?.Report($"Downloading the {mode.Label()} model…");
            await Languages.EnsureReadyAsync(mode, ct);
        }
        else await _engine.EnsureReadyAsync(ct);
        var pieces = PauseCutter.Split(samples, TimeSpan.FromSeconds(25));
        var texts = new List<string>();
        for (var i = 0; i < pieces.Count; i++)
        {
            progress?.Report(pieces.Count > 1 ? $"Transcribing… {100 * i / pieces.Count}%" : "Transcribing…");
            var (start, end) = pieces[i];
            var t = bangla
                ? (await Languages!.TranscribeAsync(samples[start..end], mode, null, ct)).Text
                : await _engine.DecodeAsync(samples[start..end], ct);
            if (!string.IsNullOrWhiteSpace(t)) texts.Add(t);
        }
        var options = (TextOptions?.Invoke() ?? new TextContext()) with { App = AppKind.Other, Romanize = mode.Romanizes() };
        var processed = await TextPipeline.ProcessAsync(string.Join(" ", texts), _dictionary, options,
            SessionCleanup.Step(Cleanup, options, SessionCleanup.VoiceNoteBudget, "voicenote"), ct);
        if (processed.IsEmpty) return null;
        var entry = new TranscriptEntry(DateTimeOffset.Now, processed.Text, processed.Corrections, DictationSource.File, seconds);
        try { _history.Add(entry); TranscriptAdded?.Invoke(entry); }
        catch (Exception ex) { Log.Warn("voicenote", $"history write failed: {ex.GetType().Name}"); }
        Log.Info("voicenote", $"transcribed {seconds:F0} s in {pieces.Count} piece(s)");
        return entry;
    }

    /// <summary>History records the text, and the audio only when the user
    /// chose to keep recordings.</summary>
    private void Record(string text, IReadOnlyList<AppliedCorrection> corrections, double seconds, float[] samples)
    {
        try
        {
            var at = DateTimeOffset.Now;
            var audio = KeepRecordings?.Invoke() == true ? _history.Recordings.Save(samples, at) : null;
            var entry = new TranscriptEntry(at, text, corrections, _sessionSource, seconds, audio);
            _history.Add(entry);
            TranscriptAdded?.Invoke(entry);
        }
        catch (Exception ex)
        {
            // History is a convenience; losing an entry must never lose the paste.
            Log.Warn("session", $"history write failed: {ex.GetType().Name}");
        }
    }

    private static string Friendly(Exception ex) => ex switch
    {
        MicUnavailableException m => m.Message,
        FeatureUnavailableException f => f.Message,
        HttpRequestException => "Could not reach the model server. Check your internet connection and retry.",
        InvalidOperationException ioe when ex.Message.Contains("HTTP") => ex.Message,
        _ => "Dictation failed this time. Try again.",
    };

    private void Finish(DictationPhase phase)
    {
        _hotkey?.ResetChord();
        lock (_stateLock)
        {
            _phase = phase;
            if (phase == DictationPhase.Idle)
                RecordingStartedAt = null;
            RaisePhase(phase);
            PublishStatus();
        }
    }

    private void RaisePhase(DictationPhase phase)
    {
        try { PhaseChanged?.Invoke(phase); } catch (Exception ex) { Log.Warn("session", $"phase handler error: {ex.GetType().Name}"); }
    }

    private void SetError(string? message)
    {
        if (message is not null) Sounds.Play(Sfx.Error);
        _lastError = message;
        if (message is not null)
            StatusChanged?.Invoke(Snapshot());
    }

    public AgentStatus Snapshot()
    {
        var pct = 0;
        if (!_engine.ModelOnDisk())
        {
            // Best-effort live percent while downloading.
            pct = _downloadPercent;
        }
        return new AgentStatus(_phase, _engine.State, pct, _engine.ModelOnDisk(), _lastError);
    }

    private volatile bool _publishScheduled;

    private void PublishStatus()
    {
        if (_publishScheduled) return;
        _publishScheduled = true;
        Task.Delay(50).ContinueWith(_ =>
        {
            _publishScheduled = false;
            StatusChanged?.Invoke(Snapshot());
        });
    }

    /// <summary>Lets the downloader feed live percentages into status.</summary>
    public void ReportDownloadProgress(int percent)
    {
        Interlocked.Exchange(ref _downloadPercent, percent);
        PublishStatus();
    }

    public void Dispose()
    {
        _lifetime.Cancel();
        try { _inFlight.Wait(1500); } catch { }
        _audio.Dispose();
        _lifetime.Dispose();
    }
}

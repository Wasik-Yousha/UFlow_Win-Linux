using UFlow.Core;
using UFlow.Core.Bangla;
using UFlow.Core.Speech;
using UFlow.Platform;

namespace UFlow;

/// <summary>
/// Test switches, like the Mac's `--transcribe`: run audio through the same
/// engine and dictionary pass as a live dictation, from a terminal.
///   UFlow --transcribe file.wav …   (16-bit PCM WAV, any rate, mono or stereo)
///   UFlow --record-test 5            (5 s from the real microphone)
/// The words are printed, because the person running this asked for them.
/// </summary>
internal static class DevCommands
{
    public static async Task<int> TranscribeAsync(IEnumerable<string> files)
    {
        var (engine, dict) = await ReadyAsync();
        foreach (var f in files)
        {
            var samples = await UFlow.Core.Audio.AudioFileDecoder.DecodeAsync(f, CancellationToken.None);
            await Decode(engine, dict, samples, Path.GetFileName(f));
        }
        return 0;
    }

    /// <summary>
    /// <c>UFlow --transcribe-lang &lt;mode&gt; file…</c>: audio files through the
    /// chosen language mode's models, routing and text pipeline (romanized for
    /// Banglish), as a live dictation would be. Prints the text, how each piece
    /// was routed, and the timing. Opens no window. Modes: english, auto,
    /// banglish, bangla, banglaOnly. Downloads the mode's model if needed.
    /// </summary>
    public static async Task<int> TranscribeLangAsync(IReadOnlyList<string> args)
    {
        var mode = args.Count > 0 ? UFlow.Core.Bangla.LanguageModes.Parse(args[0]) : null;
        if (mode is not { } m || args.Count < 2)
        {
            Console.Error.WriteLine("usage: UFlow --transcribe-lang <english|auto|banglish|bangla|banglaOnly> <audio files…>");
            return 2;
        }
        var (engine, dict) = await ReadyAsync();
        var paths = AppPaths.CreateDefault();
        using var lang = new LanguageTranscriber(engine, LanguageTranscriber.ModelDir(paths));
        if (lang.EngineFor(m) is { } whisper)
        {
            if (!whisper.ModelOnDisk())
            {
                Console.WriteLine($"downloading the {m.Label()} model ({whisper.Model.SizeLabel})…");
                var last = -1;
                whisper.DownloadProgress += p => { if (p.Percent / 10 != last) { last = p.Percent / 10; Console.WriteLine($"  {p.Percent}%"); } };
            }
            var t0 = DateTime.UtcNow;
            await whisper.EnsureReadyAsync(CancellationToken.None);
            Console.WriteLine($"{whisper.Model.FileName} loaded in {(DateTime.UtcNow - t0).TotalSeconds:F1} s; {WhisperEngine.Threads} threads");
        }
        Console.WriteLine($"mode: {m.Label()}");
        foreach (var f in args.Skip(1))
        {
            var samples = await UFlow.Core.Audio.AudioFileDecoder.DecodeAsync(f, CancellationToken.None);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var result = await lang.TranscribeAsync(samples, m, null, CancellationToken.None);
            var ms = sw.ElapsedMilliseconds;
            var processed = UFlow.Core.Text.TextPipeline.Process(result.Text, dict,
                new UFlow.Core.Text.TextContext { Romanize = m.Romanizes(), FormatForApp = false });
            var seconds = samples.Length / 16000.0;
            Console.WriteLine($"[{Path.GetFileName(f)}] {seconds:F1} s audio → {ms} ms ({ms / 1000.0 / Math.Max(seconds, 0.001):F2}× real time) · {string.Join(", ", result.Trace)}");
            Console.WriteLine($"  {processed.Text}");
        }
        return 0;
    }

    public static async Task<int> RecordTestAsync(double seconds)
    {
        var (engine, dict) = await ReadyAsync();
        using var mic = PlatformServices.CreateAudioCapture();
        var peak = 0f;
        mic.LevelChanged += l => peak = Math.Max(peak, l);
        var t0 = DateTime.UtcNow;
        mic.Start();
        Console.WriteLine($"mic open in {(DateTime.UtcNow - t0).TotalMilliseconds:F0} ms. Talk for {seconds:F0} s…");
        await Task.Delay(TimeSpan.FromSeconds(seconds));
        var samples = mic.Stop();
        Console.WriteLine($"captured {samples.Length / 16000.0:F1} s, peak level {peak:F2}");
        await Decode(engine, dict, samples, "mic");
        return 0;
    }

    /// <summary>
    /// Plays a WAV through the real SessionController in real time, as if it
    /// came from the mic (window-started, so nothing is pasted), and reports
    /// how long the text took after "stop" — the number that matters.
    /// </summary>
    public static async Task<int> SimulateAsync(string file)
    {
        var (engine, dict) = await ReadyAsync();
        var samples = UFlow.Core.Audio.Wav16k.Read(file);
        var root = Directory.CreateTempSubdirectory("uflow-sim").FullName;
        var history = new HistoryStore(Path.Combine(root, "history.json"));
        var fake = new FakeCapture(samples);
        using var session = new SessionController(engine, dict, history, fake, injector: null);
        var done = new TaskCompletionSource<TranscriptEntry>();
        session.TranscriptAdded += e => done.TrySetResult(e);

        session.ToggleNow(DictationSource.Window);
        await Task.Delay(TimeSpan.FromSeconds(samples.Length / 16000.0));
        var stoppedAt = DateTime.UtcNow;
        session.ToggleNow(DictationSource.Window);
        var entry = await done.Task.WaitAsync(TimeSpan.FromMinutes(2));
        Console.WriteLine($"{samples.Length / 16000.0:F1} s of speech; text ready {(DateTime.UtcNow - stoppedAt).TotalMilliseconds:F0} ms after stop");
        Console.WriteLine($"  {entry.Text}");
        return 0;
    }

    private sealed class FakeCapture : UFlow.Core.Audio.IAudioCapture
    {
        private readonly float[] _source;
        private readonly UFlow.Core.Audio.SampleBuffer _buf = new();
        private DateTime _start;
        private Timer? _timer;
        private int _fed;
        public FakeCapture(float[] source) => _source = source;
        public bool IsRecording { get; private set; }
        public int SampleCount => _buf.Count;
        public float[] Slice(int start, int end) => _buf.Slice(start, end);
        public event Action<float>? LevelChanged { add { } remove { } }
        public void Start()
        {
            _buf.Clear(); _fed = 0; _start = DateTime.UtcNow; IsRecording = true;
            _timer = new Timer(_ => Feed(), null, 0, 20);
        }
        private void Feed()
        {
            lock (_buf)
            {
                var due = Math.Min(_source.Length, (int)((DateTime.UtcNow - _start).TotalSeconds * 16000));
                if (due > _fed) { _buf.Append(_source.AsSpan(_fed, due - _fed)); _fed = due; }
            }
        }
        public float[] Stop()
        {
            _timer?.Dispose(); Feed(); IsRecording = false;
            return _buf.ToArray();
        }
        public void Dispose() => _timer?.Dispose();
    }

    private static async Task<(ParakeetEngine, DictionaryService)> ReadyAsync()
    {
        var paths = AppPaths.CreateDefault();
        paths.EnsureDirectories();
        var engine = new ParakeetEngine(paths.ParakeetDir);
        if (!engine.ModelOnDisk())
        {
            Console.WriteLine($"downloading the speech model (~{ModelManifest.TotalBytes / 1_000_000} MB)…");
            var dl = new FirstRunModelDownloader(paths.ParakeetDir);
            var last = -1;
            dl.Progress += p => { if (p.Percent / 10 != last) { last = p.Percent / 10; Console.WriteLine($"  {p.Percent}%"); } };
            await dl.EnsureModelAsync(CancellationToken.None);
        }
        var t0 = DateTime.UtcNow;
        await engine.EnsureReadyAsync(CancellationToken.None);
        Console.WriteLine($"model loaded in {(DateTime.UtcNow - t0).TotalSeconds:F1} s");
        return (engine, new DictionaryService(paths.DictionaryFile));
    }

    private static async Task Decode(ParakeetEngine engine, DictionaryService dict, float[] samples, string label)
    {
        var t0 = DateTime.UtcNow;
        var text = await engine.DecodeAsync(samples, CancellationToken.None);
        var ms = (DateTime.UtcNow - t0).TotalMilliseconds;
        var (corrected, fixes) = dict.Correct(text ?? "");
        Console.WriteLine($"[{label}] {samples.Length / 16000.0:F1} s audio → {ms:F0} ms decode");
        Console.WriteLine($"  {corrected}");
        foreach (var c in fixes) Console.WriteLine($"  corrected: {c}");
    }
}


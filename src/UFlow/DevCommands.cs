using UFlow.Core;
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
            var samples = Wav.Read16kMono(f);
            await Decode(engine, dict, samples, Path.GetFileName(f));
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
        var samples = Wav.Read16kMono(file);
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

/// <summary>Minimal PCM16 WAV reader, downmixed and linearly resampled to 16 kHz.</summary>
internal static class Wav
{
    public static float[] Read16kMono(string path)
    {
        using var r = new BinaryReader(File.OpenRead(path));
        if (new string(r.ReadChars(4)) != "RIFF") throw new InvalidDataException("not a WAV file");
        r.ReadInt32();
        if (new string(r.ReadChars(4)) != "WAVE") throw new InvalidDataException("not a WAV file");
        int channels = 1, rate = 16000, bits = 16;
        while (r.BaseStream.Position < r.BaseStream.Length)
        {
            var id = new string(r.ReadChars(4));
            var size = r.ReadInt32();
            if (id == "fmt ")
            {
                var fmt = r.ReadInt16(); channels = r.ReadInt16(); rate = r.ReadInt32();
                r.ReadInt32(); r.ReadInt16(); bits = r.ReadInt16();
                if (fmt != 1 || bits != 16) throw new InvalidDataException("only 16-bit PCM WAV");
                r.BaseStream.Seek(size - 16, SeekOrigin.Current);
            }
            else if (id == "data")
            {
                var frames = size / (2 * channels);
                var mono = new float[frames];
                for (var i = 0; i < frames; i++)
                {
                    float sum = 0;
                    for (var c = 0; c < channels; c++) sum += r.ReadInt16() / 32768f;
                    mono[i] = sum / channels;
                }
                if (rate == 16000) return mono;
                var outLen = (int)((long)frames * 16000 / rate);
                var res = new float[outLen];
                for (var i = 0; i < outLen; i++)
                {
                    var src = i * (double)rate / 16000;
                    var j = (int)src; var f = (float)(src - j);
                    res[i] = j + 1 < frames ? mono[j] * (1 - f) + mono[j + 1] * f : mono[Math.Min(j, frames - 1)];
                }
                return res;
            }
            else r.BaseStream.Seek(size, SeekOrigin.Current);
        }
        throw new InvalidDataException("WAV has no data chunk");
    }
}

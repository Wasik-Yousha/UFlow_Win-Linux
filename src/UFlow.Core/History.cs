using System.Text.Json;
using System.Text.Json.Serialization;

namespace UFlow.Core;

/// <summary>Where a dictation was started from — it decides what happens to the text.</summary>
public enum DictationSource
{
    /// <summary>Hotkey, from another app: the text is pasted where the cursor was.</summary>
    Hotkey,
    /// <summary>The UFlow window itself: pasting into ourselves is useless, so
    /// the text only lands in history.</summary>
    Window,
    /// <summary>A voice note or other audio file: history and the clipboard.</summary>
    File,
}

/// <summary>One finished dictation, as the history shows it.</summary>
public sealed record TranscriptEntry(
    DateTimeOffset At,
    string Text,
    IReadOnlyList<AppliedCorrection> Corrections,
    DictationSource Source,
    double Seconds,
    string? AudioFile = null,
    string? CorrectedText = null)
{
    /// <summary>What the history shows and copies: the user's own correction
    /// ("Correct text…") when there is one, else the transcript.</summary>
    [JsonIgnore]
    public string DisplayText => CorrectedText ?? Text;

    [JsonIgnore]
    public bool WasCorrected => Corrections.Count > 0;

    /// <summary>Reads as "claude-code → Claude Code ×2" in the history row.</summary>
    [JsonIgnore]
    public string CorrectionSummary => string.Join(", ", Corrections.Select(c =>
        c.Count > 1 ? $"{c.Heard} → {c.Written} ×{c.Count}" : $"{c.Heard} → {c.Written}"));
}

/// <summary>
/// Local, plain-JSON transcript history. Nothing leaves the machine; the file
/// is the user's, deletable at any time. Newest first, capped so a year of
/// dictation cannot grow without bound.
/// </summary>
public sealed class HistoryStore
{
    public const int MaxEntries = 1000;

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly string _path;
    private readonly object _gate = new();
    private List<TranscriptEntry>? _cache;

    public HistoryStore(string path)
    {
        _path = path;
        Recordings = new Recordings(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, "recordings"));
    }

    /// <summary>The audio kept with entries ("Keep recordings").</summary>
    public Recordings Recordings { get; }

    /// <summary>Newest first. A corrupt or partial file yields an empty history
    /// rather than taking the app down — the transcripts are not worth a crash.</summary>
    public IReadOnlyList<TranscriptEntry> All()
    {
        lock (_gate)
        {
            if (_cache is not null) return _cache;
            try
            {
                _cache = File.Exists(_path)
                    ? JsonSerializer.Deserialize<List<TranscriptEntry>>(
                        File.ReadAllText(_path), Json) ?? []
                    : [];
            }
            catch (Exception ex)
            {
                Log.Warn("history", $"unreadable ({ex.GetType().Name}); starting empty");
                _cache = [];
            }
            return _cache;
        }
    }

    public void Add(TranscriptEntry entry)
    {
        lock (_gate)
        {
            var list = new List<TranscriptEntry>(All());
            list.Insert(0, entry);
            if (list.Count > MaxEntries)
            {
                foreach (var old in list.Skip(MaxEntries)) Recordings.Delete(old.AudioFile);
                list.RemoveRange(MaxEntries, list.Count - MaxEntries);
            }
            Write(list);
        }
    }

    public void Remove(TranscriptEntry entry)
    {
        lock (_gate)
        {
            var list = new List<TranscriptEntry>(All());
            if (list.Remove(entry))
            {
                Recordings.Delete(entry.AudioFile);
                Write(list);
            }
        }
    }

    /// <summary>"Correct text…": null, blank or the transcript itself clears it.
    /// Returns the updated entry, or null if it is no longer in the history.</summary>
    public TranscriptEntry? SetCorrection(TranscriptEntry entry, string? text)
    {
        lock (_gate)
        {
            var list = new List<TranscriptEntry>(All());
            var i = list.IndexOf(entry);
            if (i < 0) return null;
            var t = text?.Trim();
            var updated = entry with { CorrectedText = string.IsNullOrEmpty(t) || t == entry.Text ? null : t };
            list[i] = updated;
            Write(list);
            return updated;
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            foreach (var e in All()) Recordings.Delete(e.AudioFile);
            Write([]);
        }
    }

    private void Write(List<TranscriptEntry> list)
    {
        _cache = list;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            // Write-then-replace: a crash mid-write must not shred the history.
            var tmp = _path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(list, Json));
            File.Move(tmp, _path, overwrite: true);
        }
        catch (Exception ex)
        {
            Log.Warn("history", $"save failed: {ex.GetType().Name}");
        }
    }
}

/// <summary>
/// Holds the compiled dictionary and rebuilds it when the file changes on disk,
/// so editing dictionary.txt in an editor takes effect without a restart.
///
/// The staleness check is a timestamp comparison done at the point of use
/// (once per dictation), which is cheaper and less racy than a watcher.
/// </summary>
public sealed class DictionaryService
{
    private readonly string _path;
    private readonly object _gate = new();
    private DateTime _loadedStamp = DateTime.MinValue;
    private long _loadedLength = -1;
    private CorrectionEngine.Ruleset _ruleset = CorrectionEngine.Empty;
    private IReadOnlyList<DictionaryEntry> _entries = [];

    public DictionaryService(string path) => _path = path;

    public string Path => _path;

    public IReadOnlyList<DictionaryEntry> Entries
    {
        get { lock (_gate) { Refresh(); return _entries; } }
    }

    /// <summary>Applies the current dictionary, reloading it first if the file moved on.</summary>
    public (string Text, IReadOnlyList<AppliedCorrection> Corrections) Correct(string text)
    {
        CorrectionEngine.Ruleset rules;
        lock (_gate) { Refresh(); rules = _ruleset; }
        return CorrectionEngine.Apply(rules, text);
    }

    public void Save(IEnumerable<DictionaryEntry> entries)
    {
        lock (_gate)
        {
            DictionaryStore.Save(_path, entries);
            _loadedStamp = DateTime.MinValue; // force a reload from what we wrote
            Refresh();
        }
    }

    private void Refresh()
    {
        try
        {
            var info = new FileInfo(_path);
            if (!info.Exists)
            {
                if (_loadedLength == -1) return; // already empty; nothing to do
                _entries = [];
                _ruleset = CorrectionEngine.Empty;
                _loadedLength = -1;
                _loadedStamp = DateTime.MinValue;
                return;
            }
            // Length as well as timestamp: same-second edits are common in editors.
            if (info.LastWriteTimeUtc == _loadedStamp && info.Length == _loadedLength) return;

            _entries = DictionaryStore.Parse(File.ReadAllText(_path));
            _ruleset = CorrectionEngine.Build(_entries);
            _loadedStamp = info.LastWriteTimeUtc;
            _loadedLength = info.Length;
            Log.Info("dictionary", $"loaded {_entries.Count} entr{(_entries.Count == 1 ? "y" : "ies")}");
        }
        catch (Exception ex)
        {
            // A locked or half-written file just means we keep the previous rules.
            Log.Warn("dictionary", $"reload failed: {ex.GetType().Name}");
        }
    }
}

using UFlow.Core;
using Xunit;

namespace UFlow.Tests;

public class RecordingsTests
{
    private static string TempDir()
    {
        var d = Path.Combine(Path.GetTempPath(), "uflow-rec-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(d);
        return d;
    }

    [Fact]
    public void Wav_header_is_16k_mono_16bit()
    {
        var wav = Recordings.Wav(new float[] { 0f, 1f, -1f });
        Assert.Equal(44 + 6, wav.Length);
        Assert.Equal("RIFF", System.Text.Encoding.ASCII.GetString(wav, 0, 4));
        Assert.Equal(16000, BitConverter.ToInt32(wav, 24));
        Assert.Equal(1, BitConverter.ToInt16(wav, 22));
        Assert.Equal(short.MaxValue, BitConverter.ToInt16(wav, 46));
        Assert.Equal(-short.MaxValue, BitConverter.ToInt16(wav, 48));
    }

    [Fact]
    public void Deleting_an_entry_deletes_its_recording_and_correction_round_trips()
    {
        var dir = TempDir();
        try
        {
            var history = new HistoryStore(Path.Combine(dir, "history.json"));
            var name = history.Recordings.Save(new float[1600], DateTimeOffset.Now);
            Assert.NotNull(name);
            var entry = new TranscriptEntry(DateTimeOffset.Now, "hello", [], DictationSource.Hotkey, 0.1, name);
            history.Add(entry);
            Assert.Equal(1, history.Recordings.Count);

            var fixedEntry = history.SetCorrection(entry, "  hello there ");
            Assert.Equal("hello there", fixedEntry!.DisplayText);
            Assert.Null(history.SetCorrection(fixedEntry, "hello")!.CorrectedText);

            var reloaded = new HistoryStore(Path.Combine(dir, "history.json")).All().Single();
            Assert.Equal(name, reloaded.AudioFile);

            history.Remove(history.All().Single());
            Assert.Equal(0, history.Recordings.Count);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Names_with_separators_are_never_resolved()
    {
        var r = new Recordings(TempDir());
        Assert.Null(r.PathOf("../history.json"));
        Assert.Null(r.PathOf(null));
    }
}

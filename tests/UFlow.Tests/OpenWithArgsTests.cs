using Xunit;

namespace UFlow.Tests;

public class OpenWithArgsTests
{
    [Fact]
    public void Only_existing_audio_files_are_taken_and_made_absolute()
    {
        var dir = Path.Combine(Path.GetTempPath(), "uflow-args-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var note = Path.Combine(dir, "note.OPUS");
            var text = Path.Combine(dir, "notes.txt");
            File.WriteAllBytes(note, [0]);
            File.WriteAllText(text, "x");
            var uri = new Uri(note).AbsoluteUri;

            var got = UFlow.Platform.OpenWith.AudioArgs(["--autostart", note, text, Path.Combine(dir, "missing.mp3"), uri]);

            Assert.Equal([note, note], got);
        }
        finally { Directory.Delete(dir, true); }
    }
}

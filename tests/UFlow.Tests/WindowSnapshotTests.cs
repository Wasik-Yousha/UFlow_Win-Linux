using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using UFlow.Core;
using UFlow.Core.Speech;
using UFlow.UI;
using Xunit;

namespace UFlow.Tests;

/// <summary>Renders the main window for a visual check against
/// reference/macos/window-*.png when UFLOW_SNAPSHOT_DIR is set.</summary>
public class WindowSnapshotTests
{
    private static string? SnapshotDir =>
        Environment.GetEnvironmentVariable("UFLOW_SNAPSHOT_DIR") is { Length: > 0 } dir ? dir : null;

    /// <summary>History and dictionary seeded like the Mac's reference shots:
    /// a corrected dictation, a user-corrected one with a kept recording, a
    /// voice note, and one entry of each dictionary kind.</summary>
    internal static (MainWindow Window, AppPaths Paths, HistoryStore History, DictionaryService Dictionary)
        Seeded(IWindowHost? host = null)
    {
        var root = Directory.CreateTempSubdirectory("uflow-snap").FullName;
        var paths = new AppPaths(root);
        paths.EnsureDirectories();
        var history = new HistoryStore(paths.HistoryFile);
        history.Add(new TranscriptEntry(DateTimeOffset.Now.AddMinutes(-9),
            "Okay testing this now with a voice note from WhatsApp. I'm just going to keep talking so we can really test the speed of the model on a longer recording.",
            Array.Empty<AppliedCorrection>(), DictationSource.File, 11.9));
        history.Add(new TranscriptEntry(DateTimeOffset.Now.AddMinutes(-3),
            "Let's ship the Linux build on Friday and send the notes to the team.",
            Array.Empty<AppliedCorrection>(), DictationSource.Hotkey, 4.2,
            AudioFile: "take.wav", CorrectedText: "Let's ship the Linux build on Friday and send the notes to the whole team."));
        history.Add(new TranscriptEntry(DateTimeOffset.Now.AddMinutes(-1),
            "Okay, testing this now by saying the word Claude Code, let's see if it will actually correctly transcribe Claude Code.",
            new[] { new AppliedCorrection("claude-code", "Claude Code", 2) }, DictationSource.Hotkey, 3.1));
        var dict = new DictionaryService(paths.DictionaryFile);
        dict.Save([
            new DictionaryEntry(DictionaryKind.Fix, "Vercell", "Vercel"),
            new DictionaryEntry(DictionaryKind.Term, "Murmur"),
            new DictionaryEntry(DictionaryKind.Term, "Parakeet"),
            new DictionaryEntry(DictionaryKind.Shortcut, "my address", "12 Lake Road\nDhaka 1212"),
            new DictionaryEntry(DictionaryKind.Term, "Wispr Flow", IsEnabled: false),
            new DictionaryEntry(DictionaryKind.Term, "Anthropic"),
            new DictionaryEntry(DictionaryKind.Fix, "cloud code", "Claude Code"),
        ]);
        var w = new MainWindow(new SessionController(new ParakeetEngine(paths.ParakeetDir), dict, history),
            history, dict, paths, new MemorySettingsHost(), host);
        return (w, paths, history, dict);
    }

    internal static void Save(MainWindow w, string name)
    {
        // The headless capture returns the frame before the latest change.
        w.CaptureRenderedFrame();
        var frame = w.CaptureRenderedFrame();
        Assert.NotNull(frame);
        if (SnapshotDir is { } dir) frame!.Save(Path.Combine(dir, name));
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void MainWindowSnapshot(bool dark)
    {
        Tok.IsDark = dark;
        try
        {
            var (w, _, _, _) = Seeded();
            w.Show();
            Save(w, $"window-{(dark ? "dark" : "light")}.png");
        }
        finally { Tok.IsDark = false; }
    }

    /// <summary>Both pages at the Mac reference size (1020×721), for a
    /// side-by-side with docs/window-*.png and docs/dictionary.png.</summary>
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void PagesAtReferenceSize(bool dark)
    {
        Tok.IsDark = dark;
        try
        {
            var theme = dark ? "dark" : "light";
            var (w, _, _, _) = Seeded();
            w.Width = 1020;
            w.Height = 721;
            w.Show();
            Save(w, $"transcriptions-{theme}.png");
            w.ShowDictionary();
            Save(w, $"dictionary-{theme}.png");
        }
        finally { Tok.IsDark = false; }
    }
}

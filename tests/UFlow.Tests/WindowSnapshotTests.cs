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
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void MainWindowSnapshot(bool dark)
    {
        Tok.IsDark = dark;
        var root = Directory.CreateTempSubdirectory("uflow-snap").FullName;
        var paths = new AppPaths(root);
        paths.EnsureDirectories();
        var history = new HistoryStore(paths.HistoryFile);
        history.Add(new TranscriptEntry(DateTimeOffset.Now.AddMinutes(-3),
            "Let's ship the Linux build on Friday and send the notes to the team.",
            Array.Empty<AppliedCorrection>(), DictationSource.Hotkey, 4.2));
        history.Add(new TranscriptEntry(DateTimeOffset.Now.AddMinutes(-1),
            "Claude Code fixed the paste bug in the terminal.",
            new[] { new AppliedCorrection("cloud code", "Claude Code", 1) }, DictationSource.Hotkey, 3.1));
        var dict = new DictionaryService(paths.DictionaryFile);
        var w = new MainWindow(new SessionController(new ParakeetEngine(paths.ParakeetDir), dict, history),
            history, dict, paths);
        w.Show();
        var frame = w.CaptureRenderedFrame();
        Assert.NotNull(frame);
        if (Environment.GetEnvironmentVariable("UFLOW_SNAPSHOT_DIR") is { Length: > 0 } dir)
            frame!.Save(Path.Combine(dir, $"window-{(dark ? "dark" : "light")}.png"));
    }
}

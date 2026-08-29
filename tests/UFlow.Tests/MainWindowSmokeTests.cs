using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using UFlow.Core;
using UFlow.Core.Speech;
using UFlow.UI;
using Xunit;

namespace UFlow.Tests;

/// <summary>
/// The window is built in code, so a bad brush, a re-parented control or a
/// mistyped grid spec is a runtime crash, not a compile error. These construct
/// the real window in both appearances and drive the tabs — the cheapest thing
/// that fails if the boombox UI is broken.
/// </summary>
public class MainWindowSmokeTests
{
    private static MainWindow Build(string root)
    {
        var paths = new AppPaths(root);
        paths.EnsureDirectories();
        return new MainWindow(
            new SessionController(
                new ParakeetEngine(paths.ParakeetDir),
                new DictionaryService(paths.DictionaryFile),
                new HistoryStore(paths.HistoryFile)),
            new HistoryStore(paths.HistoryFile),
            new DictionaryService(paths.DictionaryFile),
            paths);
    }

    private static string TempRoot() =>
        Directory.CreateTempSubdirectory("uflow-ui-test").FullName;

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void WindowConstructsInBothAppearances(bool dark)
    {
        Tok.IsDark = dark;
        var w = Build(TempRoot());
        w.Show();
        // Constructing is not enough: the VU meter, the seven-segment counter
        // and the deck all draw in Render, so force a real frame.
        Assert.NotNull(w.CaptureRenderedFrame());
    }

    [AvaloniaFact]
    public void RendersHistoryAndDictionaryContent()
    {
        var root = TempRoot();
        var paths = new AppPaths(root);
        paths.EnsureDirectories();

        DictionaryStore.Save(paths.DictionaryFile, [
            new DictionaryEntry(DictionaryKind.Fix, "cloud code", "Claude Code"),
            new DictionaryEntry(DictionaryKind.Term, "Anthropic"),
        ]);
        new HistoryStore(paths.HistoryFile).Add(new TranscriptEntry(
            DateTimeOffset.Now, "Testing Claude Code.",
            [new AppliedCorrection("cloud code", "Claude Code", 2)],
            DictationSource.Hotkey, 1.5));

        var w = Build(root);
        w.Show();                                    // transcriptions: one corrected row
        Assert.NotNull(w.CaptureRenderedFrame());
        w.ShowDictionary();                          // dictionary: two entries
        Assert.NotNull(w.CaptureRenderedFrame());
    }
}

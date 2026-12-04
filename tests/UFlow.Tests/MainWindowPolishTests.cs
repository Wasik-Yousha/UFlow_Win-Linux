using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using UFlow.Core;
using UFlow.Core.Speech;
using UFlow.UI;
using UFlow.UI.Deck;
using Xunit;

namespace UFlow.Tests;

/// <summary>
/// The main window against the Mac's: nothing clips at the minimum size, the
/// row menu and Correct text… work on what the row shows, the dictionary
/// editor adds every kind, drops reach the agent, and the update strip comes
/// and goes with the updater. Set UFLOW_SNAPSHOT_DIR to keep the PNGs.
/// </summary>
public class MainWindowPolishTests
{
    private sealed class FakeHost : IWindowHost
    {
        public string? AvailableUpdate { get; set; }
        public event Action<string>? UpdateAvailable;
        public event Action<string>? UpdateStatus;
        public int Installs;
        public readonly List<string> Transcribed = [];

        public void Announce(string v) { AvailableUpdate = v; UpdateAvailable?.Invoke(v); }
        public void Status(string s) => UpdateStatus?.Invoke(s);
        public void InstallUpdate() => Installs++;

        public Task TranscribeFilesAsync(IReadOnlyList<string> paths)
        {
            Transcribed.AddRange(paths);
            return Task.CompletedTask;
        }
    }

    private static T Named<T>(Window w, string name) where T : Control =>
        w.GetVisualDescendants().OfType<T>().First(c => c.Name == name);

    private static IEnumerable<T> AllNamed<T>(Window w, string name) where T : Control =>
        w.GetVisualDescendants().OfType<T>().Where(c => c.Name == name && c.IsEffectivelyVisible);

    private static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void Click(MenuItem m) => m.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

    private static MenuItem? MenuItemNamed(Button b, string name) =>
        ((MenuFlyout)b.Flyout!).Items.OfType<MenuItem>().FirstOrDefault(i => i.Name == name);

    private static void Theme(bool dark, Action body)
    {
        Tok.IsDark = dark;
        try { body(); }
        finally { Tok.IsDark = false; }
    }

    private static string T(bool dark) => dark ? "dark" : "light";

    /// <summary>Every visible label shows in full (unless it trims on
    /// purpose), and every key sits inside the module it belongs to.</summary>
    private static void AssertNothingClips(Window w, string where)
    {
        foreach (var tb in w.GetVisualDescendants().OfType<TextBlock>())
        {
            if (!tb.IsEffectivelyVisible || tb.Bounds.Width <= 0 || string.IsNullOrEmpty(tb.Text)) continue;
            if (tb.TextTrimming != Avalonia.Media.TextTrimming.None || tb.TextWrapping != Avalonia.Media.TextWrapping.NoWrap) continue;
            if (tb.GetVisualAncestors().OfType<TextBox>().Any()) continue;
            Assert.True(tb.TextLayout.WidthIncludingTrailingWhitespace <= tb.Bounds.Width + 1,
                $"{where}: \"{tb.Text}\" needs {tb.TextLayout.WidthIncludingTrailingWhitespace:0.#} but has {tb.Bounds.Width:0.#}");
        }

        var client = new Rect(w.ClientSize);
        foreach (var c in w.GetVisualDescendants().OfType<Control>().Where(c => c.Name is
                     "deck-record" or "deck-stop" or "settings-gear" or "filter" or "dict-add"
                     or "tab-transcriptions" or "tab-dictionary" or "footer-action"))
        {
            if (!c.IsEffectivelyVisible) continue;
            var r = new Rect(c.TranslatePoint(default, w)!.Value, c.Bounds.Size);
            Assert.True(client.Contains(r), $"{where}: {c.Name} at {r} is outside the window {client}");
        }

        // The transport keys stay inside their module's padding.
        var transport = Named<Border>(w, "module-transport");
        var inner = new Rect(transport.Bounds.Size).Deflate(new Thickness(Tok.W.Hairline));
        foreach (var key in new[] { "deck-record", "deck-stop" })
        {
            var k = Named<Control>(w, key);
            var r = new Rect(k.TranslatePoint(default, transport)!.Value, k.Bounds.Size);
            Assert.True(inner.Contains(r), $"{where}: {key} at {r} spills out of TRANSPORT {inner}");
        }
    }

    [AvaloniaTheory]
    [InlineData(false, 980, 620)]
    [InlineData(true, 980, 620)]
    [InlineData(false, 1020, 721)]
    [InlineData(true, 1400, 900)]
    public void NothingClipsAtOrAboveTheMinimumSize(bool dark, int width, int height) => Theme(dark, () =>
    {
        var (w, _, _, _) = WindowSnapshotTests.Seeded();
        w.Width = width;
        w.Height = height;
        w.Show();
        WindowSnapshotTests.Save(w, $"size{width}-transcriptions-{T(dark)}.png");
        AssertNothingClips(w, $"{width}x{height} transcriptions");
        w.ShowDictionary();
        WindowSnapshotTests.Save(w, $"size{width}-dictionary-{T(dark)}.png");
        AssertNothingClips(w, $"{width}x{height} dictionary");
    });

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void RowMenuAndCorrectTextActOnTheRow(bool dark) => Theme(dark, () =>
    {
        var (w, _, history, _) = WindowSnapshotTests.Seeded();
        w.Width = 1020;
        w.Height = 721;
        w.Show();
        w.CaptureRenderedFrame();

        // Rows show the user's correction where there is one.
        var texts = AllNamed<SelectableTextBlock>(w, "row-text").Select(t => t.Text).ToList();
        Assert.Contains("Let's ship the Linux build on Friday and send the notes to the whole team.", texts);

        // Show recording only where a recording was kept.
        var menus = AllNamed<Button>(w, "row-menu").ToList();
        Assert.Equal(3, menus.Count);
        Assert.Null(MenuItemNamed(menus[0], "menu-show-recording"));
        Assert.NotNull(MenuItemNamed(menus[1], "menu-show-recording"));
        Assert.Equal("Edit correction…", MenuItemNamed(menus[1], "menu-correct")!.Header);

        // Correct text… on the newest row.
        Click(MenuItemNamed(menus[0], "menu-correct")!);
        Assert.True(w.IsSheetOpen);
        Named<TextBox>(w, "correction-text").Text = "Okay, testing Claude Code.";
        WindowSnapshotTests.Save(w, $"correct-sheet-{T(dark)}.png");
        Click(Named<Button>(w, "correction-save"));
        Assert.False(w.IsSheetOpen);
        Assert.Equal("Okay, testing Claude Code.", history.All()[0].CorrectedText);
        Assert.Contains("Okay, testing Claude Code.",
            AllNamed<SelectableTextBlock>(w, "row-text").Select(t => t.Text));

        // Delete from the menu.
        Click(MenuItemNamed(AllNamed<Button>(w, "row-menu").Last(), "menu-delete")!);
        Assert.Equal(2, history.All().Count);
        Assert.Equal(2, AllNamed<Button>(w, "row-menu").Count());

        // Only corrected.
        w.Filter = MainWindow.TranscriptFilter.Corrected;
        Assert.Single(AllNamed<Button>(w, "row-menu"));
    });

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void DictionaryShowsKindsAndAddsAShortcut(bool dark) => Theme(dark, () =>
    {
        var (w, _, _, dict) = WindowSnapshotTests.Seeded();
        w.Width = 1020;
        w.Height = 721;
        w.Show();
        w.ShowDictionary();
        w.CaptureRenderedFrame();

        var tags = AllNamed<TextBlock>(w, "dict-kind").Select(t => t.Text).ToList();
        Assert.Contains("SHORTCUT", tags);
        Assert.Contains("FIX", tags);
        Assert.Contains("TERM", tags);

        Click(Named<Button>(w, "kind-shortcut"));
        Assert.Equal(["SHORTCUT"], AllNamed<TextBlock>(w, "dict-kind").Select(t => t.Text));
        Click(Named<Button>(w, "kind-all"));

        Click(Named<Button>(w, "dict-add"));
        Assert.True(w.IsSheetOpen);
        Click(Named<Button>(w, "editor-kind-shortcut"));
        Named<TextBox>(w, "editor-match").Text = "my email";
        Named<TextBox>(w, "editor-replacement").Text = "me@example.com\nSent by voice";
        WindowSnapshotTests.Save(w, $"entry-editor-{T(dark)}.png");
        Click(Named<Button>(w, "editor-save"));
        Assert.False(w.IsSheetOpen);
        Assert.Contains(dict.Entries, e => e is { Kind: DictionaryKind.Shortcut, Match: "my email" }
            && e.Written == "me@example.com\nSent by voice");

        // Edit keeps the entry's place in the file.
        var before = dict.Entries.Select(e => e.Match).ToList();
        Click(AllNamed<Button>(w, "dict-edit").First());
        Named<TextBox>(w, "editor-replacement").Text = "Vercel Inc";
        Click(Named<Button>(w, "editor-save"));
        Assert.Equal(before, dict.Entries.Select(e => e.Match));
        Assert.Equal("Vercel Inc", dict.Entries[0].Written);
    });

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void UpdateStripFollowsTheUpdater(bool dark) => Theme(dark, () =>
    {
        var host = new FakeHost();
        var (w, _, _, _) = WindowSnapshotTests.Seeded(host);
        w.Width = 1020;
        w.Height = 721;
        w.Show();
        Assert.False(w.IsUpdateStripVisible);

        host.Announce("9.9.9");
        Dispatcher.UIThread.RunJobs();
        Assert.True(w.IsUpdateStripVisible);
        WindowSnapshotTests.Save(w, $"update-strip-{T(dark)}.png");

        Click(Named<Button>(w, "update-now"));
        Assert.Equal(1, host.Installs);
        host.Status("Downloading update… 40%");
        Dispatcher.UIThread.RunJobs();
        Assert.True(w.IsUpdateStripVisible);

        // "Later" holds for that version only.
        var (w2, _, _, _) = WindowSnapshotTests.Seeded(host);
        w2.Show();
        Assert.True(w2.IsUpdateStripVisible); // already waiting when the window was built
        Click(Named<Button>(w2, "update-later"));
        Assert.False(w2.IsUpdateStripVisible);
        host.Announce("9.9.9");
        Dispatcher.UIThread.RunJobs();
        Assert.False(w2.IsUpdateStripVisible);
        host.Announce("9.9.10");
        Dispatcher.UIThread.RunJobs();
        Assert.True(w2.IsUpdateStripVisible);
        w2.CloseForQuit();
    });

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void DroppedAudioGoesToTheAgent(bool dark) => Theme(dark, () =>
    {
        var host = new FakeHost();
        var (w, _, _, _) = WindowSnapshotTests.Seeded(host);
        w.Width = 1020;
        w.Height = 721;
        w.Show();
        w.ShowDictionary();

        w.SetDropHighlight(true);
        Assert.True(w.IsDropHighlighted);
        WindowSnapshotTests.Save(w, $"drop-{T(dark)}.png");

        Assert.Equal(1, w.AcceptDroppedFiles(["/tmp/note.opus", "/tmp/readme.txt"]));
        Dispatcher.UIThread.RunJobs();
        Assert.False(w.IsDropHighlighted);
        Assert.Equal(["/tmp/note.opus"], host.Transcribed);
    });

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void RecordingDeckAndHoveredRows(bool dark) => Theme(dark, () =>
    {
        var (w, _, _, _) = WindowSnapshotTests.Seeded();
        w.Width = 1020;
        w.Height = 721;
        w.Show();
        w.CaptureRenderedFrame();

        // The Mac's reference deck: recording, 01:23, the needle near "1".
        var deck = w.GetVisualDescendants().OfType<DeckView>().Single();
        deck.ShowPreview(0.4f, TimeSpan.FromSeconds(83));
        Assert.False(Named<Button>(w, "deck-record").IsEnabled);
        Assert.True(Named<Button>(w, "deck-stop").IsEnabled);

        // Pointer over the first transcript row: raised, menu lit.
        var row = AllNamed<Button>(w, "row-menu").First();
        w.MouseMove(row.TranslatePoint(new Point(-200, 10), w)!.Value);
        WindowSnapshotTests.Save(w, $"recording-hover-{T(dark)}.png");

        // Pointer over a dictionary row: Edit / Off / Delete show.
        w.ShowDictionary();
        w.CaptureRenderedFrame();
        var edit = AllNamed<Button>(w, "dict-edit").ElementAt(1);
        var actions = (Control)edit.GetVisualParent()!;
        Assert.Equal(0, actions.Opacity);
        w.MouseMove(edit.TranslatePoint(new Point(-300, 5), w)!.Value);
        Assert.Equal(1, actions.Opacity);
        WindowSnapshotTests.Save(w, $"dictionary-hover-{T(dark)}.png");
    });

    [AvaloniaFact]
    public void ShortcutExamplesStartTheEditor()
    {
        var paths = new AppPaths(Directory.CreateTempSubdirectory("uflow-ex-test").FullName);
        paths.EnsureDirectories();
        var dict = new DictionaryService(paths.DictionaryFile);
        dict.Save([new DictionaryEntry(DictionaryKind.Term, "Anthropic")]);
        var history = new HistoryStore(paths.HistoryFile);
        var w = new MainWindow(new SessionController(new ParakeetEngine(paths.ParakeetDir), dict, history),
            history, dict, paths, new MemorySettingsHost());
        w.Width = 1020;
        w.Height = 721;
        w.Show();
        w.ShowDictionary();
        w.KindFilter = DictionaryKind.Shortcut;
        Assert.Equal(4, AllNamed<Button>(w, "shortcut-example").Count());
        WindowSnapshotTests.Save(w, "shortcut-examples-light.png");

        Click(AllNamed<Button>(w, "shortcut-example").First());
        Assert.True(w.IsSheetOpen);
        Assert.Equal("my email", Named<TextBox>(w, "editor-match").Text);
        Click(Named<Button>(w, "editor-save"));
        Assert.Contains(dict.Entries, e => e is { Kind: DictionaryKind.Shortcut, Match: "my email" });
        Assert.Single(AllNamed<TextBlock>(w, "dict-kind"));
    }

    [AvaloniaFact]
    public void AFailedUpdateGivesTheKeysBack()
    {
        var host = new FakeHost { AvailableUpdate = "9.9.9" };
        var (w, _, _, _) = WindowSnapshotTests.Seeded(host);
        w.Show();
        Click(Named<Button>(w, "update-now"));
        Assert.False(Named<Button>(w, "update-now").IsEffectivelyVisible);
        host.Status("Couldn't update in place, so the download page opened.");
        Dispatcher.UIThread.RunJobs();
        Assert.True(Named<Button>(w, "update-now").IsEffectivelyVisible);
    }

    [Theory]
    [InlineData(0.0, 0.0)]
    [InlineData(4 * 0.00316227766, 0.0)]   // -50 dBFS: the left stop
    [InlineData(4 * 0.1, 0.6)]             // -20 dBFS
    [InlineData(1.0, 0.7592)]              // -12 dBFS, where the capture's level tops out
    public void NeedleReadsDbfsLikeTheMac(double level, double expected) =>
        Assert.Equal(expected, VuMeter.LevelToScale(level), 3);
}

using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Avalonia.Threading;
using UFlow.Core;
using UFlow.Core.Hooking;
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
    private static MainWindow Build(string root, ISettingsHost? settings = null)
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
            paths,
            settings);
    }

    private static Button Find(Window w, string name) =>
        w.GetVisualDescendants().OfType<Button>().First(b => b.Name == name);

    /// <summary>Asserts a frame was drawn and keeps it as a PNG when
    /// UFLOW_SCREENSHOT_DIR is set. Renders twice: the headless capture
    /// returns the frame before the latest change.</summary>
    private static void SaveShot(Window w, string name)
    {
        w.CaptureRenderedFrame();
        var frame = w.CaptureRenderedFrame();
        Assert.NotNull(frame);
        if (Environment.GetEnvironmentVariable("UFLOW_SCREENSHOT_DIR") is { Length: > 0 } dir)
            frame!.Save(Path.Combine(dir, name));
    }

    private static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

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

    [AvaloniaFact]
    public void GearTogglesSettingsAndSwitchesSave()
    {
        var host = new MemorySettingsHost();
        var w = Build(TempRoot(), host);
        w.Show();
        w.ShowDictionary();

        Click(Find(w, "settings-gear"));
        Assert.True(w.IsShowingSettings);
        SaveShot(w, "settings-min-size.png");

        // Sounds off, through the page's own switch.
        Assert.True(host.Settings.Sounds);
        Click(Find(w, "sounds"));
        Assert.False(host.Settings.Sounds);

        // Hold → "Nothing (F key alone)": a lone key must be an F key, so the
        // key becomes F5 rather than leaving an invalid shortcut.
        var hold = (MenuFlyout)Find(w, "hold").Flyout!;
        var fAlone = hold.Items.OfType<MenuItem>().First(i => (string?)i.Header == "Nothing (F key alone)");
        fAlone.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.Equal(HotkeyTrigger.Of(UKey.F5), host.Settings.EffectiveHotkey);
        Assert.Null(host.Settings.EffectiveHotkey.Problem);
        Assert.NotNull(w.CaptureRenderedFrame());

        // More settings folds open and shows the appearance keys.
        Click(Find(w, "more"));
        Assert.True(w.SettingsPage!.MoreExpanded);
        Assert.NotNull(w.CaptureRenderedFrame());

        // Recording without a keyboard listener explains itself, never hangs.
        Click(Find(w, "record"));
        Assert.False(w.SettingsPage.IsRecording);

        // Second press goes back to where the gear was pressed from.
        Click(Find(w, "settings-gear"));
        Assert.False(w.IsShowingSettings);
        SaveShot(w, "window-after-settings.png");
    }

    [AvaloniaFact]
    public void SettingsReflectsAChordShortcut()
    {
        var host = new MemorySettingsHost(new Settings
        {
            Hotkey = HotkeyTrigger.Of(UKey.LeftCtrl, UKey.LeftAlt, UKey.Space),
            HotkeyMode = HotkeyMode.Toggle,
        });
        var w = Build(TempRoot(), host);
        w.Show();
        w.ShowSettings();
        SaveShot(w, "settings-chord.png"); // also lays the page out
        // The Hold / Tap keys only exist when there is a second key.
        Assert.Contains(w.GetVisualDescendants().OfType<StackPanel>(), p => p.Name == "mode");
    }

    /// <summary>
    /// Renders the Settings page with More settings open, in both appearances.
    /// Set UFLOW_SCREENSHOT_DIR to keep the PNGs (settings-light.png,
    /// settings-dark.png) for a look; without it the frame is only drawn.
    /// </summary>
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void SettingsRendersInBothAppearances(bool dark)
    {
        Tok.IsDark = dark;
        try
        {
            var w = Build(TempRoot(), new MemorySettingsHost());
            w.Width = 1100;
            w.Height = 900;
            w.Show();
            w.ShowSettings(expandMore: true);
            SaveShot(w, dark ? "settings-dark.png" : "settings-light.png");
        }
        finally { Tok.IsDark = false; }
    }

    /// <summary>The real listener behind the page, typed on by the test.</summary>
    private sealed class LiveHost(HotkeyService hotkey) : ISettingsHost
    {
        public Settings Settings { get; private set; } = new();
        public HotkeyService? Hotkey => hotkey;
        public event Action<Settings>? SettingsChanged;

        public void UpdateSettings(Func<Settings, Settings> change)
        {
            Settings = change(Settings);
            hotkey.SetTrigger(Settings.EffectiveHotkey, Settings.HotkeyMode);
            SettingsChanged?.Invoke(Settings);
        }
    }

    [AvaloniaFact]
    public void RecordsAShortcutAndTheTestLampSeesIt()
    {
        var keys = new FakeSource();
        using var hotkey = new HotkeyService(keys, HotkeyTrigger.Default, HotkeyMode.Hold);
        hotkey.Start();
        var host = new LiveHost(hotkey);
        var w = Build(TempRoot(), host);
        w.Show();
        w.ShowSettings();
        Assert.NotNull(w.CaptureRenderedFrame());

        Click(Find(w, "record"));
        Assert.True(w.SettingsPage!.IsRecording);

        // Ctrl + Alt + Space: the key is swallowed, the modifiers pass through.
        Assert.Equal(HookAction.PassThrough, keys.Press(UKey.LeftCtrl, true));
        Assert.Equal(HookAction.PassThrough, keys.Press(UKey.LeftAlt, true));
        Assert.Equal(HookAction.Consume, keys.Press(UKey.Space, true));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(HotkeyTrigger.Of(UKey.LeftCtrl, UKey.LeftAlt, UKey.Space), host.Settings.EffectiveHotkey);
        Assert.False(w.SettingsPage.IsRecording);
        // Its release is still the recorder's, so it can't start a dictation.
        Assert.Equal(HookAction.Consume, keys.Press(UKey.Space, false));
        keys.Press(UKey.LeftAlt, false);
        keys.Press(UKey.LeftCtrl, false);
        Assert.False(hotkey.ChordHeld);

        // The recorder is out: the new shortcut reaches the listener and the lamp lights.
        keys.Press(UKey.RightCtrl, true);
        keys.Press(UKey.LeftAlt, true);
        Assert.Equal(HookAction.Consume, keys.Press(UKey.Space, true));
        Assert.True(hotkey.ChordHeld);
        Dispatcher.UIThread.RunJobs();
        SaveShot(w, "settings-test-lamp.png");
        keys.Press(UKey.Space, false);
        Assert.False(hotkey.ChordHeld);

        // A refused combination explains itself and leaves the shortcut alone.
        Click(Find(w, "record"));
        keys.Press(UKey.Q, true);
        keys.Press(UKey.Q, false);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(HotkeyTrigger.Of(UKey.LeftCtrl, UKey.LeftAlt, UKey.Space), host.Settings.EffectiveHotkey);
        Assert.False(w.SettingsPage.IsRecording);

        // Leaving mid-recording hands the keyboard back.
        Click(Find(w, "record"));
        Assert.True(w.SettingsPage.IsRecording);
        w.ToggleSettings();
        Assert.False(w.SettingsPage.IsRecording);
        keys.Press(UKey.LeftCtrl, true);
        keys.Press(UKey.LeftAlt, true);
        keys.Press(UKey.Space, true);
        Assert.True(hotkey.ChordHeld);
    }
}

using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using UFlow.Core;
using UFlow.Core.Cleanup;
using UFlow.Core.Hooking;
using UFlow.Core.Speech;
using UFlow.UI;
using Xunit;

namespace UFlow.Tests;

/// <summary>
/// Settings → Clean-up and its More settings rows, built headlessly against a
/// real CleanupService over a temp models folder (an "installed" model is a
/// sparse file of the exact size: the store only checks the size).
/// </summary>
public class CleanupSettingsTests
{
    private sealed class Host : ISettingsHost
    {
        public Host(string models) => Service = new CleanupService(models, () => Settings);
        public Settings Settings { get; private set; } = new();
        public CleanupService Service { get; }
        public void UpdateSettings(Func<Settings, Settings> change)
        {
            var old = Settings;
            Settings = change(Settings);
            Service.ApplySettings(old, Settings);
            SettingsChanged?.Invoke(Settings);
        }
        public event Action<Settings>? SettingsChanged;
        public HotkeyService? Hotkey => null;
        public CleanupService? Cleanup => Service;
    }

    private static (MainWindow Window, Host Host, string Root) Build()
    {
        var root = Directory.CreateTempSubdirectory("uflow-cleanup-ui").FullName;
        var paths = new AppPaths(root);
        paths.EnsureDirectories();
        var host = new Host(paths.ModelsRoot);
        var w = new MainWindow(
            new SessionController(new ParakeetEngine(paths.ParakeetDir), new DictionaryService(paths.DictionaryFile),
                new HistoryStore(paths.HistoryFile)),
            new HistoryStore(paths.HistoryFile), new DictionaryService(paths.DictionaryFile), paths, host)
        {
            Width = 1100,
            Height = 1000,
        };
        w.Show();
        w.ShowSettings(expandMore: true);
        w.CaptureRenderedFrame();
        return (w, host, root);
    }

    private static Button? Find(Window w, string name) =>
        w.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Name == name);

    private static bool HasText(Window w, string text) =>
        w.GetVisualDescendants().OfType<TextBlock>().Any(t => string.Equals(t.Text, text, StringComparison.OrdinalIgnoreCase));

    private static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    /// <summary>Draws a frame; kept as a PNG when UFLOW_SCREENSHOT_DIR is set.</summary>
    private static void Shot(Window w, string name)
    {
        w.CaptureRenderedFrame();
        var frame = w.CaptureRenderedFrame();
        Assert.NotNull(frame);
        if (Environment.GetEnvironmentVariable("UFLOW_SCREENSHOT_DIR") is { Length: > 0 } dir)
            frame!.Save(Path.Combine(dir, name));
    }

    [AvaloniaFact]
    public void NotInstalledOffersTheDownloadAndKeepsTheSwitchesOff()
    {
        var (w, host, _) = Build();
        var store = host.Service.Store;
        Assert.NotNull(Find(w, "cleanup-download"));
        Assert.True(HasText(w, $"{store.Model.DisplayName} · {CleanupModelStore.SizeText(store.Model.Bytes)}"));
        Assert.False(Find(w, "cleanup-enabled")!.IsEnabled);
        Assert.False(Find(w, "polish-cleanup")!.IsEnabled);
        Assert.Null(Find(w, "remove-cleanup-model"));
        Assert.Equal(store.Choices.Count > 1, Find(w, "cleanup-model") is not null);
        Shot(w, "settings-cleanup-not-installed.png");
        host.Service.Dispose();
    }

    [AvaloniaFact]
    public async Task InstalledShowsTheSwitchAndRemoveTakesTheFileAway()
    {
        var (w, host, root) = Build();
        var store = host.Service.Store;
        Directory.CreateDirectory(store.Directory);
        using (var f = File.Create(store.PathOf(store.Model))) f.SetLength(store.Model.Bytes);   // sparse
        store.Refresh();
        Dispatcher.UIThread.RunJobs();
        Shot(w, "settings-cleanup-installed.png");

        Assert.True(HasText(w, "Installed"));
        Assert.True(HasText(w, store.Model.DisplayName));
        var toggle = Find(w, "cleanup-enabled")!;
        Assert.True(toggle.IsEnabled);
        Assert.True(Find(w, "polish-cleanup")!.IsEnabled);
        Assert.True(host.Service.IsOn);

        Click(toggle);
        Assert.False(host.Settings.CleanupEnabled);
        Assert.False(host.Service.IsOn);
        Click(Find(w, "polish-cleanup")!);
        Assert.False(host.Settings.PolishCleanup);

        Click(Find(w, "remove-cleanup-model")!);
        for (int i = 0; i < 100 && File.Exists(store.PathOf(store.Model)); i++) await Task.Delay(50);
        Assert.False(File.Exists(store.PathOf(store.Model)));
        Dispatcher.UIThread.RunJobs();
        w.CaptureRenderedFrame();
        Assert.NotNull(Find(w, "cleanup-download"));
        Assert.Null(Find(w, "remove-cleanup-model"));
        host.Service.Dispose();
        try { Directory.Delete(root, recursive: true); } catch { }
    }
}

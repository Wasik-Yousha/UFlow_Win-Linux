using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using UFlow.Core;
using UFlow.Core.Speech;
using UFlow.UI;
using Xunit;

namespace UFlow.Tests;

/// <summary>The Dictionary page edits the entry on the row that was clicked,
/// whatever the search or kind filter has narrowed the list to.</summary>
public class DictionaryPageTests
{
    private static (MainWindow Window, DictionaryService Dictionary) Build(params DictionaryEntry[] entries)
    {
        var paths = new AppPaths(Directory.CreateTempSubdirectory("uflow-dict-test").FullName);
        paths.EnsureDirectories();
        var dict = new DictionaryService(paths.DictionaryFile);
        dict.Save(entries);
        var history = new HistoryStore(paths.HistoryFile);
        var w = new MainWindow(new SessionController(new ParakeetEngine(paths.ParakeetDir), dict, history),
            history, dict, paths, new MemorySettingsHost());
        w.Show();
        w.ShowDictionary();
        return (w, dict);
    }

    private static T Named<T>(Window w, string name) where T : Control =>
        w.GetVisualDescendants().OfType<T>().First(c => c.Name == name);

    private static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void Search(Window w, string text)
    {
        Named<TextBox>(w, "search").Text = text;
        w.CaptureRenderedFrame(); // lay the filtered rows out
    }

    [AvaloniaFact]
    public void ToggleAfterSearchChangesTheEntryOnTheRow()
    {
        var (w, dict) = Build(
            new DictionaryEntry(DictionaryKind.Term, "Alpha"),
            new DictionaryEntry(DictionaryKind.Term, "Beta"),
            new DictionaryEntry(DictionaryKind.Fix, "gamma ray", "Gamma"));

        Search(w, "gamma");
        Click(Named<Button>(w, "dict-toggle"));

        Assert.True(dict.Entries.Single(e => e.Match == "Alpha").IsEnabled);
        Assert.True(dict.Entries.Single(e => e.Match == "Beta").IsEnabled);
        Assert.False(dict.Entries.Single(e => e.Match == "gamma ray").IsEnabled);
    }

    [AvaloniaFact]
    public void DeleteAfterSearchRemovesTheEntryOnTheRow()
    {
        var (w, dict) = Build(
            new DictionaryEntry(DictionaryKind.Term, "Alpha"),
            new DictionaryEntry(DictionaryKind.Term, "Beta"),
            new DictionaryEntry(DictionaryKind.Term, "Gamma"));

        Search(w, "Beta");
        Click(Named<Button>(w, "dict-delete"));

        Assert.Equal(["Alpha", "Gamma"], dict.Entries.Select(e => e.Match));
    }

    [AvaloniaFact]
    public void TwoIdenticalLinesOnlyOneIsDeleted()
    {
        var (w, dict) = Build(
            new DictionaryEntry(DictionaryKind.Term, "Same"),
            new DictionaryEntry(DictionaryKind.Term, "Other"),
            new DictionaryEntry(DictionaryKind.Term, "Same"));

        Search(w, "Same");
        Click(Named<Button>(w, "dict-delete"));

        Assert.Equal(["Other", "Same"], dict.Entries.Select(e => e.Match));
    }
}

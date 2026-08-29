using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using UFlow.Core;
using UFlow.UI.Deck;

namespace UFlow.UI;

/// <summary>
/// The boombox window: hardware deck on top, TRANSCRIPTIONS / DICTIONARY
/// below. Built in code rather than XAML so the single-file exe carries no
/// markup or image assets.
///
/// Recordings started here go to history instead of being pasted — pasting
/// into ourselves is not what anyone wants. That rule lives in
/// <see cref="SessionController"/>; this window only picks the source.
/// </summary>
public sealed class MainWindow : Window
{
    private readonly SessionController _session;
    private readonly HistoryStore _history;
    private readonly DictionaryService _dictionary;
    private readonly AppPaths _paths;

    private readonly DeckView _deck = new();
    private readonly TextBox _search;
    private readonly StackPanel _list = new() { Spacing = Tok.S.S8 };
    private readonly TextBlock _count;
    private readonly Button _tabTranscriptions;
    private readonly Button _tabDictionary;
    private readonly Button _footerAction;

    private bool _showingDictionary;

    private readonly Action<DictationPhase> _onPhase;
    private readonly Action<float> _onLevel;
    private readonly Action<TranscriptEntry> _onTranscript;

    public MainWindow(SessionController session, HistoryStore history,
        DictionaryService dictionary, AppPaths paths)
    {
        _session = session;
        _history = history;
        _dictionary = dictionary;
        _paths = paths;

        Title = "UFlow";
        Icon = Tok.AppIcon;
        Width = Tok.L.WindowMinWidth;
        Height = Tok.L.WindowMinHeight;
        MinWidth = Tok.L.WindowMinWidth;
        MinHeight = Tok.L.WindowMinHeight;
        Background = Tok.C.AppBg;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        _search = new TextBox
        {
            Watermark = "Search transcriptions",
            Height = Tok.L.SearchHeight,
            Background = Tok.C.Field,
            Foreground = Tok.C.TextPrimary,
            BorderBrush = Tok.C.Accent,
            BorderThickness = new Thickness(Tok.W.Hairline),
            CornerRadius = new CornerRadius(Tok.R.Control),
            Padding = new Thickness(Tok.S.S12, 0),
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        _search.TextChanged += (_, _) => Refresh();

        _tabTranscriptions = Tab("Transcriptions", () => SwitchTo(dictionary: false));
        _tabDictionary = Tab("Dictionary", () => SwitchTo(dictionary: true));
        _count = (TextBlock)Tok.Text("", Tok.T.Count, Tok.C.TextSecondary);
        _footerAction = LinkButton("Delete all", Tok.C.Danger, OnFooterAction);

        _deck.ToggleRequested += () => _session.ToggleNow(DictationSource.Window);

        Content = BuildLayout();

        // The deck follows the live session wherever it was started from.
        // Handlers are kept so they can be detached: the appearance switch
        // discards this window and builds another, and a stale subscription
        // would keep it alive and keep posting to a dead visual tree.
        _onPhase = phase => Dispatcher.UIThread.Post(() =>
            _deck.SetPhase(phase, _session.RecordingStartedAt));
        _onLevel = level => Dispatcher.UIThread.Post(() => _deck.PushLevel(level));
        _onTranscript = _ => Dispatcher.UIThread.Post(Refresh);
        _session.PhaseChanged += _onPhase;
        _session.MicLevel += _onLevel;
        _session.TranscriptAdded += _onTranscript;

        // Closing the window only hides it: UFlow is a tray agent that happens
        // to have a window, not a window that happens to have a tray icon.
        // Quit sets _reallyClosing first so shutdown is not blocked by this.
        Closing += (_, e) =>
        {
            if (_reallyClosing) return;
            e.Cancel = true;
            Hide();
        };

        Refresh();
    }

    private Control BuildLayout()
    {
        var root = new DockPanel { Margin = new Thickness(Tok.S.S16) };

        DockPanel.SetDock(_deck, Dock.Top);
        _deck.Margin = new Thickness(0, 0, 0, Tok.S.S12);
        root.Children.Add(_deck);

        var tabs = new Grid
        {
            Height = Tok.L.TabStripHeight,
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
        };
        var tabGroup = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = Tok.S.S8,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _tabTranscriptions, _tabDictionary },
        };
        tabs.Children.Add(tabGroup);

        var right = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = Tok.S.S8,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
            Children =
            {
                Tok.Text("UFlow", Tok.T.Wordmark, Tok.C.Accent),
                LinkButton("Settings", Tok.C.TextSecondary, ShowSettings),
            },
        };
        Grid.SetColumn(right, 2);
        tabs.Children.Add(right);
        DockPanel.SetDock(tabs, Dock.Top);
        root.Children.Add(tabs);

        var searchRow = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = Tok.S.S8,
            Margin = new Thickness(0, 0, 0, Tok.S.S12),
        };
        searchRow.Children.Add(_search);
        var add = LinkButton("+ Add", Tok.C.Accent, OnAddEntry);
        Grid.SetColumn(add, 1);
        searchRow.Children.Add(add);
        DockPanel.SetDock(searchRow, Dock.Top);
        root.Children.Add(searchRow);

        var footer = new Grid
        {
            Height = Tok.L.FooterHeight,
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            Margin = new Thickness(0, Tok.S.S12, 0, 0),
        };
        _count.VerticalAlignment = VerticalAlignment.Center;
        footer.Children.Add(_count);
        Grid.SetColumn(_footerAction, 1);
        footer.Children.Add(_footerAction);
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);

        root.Children.Add(new ScrollViewer
        {
            Content = _list,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        });
        return root;
    }

    // -----------------------------------------------------------------
    // Tabs
    // -----------------------------------------------------------------

    private Button Tab(string label, Action onClick)
    {
        var b = new Button
        {
            Content = Tok.Text(label, Tok.T.Tab),
            Padding = new Thickness(Tok.S.S16, Tok.S.S8),
            CornerRadius = new CornerRadius(Tok.R.Control),
            BorderThickness = new Thickness(Tok.W.Hairline),
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        b.Click += (_, _) => onClick();
        return b;
    }

    /// <summary>Switches to the dictionary tab (also the smoke test's entry point).</summary>
    public void ShowDictionary() => SwitchTo(dictionary: true);

    private void SwitchTo(bool dictionary)
    {
        _showingDictionary = dictionary;
        _search.Watermark = dictionary ? "Search dictionary" : "Search transcriptions";
        Refresh();
    }

    private void StyleTabs()
    {
        void Style(Button b, bool active)
        {
            b.Background = active ? Tok.C.SurfaceRaised : Tok.C.Surface;
            b.BorderBrush = active ? Tok.C.Accent : Tok.C.Hairline;
            if (b.Content is TextBlock tb)
                tb.Foreground = active ? Tok.C.Accent : Tok.C.TextSecondary;
        }
        Style(_tabTranscriptions, !_showingDictionary);
        Style(_tabDictionary, _showingDictionary);
    }

    // -----------------------------------------------------------------
    // List
    // -----------------------------------------------------------------

    // History holds up to 1000 entries and every keystroke re-filters, so the
    // list renders a window of rows rather than all of them. The footer count
    // always reports the true total, and the cap is stated on screen — a
    // silently truncated list reads as "that's everything" when it isn't.
    // ponytail: fixed cap, swap for virtualisation if anyone ever scrolls past it.
    private const int MaxRenderedRows = 200;

    private void Refresh()
    {
        StyleTabs();
        _list.Children.Clear();
        var query = (_search.Text ?? "").Trim();

        if (_showingDictionary)
        {
            var entries = _dictionary.Entries
                .Where(e => query.Length == 0
                    || e.Match.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || e.Written.Contains(query, StringComparison.OrdinalIgnoreCase))
                .ToList();
            for (var i = 0; i < Math.Min(entries.Count, MaxRenderedRows); i++)
                _list.Children.Add(DictionaryRow(entries[i], i));
            AddOverflowNote(entries.Count);

            _count.Text = $"{entries.Count} {(entries.Count == 1 ? "ENTRY" : "ENTRIES")}";
            SetFooter("Reveal dictionary.txt", Tok.C.Accent);
        }
        else
        {
            var entries = _history.All()
                .Where(e => query.Length == 0
                    || e.Text.Contains(query, StringComparison.OrdinalIgnoreCase))
                .ToList();
            for (var i = 0; i < Math.Min(entries.Count, MaxRenderedRows); i++)
                _list.Children.Add(TranscriptRow(entries[i], i));
            AddOverflowNote(entries.Count);

            if (entries.Count == 0)
                _list.Children.Add(EmptyState(query.Length > 0
                    ? "Nothing matches that."
                    : "Press Right-Ctrl + Y anywhere, talk, press it again."));

            _count.Text = $"{entries.Count} {(entries.Count == 1 ? "RECORDING" : "RECORDINGS")}";
            SetFooter("Delete all", Tok.C.Danger);
        }
    }

    private void AddOverflowNote(int total)
    {
        if (total <= MaxRenderedRows) return;
        _list.Children.Add(EmptyState(
            $"Showing the newest {MaxRenderedRows} of {total}. Search to narrow it down."));
    }

    private void SetFooter(string label, IBrush brush)
    {
        _footerAction.Content = Tok.Text(label, Tok.T.Button, brush);
        _footerAction.IsVisible = _list.Children.Count > 0;
    }

    private Control TranscriptRow(TranscriptEntry e, int index) => Card(new StackPanel
    {
        Spacing = Tok.S.S6,
        Children =
        {
            new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto,Auto"),
                ColumnSpacing = Tok.S.S8,
                Children =
                {
                    Avatar(index),
                    At(Tok.Text("Parakeet", Tok.T.Meta, Tok.C.EngineTag), 1),
                    At(Tok.Text($"{e.Seconds:0.00}s", Tok.T.Caption, Tok.C.TextTertiary), 2),
                    At(Tok.Text(e.At.ToString("h:mmtt"), Tok.T.Caption, Tok.C.TextTertiary), 3),
                    At(LinkButton("Copy", Tok.C.Accent, () => CopyText(e.Text)), 4),
                },
            },
            Tok.Text(e.Text, Tok.T.Body),
            CorrectionChips(e),
        },
    });

    private Control CorrectionChips(TranscriptEntry e)
    {
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = Tok.S.S8,
            IsVisible = e.WasCorrected,
        };
        if (!e.WasCorrected) return row;

        row.Children.Add(Tok.Text("Corrected", Tok.T.Meta, Tok.C.Corrected));
        foreach (var c in e.Corrections)
        {
            row.Children.Add(new Border
            {
                Background = Tok.C.SurfaceRaised,
                BorderBrush = Tok.C.Hairline,
                BorderThickness = new Thickness(Tok.W.Hairline),
                CornerRadius = new CornerRadius(Tok.R.Chip),
                Padding = new Thickness(Tok.S.S8, Tok.S.S2),
                Child = Tok.Text(
                    c.Count > 1 ? $"{c.Heard} → {c.Written} ×{c.Count}" : $"{c.Heard} → {c.Written}",
                    Tok.T.Caption, Tok.C.TextSecondary),
            });
        }
        return row;
    }

    private Control DictionaryRow(DictionaryEntry e, int index)
    {
        var text = e.Kind == DictionaryKind.Fix
            ? $"{e.Match}  →  {e.Written}"
            : e.Match;
        return Card(new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto,Auto"),
            ColumnSpacing = Tok.S.S12,
            Children =
            {
                new Ellipse
                {
                    Width = 8, Height = 8,
                    Fill = Tok.Brand.Cycled(index),
                    VerticalAlignment = VerticalAlignment.Center,
                },
                At(Tok.Text(e.Kind == DictionaryKind.Fix ? "Fix" : "Term",
                    Tok.T.Micro, Tok.C.TextTertiary), 1),
                At(Tok.Text(text, Tok.T.Term,
                    e.IsEnabled ? Tok.C.TextPrimary : Tok.C.TextTertiary), 2),
                At(LinkButton(e.IsEnabled ? "Off" : "On", Tok.C.TextSecondary,
                    () => ToggleEntry(index)), 3),
                At(LinkButton("Delete", Tok.C.Danger, () => DeleteEntry(index)), 4),
            },
        });
    }

    private static Control At(Control c, int column)
    {
        Grid.SetColumn(c, column);
        c.VerticalAlignment = VerticalAlignment.Center;
        return c;
    }

    private static Control Avatar(int index) => new Border
    {
        Width = 26, Height = 26,
        CornerRadius = new CornerRadius(Tok.R.Pill),
        Background = Tok.Brand.Cycled(index),
        Child = new TextBlock
        {
            Text = "🎙",
            FontSize = 12,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        },
    };

    private static Control Card(Control content) => new Border
    {
        Background = Tok.C.Surface,
        BorderBrush = Tok.C.Hairline,
        BorderThickness = new Thickness(Tok.W.Hairline),
        CornerRadius = new CornerRadius(Tok.R.Card),
        Padding = new Thickness(Tok.S.S16, Tok.S.S12),
        MinHeight = Tok.L.RowMinHeight,
        Child = content,
    };

    private static Control EmptyState(string message) => new Border
    {
        Padding = new Thickness(Tok.S.S24),
        Child = new TextBlock
        {
            Text = message,
            FontSize = 13,
            Foreground = Tok.C.TextTertiary,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
        },
    };

    private static Button LinkButton(string label, IBrush brush, Action onClick)
    {
        var b = new Button
        {
            Content = Tok.Text(label, Tok.T.Button, brush),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(Tok.S.S8, Tok.S.S4),
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        b.Click += (_, _) => onClick();
        return b;
    }

    // -----------------------------------------------------------------
    // Actions
    // -----------------------------------------------------------------

    private async void CopyText(string text)
    {
        try { if (Clipboard is { } c) await c.SetTextAsync(text); }
        catch (Exception ex) { Log.Warn("window", $"copy failed: {ex.GetType().Name}"); }
    }

    private void OnFooterAction()
    {
        if (_showingDictionary) Reveal(_paths.DictionaryFile);
        else { _history.Clear(); Refresh(); }
    }

    private void ToggleEntry(int index)
    {
        _dictionary.Save(_dictionary.Entries
            .Select((x, i) => i == index ? x with { IsEnabled = !x.IsEnabled } : x));
        Refresh();
    }

    private void DeleteEntry(int index)
    {
        _dictionary.Save(_dictionary.Entries.Where((_, i) => i != index));
        Refresh();
    }

    private void OnAddEntry()
    {
        // The dictionary file is the format of record, so "add" opens it in the
        // user's editor rather than inventing a second source of truth.
        // ponytail: an in-app add sheet is Phase-4 polish; the file round trip
        // is already lossless and tested, so the editor is the honest path.
        if (!File.Exists(_paths.DictionaryFile))
            DictionaryStore.Save(_paths.DictionaryFile, _dictionary.Entries);
        Reveal(_paths.DictionaryFile);
    }

    /// <summary>
    /// Cycles the appearance. Tokens are resolved when a control is built, so
    /// the whole window is recreated rather than repainted — rebuilding the
    /// layout in place would re-parent live controls and leave every child
    /// brush on the old palette.
    /// </summary>
    private void ShowSettings() => AppearanceCycleRequested?.Invoke();

    /// <summary>Raised when the appearance changed and the window must be recreated.</summary>
    public event Action? AppearanceCycleRequested;

    private static void Reveal(string path)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = path,
                UseShellExecute = true,
            });
        }
        catch (Exception ex) { Log.Warn("window", $"reveal failed: {ex.GetType().Name}"); }
    }

    private bool _reallyClosing;

    /// <summary>Shutdown and appearance-switch path: really closes the window
    /// and detaches it from the session.</summary>
    public void CloseForQuit()
    {
        _reallyClosing = true;
        _session.PhaseChanged -= _onPhase;
        _session.MicLevel -= _onLevel;
        _session.TranscriptAdded -= _onTranscript;
        Close();
    }

    /// <summary>Tray "Open UFlow": show and focus, creating nothing new.</summary>
    public void Reveal()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
        Refresh();
    }
}

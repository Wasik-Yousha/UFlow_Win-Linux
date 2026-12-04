using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using UFlow.Core;
using UFlow.Core.Audio;
using UFlow.UI.Deck;

namespace UFlow.UI;

/// <summary>Past transcriptions: searchable, copyable, correctable, and
/// honest about what the dictionary changed.</summary>
public sealed partial class MainWindow
{
    /// <summary>What the control beside the search field offers.</summary>
    public enum TranscriptFilter { Newest, Oldest, Corrected }

    private TranscriptFilter _filter = TranscriptFilter.Newest;
    private DeckButton _filterButton = null!;

    /// <summary>The sort-and-filter choice (also a test hook).</summary>
    public TranscriptFilter Filter
    {
        get => _filter;
        set
        {
            _filter = value;
            StyleFilter();
            if (!_showingDictionary) Refresh();
        }
    }

    private Control FilterButton()
    {
        _filterButton = IconKey(Icons.Sliders(15, Tok.C.TextSecondary), "filter", "Sort and filter");
        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        foreach (var (option, label) in new[]
                 {
                     (TranscriptFilter.Newest, "Newest first"),
                     (TranscriptFilter.Oldest, "Oldest first"),
                     (TranscriptFilter.Corrected, "Only corrected"),
                 })
        {
            var item = new MenuItem { Header = label, ToggleType = MenuItemToggleType.Radio, GroupName = "filter" };
            item.Click += (_, _) => Filter = option;
            menu.Items.Add(item);
        }
        menu.Opening += (_, _) =>
        {
            foreach (var (item, i) in menu.Items.OfType<MenuItem>().Select((m, i) => (m, i)))
                item.IsChecked = (int)_filter == i;
        };
        _filterButton.Flyout = menu;
        return _filterButton;
    }

    /// <summary>The filter glyph lights in the accent while anything but the
    /// default sort is chosen.</summary>
    private void StyleFilter()
    {
        if (_filterButton.Content is Border { Child: Grid g })
            foreach (var p in g.Children.OfType<Avalonia.Controls.Shapes.Path>())
            {
                var brush = _filter == TranscriptFilter.Newest ? Tok.C.TextSecondary : Tok.C.Accent;
                if (p.Fill is not null) p.Fill = brush;
                if (p.Stroke is not null) p.Stroke = brush;
            }
    }

    private void RefreshTranscriptions(string query)
    {
        _filterButton.IsVisible = true;
        _addButton.IsVisible = false;
        _kindChips.IsVisible = false;
        _listHost.Background = null;
        _listHost.BorderThickness = default;
        _list.Spacing = Tok.S.S8;
        _list.Margin = new Thickness(0, 0, 0, Tok.S.S8);

        var all = _history.All();
        IEnumerable<TranscriptEntry> results = all;
        if (query.Length > 0)
            results = results.Where(e =>
                e.DisplayText.Contains(query, StringComparison.OrdinalIgnoreCase)
                || e.Text.Contains(query, StringComparison.OrdinalIgnoreCase));
        results = _filter switch
        {
            TranscriptFilter.Oldest => results.Reverse(),
            TranscriptFilter.Corrected => results.Where(e => e.WasCorrected),
            _ => results,
        };
        var list = results.ToList();

        for (var i = 0; i < Math.Min(list.Count, MaxRenderedRows); i++)
            _list.Children.Add(TranscriptRow(list[i], i));
        AddOverflowNote(_list, list.Count);

        if (list.Count == 0)
            _list.Children.Add(EmptyState(
                Icons.Waveform(26, Tok.C.TextTertiary),
                all.Count == 0 ? "No recordings yet" : "Nothing matches",
                all.Count == 0 ? EmptyHint(_settings.Settings)
                : _filter == TranscriptFilter.Corrected && query.Length == 0
                    ? "No transcription here has been changed by the dictionary yet."
                    : $"No transcription contains “{query}”."));

        SetFooter($"{all.Count} {(all.Count == 1 ? "recording" : "recordings")}",
            all.Count > 0 ? "Delete all" : null);
    }

    private static string EmptyHint(Settings s)
    {
        var name = s.EffectiveHotkey.DisplayName;
        // Avalonia's X11 backend takes no drops from other apps, so only
        // Windows is told it can drop a file here; the tray menu works on both.
        var notes = OperatingSystem.IsWindows()
            ? " Drop a voice note here to transcribe it."
            : " Voice notes: tray menu → Transcribe Voice Note.";
        return (HotkeyMachine.EffectiveMode(s.EffectiveHotkey, s.HotkeyMode) == HotkeyMode.Toggle
            ? $"Press RECORD, or press {name} anywhere, talk, press it again."
            : $"Press RECORD, or hold {name} anywhere, talk, let go.") + notes;
    }

    private Control TranscriptRow(TranscriptEntry e, int index)
    {
        var accent = Tok.Brand.Cycled(index);
        var isFile = e.Source == DictationSource.File;

        // The round tinted badge: a mic for dictations, a waveform for files.
        var badge = new Border
        {
            Width = 32,
            Height = 32,
            CornerRadius = new CornerRadius(16),
            Background = Fade(accent, Tok.IsDark ? 0.22 : 0.16),
            BorderBrush = Fade(accent, 0.45),
            BorderThickness = new Thickness(Tok.W.Hairline),
            VerticalAlignment = VerticalAlignment.Top,
            Child = isFile ? Icons.Waveform(14, accent) : Icons.Mic(14, accent),
        };

        // Copy: flips to a check for a moment.
        var copyGlyph = new Border { Width = 20, Height = 20, Child = Icons.Copy(14, Tok.C.TextSecondary) };
        var copy = new DeckButton { Name = "row-copy", Content = copyGlyph, Sound = Sfx.Copy };
        ToolTip.SetTip(copy, "Copy");
        copy.HoverChanged += over => copyGlyph.Child = Icons.Copy(14, over ? Tok.C.Danger : Tok.C.TextSecondary);
        copy.Click += (_, _) =>
        {
            CopyText(e.DisplayText);
            copyGlyph.Child = Icons.Check(14, Tok.C.Accent);
            DispatcherTimer.RunOnce(() => copyGlyph.Child = Icons.Copy(14, Tok.C.TextSecondary),
                TimeSpan.FromSeconds(1.4));
        };

        var menu = new DeckButton
        {
            Name = "row-menu",
            Content = new Border { Width = 20, Height = 20, Child = Icons.Ellipsis(14, Tok.C.TextSecondary) },
            Opacity = 0.55,
        };
        ToolTip.SetTip(menu, "More");
        menu.Flyout = RowMenu(e);

        var header = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto,Auto,Auto"),
            ColumnSpacing = Tok.S.S8,
        };
        header.Children.Add(At(Tok.Text(isFile ? "Parakeet · voice note" : "Parakeet", Tok.T.Meta, Tok.C.EngineTag), 0));
        header.Children.Add(At(Tok.Text($"{e.Seconds:0.00}s", Tok.T.Caption, Tok.C.TextSecondary), 1));
        header.Children.Add(At(Tok.Text(e.At.ToLocalTime().ToString("h:mmtt",
            System.Globalization.CultureInfo.InvariantCulture), Tok.T.Caption, Tok.C.TextSecondary), 3));
        header.Children.Add(At(copy, 4));
        header.Children.Add(At(menu, 5));

        var body = new StackPanel { Spacing = Tok.S.S6, Children = { header } };
        if (e.DisplayText.Length > 0)
            body.Children.Add(new SelectableTextBlock
            {
                Name = "row-text",
                Text = e.DisplayText,
                FontFamily = Tok.F.Ui,
                FontSize = Tok.T.Body.Size,
                LineHeight = Tok.T.Body.Size + Tok.T.Body.LineSpacing + 2,
                Foreground = Tok.C.TextPrimary,
                SelectionBrush = Fade(Tok.C.Accent, 0.3),
                TextWrapping = TextWrapping.Wrap,
            });
        if (e.WasCorrected) body.Children.Add(CorrectionStrip(e));

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = Tok.S.S12 };
        grid.Children.Add(badge);
        Grid.SetColumn(body, 1);
        grid.Children.Add(body);

        var card = new Border
        {
            Background = Tok.C.Surface,
            BorderBrush = Tok.C.Hairline,
            BorderThickness = new Thickness(Tok.W.Hairline),
            CornerRadius = new CornerRadius(Tok.R.Card),
            BoxShadow = Tok.Sh.Card,
            Padding = new Thickness(Tok.S.S12),
            Child = grid,
        };
        card.PointerEntered += (_, _) => { card.Background = Tok.C.SurfaceRaised; menu.Opacity = 1; };
        card.PointerExited += (_, _) => { card.Background = Tok.C.Surface; menu.Opacity = 0.55; };
        return card;
    }

    /// <summary>What the dictionary changed on this transcript, and how often:
    /// CORRECTED [claude-code → Claude Code ×2].</summary>
    private static Control CorrectionStrip(TranscriptEntry e)
    {
        var row = new WrapPanel { Orientation = Orientation.Horizontal };
        var label = Tok.Text("Corrected", Tok.T.Meta, Tok.C.Corrected);
        label.VerticalAlignment = VerticalAlignment.Center;
        label.Margin = new Thickness(0, 0, Tok.S.S8, 0);
        row.Children.Add(label);
        foreach (var c in e.Corrections)
        {
            var chip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = Tok.S.S6 };
            chip.Children.Add(Tok.Text(c.Heard, Tok.T.Caption, Tok.C.TextSecondary));
            chip.Children.Add(Icons.Arrow(9, Tok.C.TextTertiary));
            chip.Children.Add(Tok.Text(c.Written, Tok.T.Caption, Tok.C.TextPrimary));
            if (c.Count > 1) chip.Children.Add(Tok.Text($"×{c.Count}", Tok.T.Caption, Tok.C.TextTertiary));
            row.Children.Add(new Border
            {
                Name = "correction-chip",
                Background = Fade(Tok.C.Corrected, 0.08),
                BorderBrush = Fade(Tok.C.Corrected, 0.35),
                BorderThickness = new Thickness(Tok.W.Hairline),
                CornerRadius = new CornerRadius(Tok.R.Chip),
                Padding = new Thickness(Tok.S.S8, Tok.S.S4),
                Margin = new Thickness(0, 0, Tok.S.S8, 0),
                Child = chip,
            });
        }
        return row;
    }

    /// <summary>The row's "…": Copy, Correct text…, Show recording, Delete.</summary>
    private MenuFlyout RowMenu(TranscriptEntry e)
    {
        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        MenuItem Item(string name, string header, Action run)
        {
            var item = new MenuItem { Name = name, Header = header };
            item.Click += (_, _) => run();
            menu.Items.Add(item);
            return item;
        }

        Item("menu-copy", "Copy text", () => { Sounds.Play(Sfx.Copy); CopyText(e.DisplayText); });
        Item("menu-correct", e.CorrectedText is null ? "Correct text…" : "Edit correction…",
            () => ShowCorrection(e));
        if (e.AudioFile is { } audio)
            Item("menu-show-recording", "Show recording", () =>
            {
                if (_history.Recordings.PathOf(audio) is { } path) RevealInFolder(path);
            });
        menu.Items.Add(new Separator());
        var delete = Item("menu-delete", "Delete", () =>
        {
            Sounds.Play(Sfx.Delete);
            _history.Remove(e);
            Refresh();
        });
        delete.Foreground = Tok.C.Danger;
        return menu;
    }

    /// <summary>"Correct text…": what the dictation should have said. It
    /// replaces the text shown and copied here; with a kept recording it is
    /// the right answer for measuring UFlow on your own speech.</summary>
    public void ShowCorrection(TranscriptEntry e)
    {
        var box = PlainTextBox();
        box.Name = "correction-text";
        box.Text = e.DisplayText;

        var buttons = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto"), ColumnSpacing = Tok.S.S16 };
        if (e.CorrectedText is not null)
            buttons.Children.Add(At(Named(TextButton("Remove correction", Tok.C.TextSecondary, () =>
            {
                _history.SetCorrection(e, null);
                CloseSheet();
                Refresh();
            }), "correction-remove"), 0));
        buttons.Children.Add(At(Named(TextButton("Cancel", Tok.C.TextSecondary, CloseSheet), "correction-cancel"), 2));
        buttons.Children.Add(At(Named(TextButton("Save", Tok.C.Accent, () =>
        {
            _history.SetCorrection(e, box.Text);
            CloseSheet();
            Refresh();
        }, bordered: true, sound: Sfx.Add), "correction-save"), 3));

        ShowSheet(new StackPanel
        {
            Spacing = Tok.S.S12,
            Children =
            {
                SheetHeading("Correct text", e.AudioFile is null
                    ? "Write what you actually said. It replaces the text shown and copied here."
                    : "Write exactly what you said. Together with this dictation's recording it becomes a test case, so every UFlow change is measured on your own speech. Stays on this computer."),
                Field(null, box, lines: 6),
                buttons,
            },
        }, 480);
        box.Focus();
        box.SelectAll();
    }
}

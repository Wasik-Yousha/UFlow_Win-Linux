using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using UFlow.Core;
using UFlow.Core.Audio;
using UFlow.UI.Deck;

namespace UFlow.UI;

/// <summary>Teach it words it keeps getting wrong: terms, fixes, and voice
/// shortcuts, filtered by kind, added and edited in a sheet.</summary>
public sealed partial class MainWindow
{
    /// <summary>null: everything. Otherwise one kind.</summary>
    private DictionaryKind? _kind;
    private Control _addButton = null!;
    private Control _kindChips = null!;
    private Action _restyleKinds = () => { };

    /// <summary>The kind filter (also a test hook).</summary>
    public DictionaryKind? KindFilter
    {
        get => _kind;
        set
        {
            _kind = value;
            _restyleKinds();
            if (_showingDictionary) Refresh();
        }
    }

    private static string Label(DictionaryKind k) => k switch
    {
        DictionaryKind.Fix => "Fix",
        DictionaryKind.Shortcut => "Shortcut",
        _ => "Term",
    };

    private static string KindName(DictionaryKind k) => k switch
    {
        DictionaryKind.Fix => "Correction",
        DictionaryKind.Shortcut => "Shortcut",
        _ => "Word or phrase",
    };

    private Control AddButton()
    {
        var add = TextButton("+ Add", Tok.C.Accent, () => ShowEntryEditor(null, _kind ?? DictionaryKind.Term),
            bordered: true, sound: Sfx.Add);
        add.Name = "dict-add";
        _addButton = new Border
        {
            Height = Tok.L.SearchHeight,
            Padding = new Thickness(Tok.S.S8, 0),
            Background = Tok.C.Surface,
            CornerRadius = new CornerRadius(Tok.R.Control),
            BorderThickness = new Thickness(Tok.W.Hairline),
            BorderBrush = Tok.Grad.Emboss,
            Child = add,
        };
        return _addButton;
    }

    /// <summary>A segmented row of keys set in a well: one lit, the rest flush.</summary>
    private static Control Segmented<T>(IEnumerable<(T Value, string Label, string Name)> options,
        Func<T> current, Action<T> choose, Action<Action>? restyler = null)
    {
        var grid = new Grid();
        var built = new List<(T Value, DeckButton Button)>();
        var i = 0;
        foreach (var (value, label, name) in options)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
            var text = Tok.Text(label, Tok.T.Button, Tok.C.TextSecondary);
            text.HorizontalAlignment = HorizontalAlignment.Center;
            text.VerticalAlignment = VerticalAlignment.Center;
            var b = new DeckButton
            {
                Name = name,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Content = new Border
                {
                    CornerRadius = new CornerRadius(Tok.R.Panel),
                    BorderThickness = new Thickness(Tok.W.Hairline),
                    Child = text,
                },
            };
            var v = value;
            b.Click += (_, _) => { choose(v); Restyle(); };
            b.HoverChanged += _ => Restyle();
            Grid.SetColumn(b, i++);
            grid.Children.Add(b);
            built.Add((value, b));
        }
        restyler?.Invoke(Restyle);
        Restyle();

        void Restyle()
        {
            foreach (var (value, b) in built)
            {
                if (b.Content is not Border { Child: TextBlock tb } face) continue;
                var on = EqualityComparer<T>.Default.Equals(value, current());
                face.Background = on ? Tok.C.PanelFace : b.IsPointerOver ? Fade(Tok.C.PanelFace, 0.5) : Brushes.Transparent;
                face.BorderBrush = on ? Tok.Grad.Emboss : Brushes.Transparent;
                tb.Foreground = on ? Tok.C.Accent : Tok.C.TextSecondary;
            }
        }

        return new Border
        {
            Height = 30,
            Background = Tok.C.Field,
            CornerRadius = new CornerRadius(Tok.R.Control),
            BorderThickness = new Thickness(Tok.W.Hairline),
            BorderBrush = Tok.Grad.EmbossInset,
            Padding = new Thickness(Tok.S.S2),
            Child = grid,
        };
    }

    private Control KindChips()
    {
        _kindChips = Segmented<DictionaryKind?>(
        [
            (null, "All", "kind-all"),
            (DictionaryKind.Term, "Words", "kind-term"),
            (DictionaryKind.Fix, "Corrections", "kind-fix"),
            (DictionaryKind.Shortcut, "Shortcuts", "kind-shortcut"),
        ], () => _kind, k => KindFilter = k, r => _restyleKinds = r);
        _kindChips.Margin = new Thickness(0, 0, 0, Tok.S.S12);
        return _kindChips;
    }

    private void RefreshDictionary(string query)
    {
        _filterButton.IsVisible = false;
        _addButton.IsVisible = true;
        _kindChips.IsVisible = true;
        _list.Spacing = 0;
        _list.Margin = default;

        var all = _dictionary.Entries;
        var results = all
            .Where(e => _kind is null || e.Kind == _kind)
            .Where(e => query.Length == 0
                || e.Match.Contains(query, StringComparison.OrdinalIgnoreCase)
                || e.Written.Contains(query, StringComparison.OrdinalIgnoreCase))
            .ToList();

        // The rows sit in one card; empty states and examples stand alone.
        var carded = results.Count > 0;
        _listHost.Background = carded ? Tok.C.Surface : null;
        _listHost.BorderBrush = Tok.C.Hairline;
        _listHost.BorderThickness = carded ? new Thickness(Tok.W.Hairline) : default;

        var shown = Math.Min(results.Count, MaxRenderedRows);
        for (var i = 0; i < shown; i++)
            _list.Children.Add(DictionaryRow(results[i], i, isLast: i == shown - 1));
        AddOverflowNote(_list, results.Count);

        if (results.Count == 0)
        {
            if (_kind == DictionaryKind.Shortcut && query.Length == 0)
                _list.Children.Add(ShortcutExamples());
            else
                _list.Children.Add(EmptyState(
                    Icons.Insert(26, Tok.C.TextTertiary),
                    all.Count == 0 ? "Nothing taught yet" : "Nothing matches",
                    all.Count == 0
                        ? "Add a name, a product, or a phrase it keeps mishearing."
                        : query.Length > 0 ? $"No entry contains “{query}”."
                        : $"No {(_kind == DictionaryKind.Term ? "words" : "corrections")} yet."));
        }

        SetFooter($"{all.Count} {(all.Count == 1 ? "entry" : "entries")}", "Reveal dictionary.txt");
    }

    private Control DictionaryRow(DictionaryEntry e, int index, bool isLast)
    {
        var dot = new Border
        {
            Width = 7,
            Height = 7,
            CornerRadius = new CornerRadius(3.5),
            Background = e.IsEnabled ? Tok.Brand.Cycled(index) : Fade(Tok.C.TextTertiary, 0.4),
        };
        var kind = Tok.Text(Label(e.Kind), Tok.T.Micro, Tok.C.TextSecondary);
        kind.Width = 58;
        kind.Name = "dict-kind";

        var term = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*"), ColumnSpacing = Tok.S.S8 };
        term.Children.Add(At(Tok.Text(e.Match, Tok.T.Term,
            e.Kind == DictionaryKind.Term ? Tok.C.TextPrimary : Tok.C.TextSecondary), 0));
        if (e.Kind != DictionaryKind.Term)
        {
            term.Children.Add(At(e.Kind == DictionaryKind.Shortcut
                ? Icons.Insert(11, Tok.C.TextTertiary)
                : Icons.Arrow(11, Tok.C.TextTertiary), 1));
            // A multi-line shortcut shows on one line, breaks as ↵.
            var written = Tok.Text(e.Written.Replace("\r\n", "\n").Replace("\n", " ↵ "),
                Tok.T.Term, Tok.C.TextPrimary);
            written.TextTrimming = TextTrimming.CharacterEllipsis;
            term.Children.Add(At(written, 2));
        }
        term.Opacity = e.IsEnabled ? 1 : 0.5;

        // Edit / Off / Delete show while the pointer is on the row.
        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = Tok.S.S16,
            Opacity = 0,
            Children =
            {
                Named(TextButton("Edit", Tok.C.TextSecondary, () => ShowEntryEditor(e, e.Kind)), "dict-edit"),
                Named(TextButton(e.IsEnabled ? "Off" : "On", Tok.C.TextSecondary, () => ToggleEntry(e)), "dict-toggle"),
                Named(TextButton("Delete", Tok.C.Danger, () => DeleteEntry(e), sound: Sfx.Delete), "dict-delete"),
            },
        };

        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto"),
            ColumnSpacing = Tok.S.S12,
            Children = { At(dot, 0), At(kind, 1), At(term, 2), At(actions, 3) },
        };
        var row = new Border
        {
            MinHeight = Tok.L.RowMinHeight,
            Padding = new Thickness(Tok.S.S12, 0),
            Background = Brushes.Transparent,
            Child = grid,
        };
        row.PointerEntered += (_, _) => { row.Background = Tok.C.SurfaceRaised; actions.Opacity = 1; };
        row.PointerExited += (_, _) => { row.Background = Brushes.Transparent; actions.Opacity = 0; };
        row.DoubleTapped += (_, _) => ShowEntryEditor(e, e.Kind);
        if (isLast) return row;

        var rule = new Border
        {
            Height = Tok.W.Hairline,
            Background = Tok.C.Hairline,
            Margin = new Thickness(Tok.S.S12, 0),
            VerticalAlignment = VerticalAlignment.Bottom,
            IsHitTestVisible = false,
        };
        return new Panel { Children = { row, rule } };
    }

    /// <summary>Under the Shortcuts filter, before there are any: what a
    /// shortcut is, by example. Clicking one opens the editor with it.</summary>
    private Control ShortcutExamples()
    {
        var panel = new StackPanel();
        panel.Children.Add(new Border
        {
            Padding = new Thickness(Tok.S.S12),
            Child = SheetHeading("Say a phrase, get saved text",
                "Say “my email” anywhere in a dictation and UFlow types the address instead. Click an example to start from it."),
        });
        foreach (var (said, typed) in new[]
                 {
                     ("my email", "you@example.com"),
                     ("my address", "House 12, Road 5\nDhanmondi, Dhaka 1209"),
                     ("my signature", "Best regards,\nYour Name"),
                     ("meeting link", "https://meet.google.com/abc-defg-hij"),
                 })
        {
            var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = Tok.S.S8 };
            line.Children.Add(Tok.Text($"“{said}”", Tok.T.Term, Tok.C.TextSecondary));
            line.Children.Add(Centered(Icons.Insert(11, Tok.C.TextTertiary)));
            line.Children.Add(Tok.Text(typed.Replace("\n", " ↵ "), Tok.T.Term, Tok.C.TextPrimary));
            var face = new Border
            {
                MinHeight = Tok.L.RowMinHeight,
                Padding = new Thickness(Tok.S.S12, 0),
                BorderThickness = new Thickness(0, Tok.W.Hairline, 0, 0),
                BorderBrush = Tok.C.Hairline,
                Background = Brushes.Transparent,
                Child = Centered(line),
            };
            var b = new DeckButton
            {
                Name = "shortcut-example",
                Content = face,
                Sound = Sfx.Add,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
            };
            b.HoverChanged += over => face.Background = over ? Tok.C.SurfaceRaised : Brushes.Transparent;
            var draft = new DictionaryEntry(DictionaryKind.Shortcut, said, typed);
            b.Click += (_, _) => ShowEntryEditor(null, DictionaryKind.Shortcut, draft);
            panel.Children.Add(b);
        }
        return new Border
        {
            Background = Tok.C.Surface,
            BorderBrush = Tok.C.Hairline,
            BorderThickness = new Thickness(Tok.W.Hairline),
            CornerRadius = new CornerRadius(Tok.R.Card),
            ClipToBounds = true,
            Child = panel,
        };
    }

    // -----------------------------------------------------------------
    // Editing. Rows act on the entry they show, found again in the full list
    // at click time: the same object if the file hasn't changed, else the
    // first equal line. A row's index in a filtered list says nothing about
    // where its entry sits in the file.
    // -----------------------------------------------------------------

    private static int IndexOfEntry(IReadOnlyList<DictionaryEntry> list, DictionaryEntry entry)
    {
        for (var i = 0; i < list.Count; i++)
            if (ReferenceEquals(list[i], entry)) return i;
        for (var i = 0; i < list.Count; i++)
            if (list[i] == entry) return i;
        return -1;
    }

    /// <summary>Replaces (or with null, removes) one entry, by identity.</summary>
    private void ReplaceEntry(DictionaryEntry entry, DictionaryEntry? with)
    {
        var list = _dictionary.Entries.ToList();
        var i = IndexOfEntry(list, entry);
        if (i < 0) { Refresh(); return; } // gone already (edited elsewhere)
        if (with is null) list.RemoveAt(i);
        else list[i] = with;
        _dictionary.Save(list);
        Refresh();
    }

    private void ToggleEntry(DictionaryEntry e) => ReplaceEntry(e, e with { IsEnabled = !e.IsEnabled });

    private void DeleteEntry(DictionaryEntry e) => ReplaceEntry(e, null);

    /// <summary>The add/edit sheet. <paramref name="editing"/> null adds a new
    /// entry of <paramref name="kind"/>, optionally from an example.</summary>
    private void ShowEntryEditor(DictionaryEntry? editing, DictionaryKind kind, DictionaryEntry? draft = null)
    {
        var source = editing ?? draft;
        var match = PlainTextBox();
        match.Name = "editor-match";
        match.Text = source?.Match ?? "";
        var replacement = PlainTextBox();
        replacement.Name = "editor-replacement";
        replacement.Text = source is { Kind: not DictionaryKind.Term } ? source.Written : "";
        var state = kind;

        var fields = new StackPanel { Spacing = Tok.S.S8 };
        var help = new TextBlock
        {
            FontSize = Tok.T.Caption.Size,
            FontWeight = Tok.T.Caption.Weight,
            FontFamily = Tok.F.Ui,
            Foreground = Tok.C.TextTertiary,
            TextWrapping = TextWrapping.Wrap,
        };
        var warning = new TextBlock
        {
            FontSize = Tok.T.Caption.Size,
            FontFamily = Tok.F.Ui,
            Foreground = Tok.C.TextSecondary,
            TextWrapping = TextWrapping.Wrap,
        };
        var risk = new Border
        {
            Background = Fade(Tok.C.Warning, 0.10),
            CornerRadius = new CornerRadius(Tok.R.Chip),
            Padding = new Thickness(Tok.S.S8),
            Child = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("Auto,*"),
                ColumnSpacing = Tok.S.S8,
                Children = { Icons.Warning(12, Tok.C.Warning), At(warning, 1) },
            },
        };
        var title = Tok.Text("", Tok.T.Tab, Tok.C.TextPrimary);
        DeckButton save = null!;
        save = TextButton(editing is null ? "Add" : "Save", Tok.C.Accent, () => Save(), bordered: true, sound: Sfx.Add);
        save.Name = "editor-save";

        void Layout()
        {
            title.Text = (editing is null
                ? state == DictionaryKind.Shortcut ? "New shortcut" : "New entry"
                : state == DictionaryKind.Shortcut ? "Edit shortcut" : "Edit entry").ToUpperInvariant();
            fields.Children.Clear();
            fields.Children.Add(Field(state switch
            {
                DictionaryKind.Fix => "When you hear",
                DictionaryKind.Shortcut => "When you say",
                _ => "Word or phrase",
            }, Detached(match)));
            match.Watermark = state switch
            {
                DictionaryKind.Fix => "cloud code",
                DictionaryKind.Shortcut => "my email",
                _ => "Anthropic",
            };
            if (state == DictionaryKind.Fix)
            {
                replacement.Watermark = "Claude Code";
                fields.Children.Add(Field("Write", Detached(replacement)));
            }
            if (state == DictionaryKind.Shortcut)
            {
                replacement.Watermark = "me@example.com";
                fields.Children.Add(Field("Type", Detached(replacement), lines: 4));
            }
            help.Text = state switch
            {
                DictionaryKind.Term => "Fed to the speech engine as a hint, and its spelling is enforced afterwards.",
                DictionaryKind.Fix => "Matched whole-word and case-insensitively. Spaces, hyphens or nothing at all between the words all count.",
                _ => "Say the phrase anywhere in a dictation and UFlow types this instead: an email address, a signature, an address over several lines. Pick a phrase you wouldn't say by accident.",
            };
            Validate();
        }

        void Validate()
        {
            var m = (match.Text ?? "").Trim();
            var r = (replacement.Text ?? "").Trim();
            var ok = m.Length > 0 && (state == DictionaryKind.Term || r.Length > 0);
            save.IsEnabled = ok;
            save.Opacity = ok ? 1 : 0.45;
            var risky = state != DictionaryKind.Shortcut && m.Length > 0 && DictionaryStore.IsRiskyTerm(m);
            risk.IsVisible = risky;
            if (risky)
                warning.Text = $"“{m}” is an everyday word: a rule for it would change almost every dictation.";
        }

        void Save()
        {
            if (!save.IsEnabled) return;
            var m = (match.Text ?? "").Trim();
            var r = state == DictionaryKind.Shortcut
                ? (replacement.Text ?? "").Trim().Replace("\r\n", "\n")
                : (replacement.Text ?? "").Trim();
            var entry = new DictionaryEntry(state, m,
                state == DictionaryKind.Term ? null : r,
                editing?.IsEnabled ?? true);
            CloseSheet();
            if (editing is not null) ReplaceEntry(editing, entry);
            else
            {
                _dictionary.Save(_dictionary.Entries.Append(entry));
                Refresh();
            }
        }

        match.TextChanged += (_, _) => Validate();
        replacement.TextChanged += (_, _) => Validate();
        match.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Save(); e.Handled = true; } };

        var kinds = Segmented(
            new[] { DictionaryKind.Term, DictionaryKind.Fix, DictionaryKind.Shortcut }
                .Select(k => (k, KindName(k), $"editor-kind-{Label(k).ToLowerInvariant()}")),
            () => state, k => { state = k; Layout(); });

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = Tok.S.S16,
            HorizontalAlignment = HorizontalAlignment.Right,
            Children = { Named(TextButton("Cancel", Tok.C.TextSecondary, CloseSheet), "editor-cancel"), save },
        };

        Layout();
        ShowSheet(new StackPanel
        {
            Spacing = Tok.S.S16,
            Children = { title, kinds, fields, help, risk, buttons },
        }, 440);
        match.Focus();
    }

    /// <summary>Takes a text box out of the well it was in, so the editor can
    /// rebuild its fields when the kind changes without losing the text.</summary>
    private static TextBox Detached(TextBox box)
    {
        if (box.Parent is Border b) b.Child = null;
        return box;
    }

    /// <summary>The dictionary's add sheet (test hook; the + ADD key).</summary>
    public void ShowAddEntry(DictionaryKind kind = DictionaryKind.Term) => ShowEntryEditor(null, kind);
}

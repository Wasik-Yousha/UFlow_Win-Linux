using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using UFlow.Core;
using UFlow.Core.Audio;
using UFlow.UI.Deck;

namespace UFlow.UI;

/// <summary>
/// The boombox window: hardware deck between two speakers on top,
/// TRANSCRIPTIONS / DICTIONARY below, and Settings behind the gear at the
/// right of the tab strip. Built in code rather than XAML; the only images are
/// the logo mark and nameplate badge, embedded as resources.
///
/// Recordings started here go to history instead of being pasted — pasting
/// into ourselves is not what anyone wants. That rule lives in
/// <see cref="SessionController"/>; this window only picks the source.
///
/// The two list pages live in MainWindow.Transcriptions.cs and
/// MainWindow.Dictionary.cs; this file is the shell around them.
/// </summary>
public sealed partial class MainWindow : Window
{
    private readonly SessionController _session;
    private readonly HistoryStore _history;
    private readonly DictionaryService _dictionary;
    private readonly AppPaths _paths;
    private readonly ISettingsHost _settings;
    private readonly IWindowHost? _host;

    private readonly DeckView _deck = new();
    private readonly TextBox _search;
    private readonly Border _searchField;
    private readonly StackPanel _list = new() { Spacing = Tok.S.S8 };
    private readonly Border _listHost = new();
    private readonly TextBlock _count;
    private readonly DeckButton _tabTranscriptions;
    private readonly DeckButton _tabDictionary;
    private readonly DeckButton _gear;
    private readonly Border _gearFace;
    private readonly Avalonia.Controls.Shapes.Path _gearIcon;
    private readonly Border _gearUnderline;
    private readonly DeckButton _footerAction;
    private Control _listPane = null!;
    private readonly Panel _pages = new();
    private SettingsView? _settingsView; // built on first open

    // Overlay layer: the drop highlight and the sheets.
    private readonly Control _dropOverlay;
    private readonly Grid _sheetLayer = new() { IsVisible = false };
    private readonly Border _sheetCard;

    // The "UFlow x.y.z is ready" strip under the tabs.
    private readonly Border _updateStrip;
    private readonly TextBlock _updateTitle;
    private readonly TextBlock _updateDetail;
    private readonly Control _updateButtons;
    private string? _update;
    private string? _dismissedUpdate;

    private bool _showingDictionary;
    private bool _showingSettings;

    private readonly Action<DictationPhase> _onPhase;
    private readonly Action<float> _onLevel;
    private readonly Action<TranscriptEntry> _onTranscript;
    private readonly Action<string> _onUpdate;
    private readonly Action<string> _onUpdateStatus;

    /// <param name="settings">Where Settings reads and saves. Defaults to the
    /// running agent; hosted without one (the headless UI tests), the page
    /// works on an in-memory copy.</param>
    /// <param name="host">Drops and the update strip. Defaults to the running
    /// agent; without one, drops are ignored and no update is offered.</param>
    public MainWindow(SessionController session, HistoryStore history,
        DictionaryService dictionary, AppPaths paths, ISettingsHost? settings = null,
        IWindowHost? host = null)
    {
        _session = session;
        _history = history;
        _dictionary = dictionary;
        _paths = paths;
        _settings = settings ?? (ISettingsHost?)App.Services ?? new MemorySettingsHost();
        _host = host ?? App.Services;

        Title = "UFlow";
        Icon = Tok.AppIcon;
        Width = Tok.L.WindowMinWidth;
        Height = Tok.L.WindowMinHeight;
        MinWidth = Tok.L.WindowMinWidth;
        MinHeight = Tok.L.WindowMinHeight;
        Background = Tok.C.AppBg;
        // Menus and the text box come from the Fluent theme: keep them on the
        // same side as the tokens, not on the OS's.
        RequestedThemeVariant = Tok.IsDark ? ThemeVariant.Dark : ThemeVariant.Light;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        _search = PlainTextBox("Search transcriptions");
        _search.Name = "search";
        _search.TextChanged += (_, _) => { StyleSearch(); Refresh(); };
        _search.GotFocus += (_, _) => StyleSearch();
        _search.LostFocus += (_, _) => StyleSearch();
        _searchField = SearchField(_search);

        _tabTranscriptions = Tab("Transcriptions", () => SwitchTo(dictionary: false));
        _tabTranscriptions.Name = "tab-transcriptions";
        _tabDictionary = Tab("Dictionary", () => SwitchTo(dictionary: true));
        _tabDictionary.Name = "tab-dictionary";
        _gearIcon = new Avalonia.Controls.Shapes.Path
        {
            Data = DeckParts.Gear(15),
            Width = 15,
            Height = 15,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _gearUnderline = Underline();
        _gearFace = new Border
        {
            Width = 34,
            Height = 30,
            CornerRadius = new CornerRadius(Tok.R.Panel),
            BorderThickness = new Thickness(Tok.W.Hairline),
            ClipToBounds = true,
            Child = new Grid { Children = { _gearIcon, _gearUnderline } },
        };
        _gear = new DeckButton { Name = "settings-gear", Content = _gearFace };
        _gear.Click += (_, _) => ToggleSettings();
        _gear.HoverChanged += _ => StyleTabs();
        ToolTip.SetTip(_gear, "Settings");
        _count = Tok.Text("", Tok.T.Count, Tok.C.TextSecondary);
        _footerAction = TextButton("Delete all", Tok.C.Danger, OnFooterAction, sound: Sfx.Delete);
        _footerAction.Name = "footer-action";

        _updateTitle = Tok.Text("", Tok.T.Tab, Tok.C.TextPrimary);
        _updateDetail = Tok.Text("", Tok.T.Caption, Tok.C.TextSecondary);
        _updateButtons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = Tok.S.S12,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                Named(TextButton("Later", Tok.C.TextSecondary, DismissUpdate), "update-later"),
                Named(TextButton("Update now", Tok.C.Accent, InstallUpdate, bordered: true), "update-now"),
            },
        };
        _updateStrip = UpdateStrip();

        _dropOverlay = DropOverlay();
        _sheetCard = new Border
        {
            Background = Tok.C.AppBg,
            CornerRadius = new CornerRadius(Tok.R.Control),
            BorderThickness = new Thickness(Tok.W.Hairline),
            BorderBrush = Tok.Grad.Emboss,
            BoxShadow = Tok.Sh.Popover,
            Padding = new Thickness(Tok.S.S20),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            MaxHeight = 560,
        };

        _deck.ToggleRequested += () => _session.ToggleNow(DictationSource.Window);

        Content = BuildLayout();

        // Voice notes dropped anywhere on the window.
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragEnterEvent, OnDragOver);
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DragLeaveEvent, (_, _) => SetDropHighlight(false));
        AddHandler(DragDrop.DropEvent, OnDrop);

        // The deck follows the live session wherever it was started from.
        // Handlers are kept so they can be detached: the appearance switch
        // discards this window and builds another, and a stale subscription
        // would keep it alive and keep posting to a dead visual tree.
        _onPhase = phase => Dispatcher.UIThread.Post(() =>
            _deck.SetPhase(phase, _session.RecordingStartedAt));
        _onLevel = level => Dispatcher.UIThread.Post(() => _deck.PushLevel(level));
        _onTranscript = _ => Dispatcher.UIThread.Post(Refresh);
        _onUpdate = v => Dispatcher.UIThread.Post(() => ShowUpdate(v));
        _onUpdateStatus = s => Dispatcher.UIThread.Post(() => ShowUpdateStatus(s));
        _session.PhaseChanged += _onPhase;
        _session.MicLevel += _onLevel;
        _session.TranscriptAdded += _onTranscript;
        if (_host is not null)
        {
            _host.UpdateAvailable += _onUpdate;
            _host.UpdateStatus += _onUpdateStatus;
            // The window is built lazily: the update may already be waiting.
            if (_host.AvailableUpdate is { } waiting) ShowUpdate(waiting);
        }

        // Closing the window only hides it: UFlow is a tray agent that happens
        // to have a window, not a window that happens to have a tray icon.
        // Quit sets _reallyClosing first so shutdown is not blocked by this.
        Closing += (_, e) =>
        {
            _settingsView?.CancelRecording();
            if (_reallyClosing) return;
            e.Cancel = true;
            Hide();
        };

        Refresh();
    }

    private Control BuildLayout()
    {
        // Three layers: the speakers behind everything, the deck and pages,
        // and on top the drop highlight and sheets.
        var root = new Panel();
        root.Children.Add(Speakers());

        var content = new DockPanel
        {
            Margin = new Thickness(Tok.L.SideInset, Tok.S.S12, Tok.L.SideInset, Tok.S.S16),
        };
        DockPanel.SetDock(_deck, Dock.Top);
        _deck.Margin = new Thickness(0, 0, 0, Tok.S.S8);
        content.Children.Add(_deck);

        // The tab strip is a strip of chassis with the tabs set into it as
        // keys; the gear at the right is one more key, at the same inset.
        var tabs = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        tabs.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = Tok.S.S8,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _tabTranscriptions, _tabDictionary },
        });
        var wordmark = Tok.Text("UFlow", Tok.T.Tab, Tok.C.Accent);
        wordmark.VerticalAlignment = VerticalAlignment.Center;
        var right = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = Tok.S.S8,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
            Children = { wordmark, DeckParts.Waveform(Tok.C.Accent), _gear },
        };
        Grid.SetColumn(right, 2);
        tabs.Children.Add(right);
        var strip = new Border
        {
            Height = Tok.L.TabStripHeight,
            Background = Tok.Grad.Chassis,
            CornerRadius = new CornerRadius(Tok.R.Panel),
            BorderThickness = new Thickness(Tok.W.Hairline),
            BorderBrush = Tok.Grad.Emboss,
            Padding = new Thickness(Tok.S.S12, 0),
            Margin = new Thickness(0, 0, 0, Tok.S.S8),
            Child = tabs,
        };
        DockPanel.SetDock(strip, Dock.Top);
        content.Children.Add(strip);

        DockPanel.SetDock(_updateStrip, Dock.Top);
        content.Children.Add(_updateStrip);

        // Below the strip: the list page, or Settings in its place.
        content.Children.Add(_pages);
        _listPane = BuildListPane();
        _pages.Children.Add(_listPane);
        root.Children.Add(content);

        root.Children.Add(_dropOverlay);
        _sheetLayer.Background = new SolidColorBrush(Colors.Black, Tok.IsDark ? 0.45 : 0.22);
        _sheetLayer.Children.Add(_sheetCard);
        // A click on the dimmed window outside the sheet dismisses it.
        _sheetLayer.PointerPressed += (_, e) =>
        {
            if (e.Source == _sheetLayer) CloseSheet();
        };
        root.Children.Add(_sheetLayer);
        return root;
    }

    /// <summary>The speakers sit behind the chassis and run past its lower
    /// edge, exactly as they do on the real cabinet: a third of each cone is
    /// off the window, the rest shows round the ends of the deck.</summary>
    private static Control Speakers()
    {
        var d = Tok.L.SpeakerDiameter;
        var layer = new Panel { IsHitTestVisible = false, ClipToBounds = true };
        layer.Children.Add(new SpeakerGrille
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(-d * 0.34, Tok.S.S20, 0, 0),
        });
        layer.Children.Add(new SpeakerGrille
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, Tok.S.S20, -d * 0.34, 0),
        });
        return layer;
    }

    private Control BuildListPane()
    {
        var root = new DockPanel();

        var searchRow = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"),
            ColumnSpacing = Tok.S.S12,
            Margin = new Thickness(0, 0, 0, Tok.S.S12),
        };
        searchRow.Children.Add(_searchField);
        searchRow.Children.Add(At(FilterButton(), 1));
        searchRow.Children.Add(At(AddButton(), 2));
        DockPanel.SetDock(searchRow, Dock.Top);
        root.Children.Add(searchRow);

        var kinds = KindChips();
        DockPanel.SetDock(kinds, Dock.Top);
        root.Children.Add(kinds);

        var footer = new Border
        {
            Height = Tok.L.FooterHeight,
            Background = Tok.C.Surface,
            BorderBrush = Tok.C.Hairline,
            BorderThickness = new Thickness(Tok.W.Hairline),
            CornerRadius = new CornerRadius(Tok.R.Card),
            Padding = new Thickness(Tok.S.S12, 0),
            Margin = new Thickness(0, Tok.S.S12, 0, 0),
            Child = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                Children = { At(_count, 0), At(_footerAction, 1) },
            },
        };
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);

        _listHost.CornerRadius = new CornerRadius(Tok.R.Card);
        _listHost.ClipToBounds = true;
        _listHost.Child = new ScrollViewer
        {
            Content = _list,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        root.Children.Add(_listHost);
        return root;
    }

    // -----------------------------------------------------------------
    // Tabs
    // -----------------------------------------------------------------

    /// <summary>A tab key: raised, lit with an accent underline when chosen.</summary>
    private DeckButton Tab(string label, Action onClick)
    {
        var b = new DeckButton
        {
            Content = new Border
            {
                Height = 30,
                CornerRadius = new CornerRadius(Tok.R.Panel),
                BorderThickness = new Thickness(Tok.W.Hairline),
                BorderBrush = Tok.Grad.Emboss,
                ClipToBounds = true,
                Child = new Grid
                {
                    Children =
                    {
                        new Border
                        {
                            Padding = new Thickness(Tok.S.S16, 0),
                            Child = Centered(Tok.Text(label, Tok.T.Tab)),
                        },
                        Underline(),
                    },
                },
            },
        };
        b.Click += (_, _) => onClick();
        b.HoverChanged += _ => StyleTabs();
        return b;
    }

    private static Control Centered(Control c)
    {
        c.VerticalAlignment = VerticalAlignment.Center;
        return c;
    }

    private static Border Underline() => new()
    {
        Height = Tok.W.Medium,
        Background = Tok.C.Accent,
        VerticalAlignment = VerticalAlignment.Bottom,
    };

    /// <summary>Switches to the dictionary tab (also the smoke test's entry point).</summary>
    public void ShowDictionary() => SwitchTo(dictionary: true);

    /// <summary>Switches back to the transcriptions tab.</summary>
    public void ShowTranscriptions() => SwitchTo(dictionary: false);

    private void SwitchTo(bool dictionary)
    {
        if (_showingSettings) SetSettingsShown(false);
        if (_showingDictionary != dictionary) _search.Text = "";
        _showingDictionary = dictionary;
        _search.Watermark = dictionary ? "Search dictionary" : "Search transcriptions";
        Refresh();
    }

    /// <summary>The gear: press to open Settings, press again to go back to
    /// the page you came from (the Mac's toggle).</summary>
    public void ToggleSettings() => SetSettingsShown(!_showingSettings);

    /// <summary>Opens Settings, optionally with More settings folded open
    /// (where an appearance change lands, and the screenshot tests).</summary>
    public void ShowSettings(bool expandMore = false)
    {
        SetSettingsShown(true);
        if (expandMore && _settingsView is { } v) v.MoreExpanded = true;
    }

    public bool IsShowingSettings => _showingSettings;

    /// <summary>The Settings page, once it has been opened.</summary>
    public SettingsView? SettingsPage => _settingsView;

    private void SetSettingsShown(bool show)
    {
        if (show && _settingsView is null)
        {
            _settingsView = new SettingsView(_settings, _paths);
            _pages.Children.Add(_settingsView);
        }
        if (!show) _settingsView?.CancelRecording();
        _showingSettings = show;
        _listPane.IsVisible = !show;
        if (_settingsView is { } v) v.IsVisible = show;
        if (show) StyleTabs();
        else Refresh();
    }

    private void StyleTabs()
    {
        void Style(DeckButton b, bool active)
        {
            if (b.Content is not Border { Child: Grid g } face) return;
            face.Background = active || b.IsPointerOver ? Tok.C.PanelFace : Brushes.Transparent;
            if (g.Children[0] is Border { Child: TextBlock tb })
                tb.Foreground = active ? Tok.C.Accent : Tok.C.TextSecondary;
            g.Children[1].IsVisible = active;
        }
        Style(_tabTranscriptions, !_showingSettings && !_showingDictionary);
        Style(_tabDictionary, !_showingSettings && _showingDictionary);
        StyleGear();
    }

    /// <summary>The gear sinks into a lit well while Settings is open and pops
    /// back out when pressed again.</summary>
    private void StyleGear()
    {
        var open = _showingSettings;
        var over = _gear.IsPointerOver;
        _gearFace.BorderBrush = open ? Tok.Grad.EmbossInset : Tok.Grad.Emboss;
        _gearFace.Background = open ? Tok.C.Field : over ? Tok.C.PanelFace : Brushes.Transparent;
        // Pressed in: a hair lower than its neighbours.
        _gearFace.RenderTransform = open ? new TranslateTransform(0, 1) : null;
        _gearIcon.Fill = open || over ? Tok.C.Accent : Tok.C.TextSecondary;
        _gearUnderline.IsVisible = open;
        ToolTip.SetTip(_gear, open ? "Close Settings" : "Settings");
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
        if (_showingDictionary) RefreshDictionary(query);
        else RefreshTranscriptions(query);
    }

    private void AddOverflowNote(Panel list, int total)
    {
        if (total <= MaxRenderedRows) return;
        list.Children.Add(Note(
            $"Showing the newest {MaxRenderedRows} of {total}. Search to narrow it down."));
    }

    private void SetFooter(string count, string? action)
    {
        _count.Text = count.ToUpperInvariant();
        _footerAction.IsVisible = action is not null;
        if (action is not null && _footerAction.Content is Border { Child: TextBlock tb })
            tb.Text = action.ToUpperInvariant();
    }

    // -----------------------------------------------------------------
    // Shared furniture: search field, text buttons, cards, empty states
    // -----------------------------------------------------------------

    /// <summary>A TextBox with the Fluent chrome taken off (no border, no
    /// fill, no focus underline), for setting into our own wells.</summary>
    private static TextBox PlainTextBox(string? watermark = null)
    {
        var box = new TextBox
        {
            Watermark = watermark,
            Background = Brushes.Transparent,
            Foreground = Tok.C.TextPrimary,
            CaretBrush = Tok.C.Accent,
            SelectionBrush = new SolidColorBrush(((ISolidColorBrush)Tok.C.Accent).Color, 0.3),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            MinHeight = 0,
            FontSize = Tok.T.Body.Size,
            FontFamily = Tok.F.Ui,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        foreach (var state in new[] { "", ":pointerover", ":focus", ":disabled" })
        {
            box.Styles.Add(new Style(x => (state.Length == 0 ? x.OfType<TextBox>() : x.OfType<TextBox>().Class(state))
                .Template().OfType<Border>().Name("PART_BorderElement"))
            {
                Setters =
                {
                    new Setter(Border.BackgroundProperty, Brushes.Transparent),
                    new Setter(Border.BorderBrushProperty, Brushes.Transparent),
                    new Setter(Border.BorderThicknessProperty, new Thickness(0)),
                },
            });
            box.Styles.Add(new Style(x => (state.Length == 0 ? x.OfType<TextBox>() : x.OfType<TextBox>().Class(state))
                .Template().OfType<TextBlock>().Name("PART_Watermark"))
            {
                Setters = { new Setter(TextBlock.ForegroundProperty, Tok.C.TextSecondary) },
            });
            box.Styles.Add(new Style(x => (state.Length == 0 ? x.OfType<TextBox>() : x.OfType<TextBox>().Class(state)))
            {
                Setters = { new Setter(TextBox.ForegroundProperty, Tok.C.TextPrimary) },
            });
        }
        return box;
    }

    /// <summary>The recessed search well: magnifier, field, and a clear
    /// button once there is something to clear. Outlined in the accent.</summary>
    private Border SearchField(TextBox box)
    {
        var clear = new DeckButton
        {
            Name = "search-clear",
            IsVisible = false,
            VerticalAlignment = VerticalAlignment.Center,
            Content = new Grid
            {
                Children = { Icons.Clear(14, Tok.C.TextTertiary), Icons.Cross(14, Tok.C.Field) },
            },
        };
        clear.Click += (_, _) => box.Text = "";
        ToolTip.SetTip(clear, "Clear search");
        box.TextChanged += (_, _) => clear.IsVisible = !string.IsNullOrEmpty(box.Text);

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = Tok.S.S8 };
        grid.Children.Add(Icons.Search(14, Tok.C.TextTertiary));
        grid.Children.Add(At(box, 1));
        grid.Children.Add(At(clear, 2));
        box.VerticalAlignment = VerticalAlignment.Stretch;
        return new Border
        {
            Height = Tok.L.SearchHeight,
            Background = Tok.C.Field,
            CornerRadius = new CornerRadius(Tok.R.Control),
            BorderThickness = new Thickness(Tok.W.Medium),
            BorderBrush = Tok.C.FocusRing,
            Padding = new Thickness(Tok.S.S12, 0),
            Child = grid,
            Cursor = new Cursor(StandardCursorType.Ibeam),
        };
    }

    private void StyleSearch() =>
        _searchField.BorderBrush = _search.IsFocused ? Tok.C.Accent : Tok.C.FocusRing;

    /// <summary>The small uppercase actions: COPY, DELETE ALL, + ADD, EDIT.
    /// Bordered ones get a thin outline in their own tint.</summary>
    private static DeckButton TextButton(string label, IBrush tint, Action onClick,
        bool bordered = false, Sfx? sound = Sfx.TabSwitch)
    {
        var text = Tok.Text(label, Tok.T.Button, tint);
        var color = ((ISolidColorBrush)tint).Color;
        var face = new Border
        {
            Padding = bordered ? new Thickness(Tok.S.S8, Tok.S.S4) : new Thickness(0, Tok.S.S4),
            CornerRadius = new CornerRadius(Tok.R.Chip),
            BorderThickness = new Thickness(bordered ? Tok.W.Hairline : 0),
            BorderBrush = new SolidColorBrush(color, 0.45),
            Background = Brushes.Transparent,
            Child = text,
        };
        var b = new DeckButton { Content = face, Sound = sound, VerticalAlignment = VerticalAlignment.Center };
        b.HoverChanged += over =>
        {
            text.Foreground = over ? Tok.C.AccentPressed : tint;
            face.BorderBrush = new SolidColorBrush(color, over ? 0.9 : 0.45);
        };
        b.Click += (_, _) => onClick();
        return b;
    }

    /// <summary>A square key beside the search field holding one glyph.</summary>
    private static DeckButton IconKey(Control glyph, string name, string tip)
    {
        var b = new DeckButton
        {
            Name = name,
            Content = new Border
            {
                Width = Tok.L.SearchHeight,
                Height = Tok.L.SearchHeight,
                CornerRadius = new CornerRadius(Tok.R.Control),
                BorderThickness = new Thickness(Tok.W.Hairline),
                BorderBrush = Brushes.Transparent,
                Background = Brushes.Transparent,
                Child = glyph,
            },
        };
        // A bare glyph at rest, as in the Mac's window; a raised key under the pointer.
        b.HoverChanged += over =>
        {
            if (b.Content is not Border face) return;
            face.Background = over ? Tok.C.SurfaceRaised : Brushes.Transparent;
            face.BorderBrush = over ? Tok.Grad.Emboss : Brushes.Transparent;
        };
        ToolTip.SetTip(b, tip);
        return b;
    }

    private static Control Named(Control c, string name)
    {
        c.Name = name;
        return c;
    }

    private static Control At(Control c, int column)
    {
        Grid.SetColumn(c, column);
        c.VerticalAlignment = VerticalAlignment.Center;
        return c;
    }

    private static IBrush Fade(IBrush b, double opacity) =>
        new SolidColorBrush(((ISolidColorBrush)b).Color, opacity);

    private static Control EmptyState(Control icon, string title, string detail)
    {
        var t = Tok.Text(title, Tok.T.Meta, Tok.C.TextSecondary);
        t.HorizontalAlignment = HorizontalAlignment.Center;
        return new StackPanel
        {
            Spacing = Tok.S.S8,
            Margin = new Thickness(Tok.S.S32),
            HorizontalAlignment = HorizontalAlignment.Center,
            Children =
            {
                icon,
                t,
                new TextBlock
                {
                    Text = detail,
                    FontSize = Tok.T.Body.Size,
                    FontFamily = Tok.F.Ui,
                    Foreground = Tok.C.TextTertiary,
                    TextAlignment = TextAlignment.Center,
                    TextWrapping = TextWrapping.Wrap,
                    MaxWidth = 520,
                    HorizontalAlignment = HorizontalAlignment.Center,
                },
            },
        };
    }

    private static Control Note(string message) => new Border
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

    // -----------------------------------------------------------------
    // Sheets: Correct text…, the dictionary editor
    // -----------------------------------------------------------------

    private Action? _sheetClosed;

    /// <summary>A sheet is open over the window.</summary>
    public bool IsSheetOpen => _sheetLayer.IsVisible;

    private void ShowSheet(Control content, double width, Action? closed = null)
    {
        _sheetCard.Width = width;
        _sheetCard.Child = content;
        _sheetLayer.IsVisible = true;
        _sheetClosed = closed;
    }

    private void CloseSheet()
    {
        if (!_sheetLayer.IsVisible) return;
        _sheetLayer.IsVisible = false;
        _sheetCard.Child = null;
        var closed = _sheetClosed;
        _sheetClosed = null;
        closed?.Invoke();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape && IsSheetOpen)
        {
            CloseSheet();
            e.Handled = true;
            return;
        }
        base.OnKeyDown(e);
    }

    /// <summary>The sheet's title over its explanation.</summary>
    private static Control SheetHeading(string title, string? detail)
    {
        var panel = new StackPanel { Spacing = Tok.S.S8 };
        panel.Children.Add(Tok.Text(title, Tok.T.Tab, Tok.C.TextPrimary));
        if (detail is not null)
            panel.Children.Add(new TextBlock
            {
                Text = detail,
                FontSize = Tok.T.Caption.Size,
                FontWeight = Tok.T.Caption.Weight,
                FontFamily = Tok.F.Ui,
                Foreground = Tok.C.TextSecondary,
                TextWrapping = TextWrapping.Wrap,
            });
        return panel;
    }

    /// <summary>A labelled input well, as in the Mac's sheets.</summary>
    private static Control Field(string? label, TextBox box, int lines = 1)
    {
        box.AcceptsReturn = lines > 1;
        box.TextWrapping = lines > 1 ? TextWrapping.Wrap : TextWrapping.NoWrap;
        box.VerticalContentAlignment = lines > 1 ? VerticalAlignment.Top : VerticalAlignment.Center;
        var well = new Border
        {
            MinHeight = lines > 1 ? Math.Max(Tok.L.SearchHeight, lines * 20 + Tok.S.S16) : Tok.L.SearchHeight,
            Background = Tok.C.Field,
            CornerRadius = new CornerRadius(Tok.R.Panel),
            BorderThickness = new Thickness(Tok.W.Hairline),
            BorderBrush = Tok.Grad.EmbossInset,
            Padding = new Thickness(Tok.S.S8, lines > 1 ? Tok.S.S8 : 0),
            Child = box,
        };
        if (label is null) return well;
        return new StackPanel
        {
            Spacing = Tok.S.S4,
            Children = { Tok.Text(label, Tok.T.Micro, Tok.C.TextSecondary), well },
        };
    }

    // -----------------------------------------------------------------
    // Drag and drop: voice notes dropped on the window
    // -----------------------------------------------------------------

    private Control DropOverlay()
    {
        var title = Tok.Text("Drop to transcribe", Tok.T.Tab, Tok.C.TextPrimary);
        title.HorizontalAlignment = HorizontalAlignment.Center;
        var detail = Tok.Text("Voice notes from WhatsApp or Telegram, Voice Memos, .m4a, .mp3, .wav",
            Tok.T.Caption, Tok.C.TextSecondary);
        detail.HorizontalAlignment = HorizontalAlignment.Center;
        return new Panel
        {
            IsVisible = false,
            IsHitTestVisible = false,
            Background = Fade(Tok.C.AppBg, 0.88),
            Children =
            {
                new Border
                {
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Padding = new Thickness(Tok.S.S32),
                    Background = Tok.C.Surface,
                    CornerRadius = new CornerRadius(Tok.R.Panel),
                    BorderThickness = new Thickness(Tok.W.Hairline),
                    BorderBrush = Tok.Grad.Emboss,
                    BoxShadow = Tok.Sh.Popover,
                    Child = new StackPanel
                    {
                        Spacing = Tok.S.S8,
                        Children =
                        {
                            Icons.DropAudio(34, new SolidColorBrush(Tok.Brand.Vermilion)),
                            title,
                            detail,
                        },
                    },
                },
            },
        };
    }

    /// <summary>Files are being dragged over the window.</summary>
    public bool IsDropHighlighted => _dropOverlay.IsVisible;

    /// <summary>Shows or hides the drop highlight (drag events, and tests).</summary>
    public void SetDropHighlight(bool on) => _dropOverlay.IsVisible = on;

    /// <summary>Takes the audio files out of a drop and hands them to the
    /// agent to transcribe. Returns how many were audio.</summary>
    public int AcceptDroppedFiles(IEnumerable<string> paths)
    {
        SetDropHighlight(false);
        var audio = paths.Where(AudioFileDecoder.IsAudioFile).ToList();
        if (audio.Count > 0 && _host is { } host)
            Dispatcher.UIThread.Post(async () =>
            {
                try { await host.TranscribeFilesAsync(audio); }
                catch (Exception ex) { Log.Warn("window", $"drop failed: {ex.GetType().Name}"); }
            });
        if (audio.Count > 0 && _showingSettings) SetSettingsShown(false);
        if (audio.Count > 0 && _showingDictionary) SwitchTo(dictionary: false);
        return audio.Count;
    }

#pragma warning disable CS0618 // IDataObject.GetFiles: the 11.x drop API
    private static IEnumerable<string> DroppedPaths(DragEventArgs e) =>
        e.Data.GetFiles()?.Select(f => f.TryGetLocalPath()).OfType<string>() ?? [];
#pragma warning restore CS0618

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        var any = DroppedPaths(e).Any(AudioFileDecoder.IsAudioFile);
        e.DragEffects = any ? DragDropEffects.Copy : DragDropEffects.None;
        SetDropHighlight(any);
    }

    private void OnDrop(object? sender, DragEventArgs e)
    {
        e.DragEffects = AcceptDroppedFiles(DroppedPaths(e)) > 0 ? DragDropEffects.Copy : DragDropEffects.None;
    }

    // -----------------------------------------------------------------
    // Update strip
    // -----------------------------------------------------------------

    private Border UpdateStrip()
    {
        _updateTitle.VerticalAlignment = VerticalAlignment.Center;
        _updateDetail.VerticalAlignment = VerticalAlignment.Center;
        _updateDetail.TextTrimming = TextTrimming.CharacterEllipsis;
        var lamp = DeckParts.Lamp(true, 8);
        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto"),
            ColumnSpacing = Tok.S.S12,
            Children = { lamp, At(_updateTitle, 1), At(_updateDetail, 2), At(_updateButtons, 3) },
        };
        return new Border
        {
            Name = "update-strip",
            IsVisible = false,
            Height = 40,
            Background = Tok.C.PanelFace,
            CornerRadius = new CornerRadius(Tok.R.Panel),
            BorderThickness = new Thickness(Tok.W.Hairline),
            BorderBrush = Tok.Grad.Emboss,
            Padding = new Thickness(Tok.S.S16, 0),
            Margin = new Thickness(0, 0, 0, Tok.S.S8),
            Child = grid,
        };
    }

    /// <summary>The "UFlow x.y.z is ready" strip is showing.</summary>
    public bool IsUpdateStripVisible => _updateStrip.IsVisible;

    private const string UpdateBlurb = "One click: UFlow updates and reopens. Settings stay.";

    private void ShowUpdate(string version)
    {
        _update = version;
        if (_dismissedUpdate == version) return; // "Later" holds for this version only
        _updateTitle.Text = $"UFlow {version} is ready".ToUpperInvariant();
        _updateDetail.Text = UpdateBlurb;
        _updateButtons.IsVisible = true;
        _updateStrip.IsVisible = true;
    }

    private void ShowUpdateStatus(string status)
    {
        if (!_updateStrip.IsVisible) return;
        _updateDetail.Text = status;
        // The updater gave up and opened the download page: hand the strip's
        // keys back so it can be tried again or put off.
        if (status.StartsWith("Couldn't", StringComparison.Ordinal)) _updateButtons.IsVisible = true;
    }

    private void DismissUpdate()
    {
        _dismissedUpdate = _update;
        _updateStrip.IsVisible = false;
    }

    private void InstallUpdate()
    {
        if (_host is null) return;
        _updateButtons.IsVisible = false;
        _updateDetail.Text = "Updating…";
        _host.InstallUpdate();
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

    /// <summary>Shows a file in the file manager: selected in Explorer on
    /// Windows; elsewhere its folder opens (there is no portable "select").</summary>
    private static void RevealInFolder(string path)
    {
        try
        {
            if (OperatingSystem.IsWindows())
                System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{path}\"");
            else
                Reveal(Path.GetDirectoryName(path) ?? path);
        }
        catch (Exception ex) { Log.Warn("window", $"reveal failed: {ex.GetType().Name}"); }
    }

    private bool _reallyClosing;

    /// <summary>Shutdown and appearance-switch path: really closes the window
    /// and detaches it from the session.</summary>
    public void CloseForQuit()
    {
        _reallyClosing = true;
        _settingsView?.Detach();
        _session.PhaseChanged -= _onPhase;
        _session.MicLevel -= _onLevel;
        _session.TranscriptAdded -= _onTranscript;
        if (_host is not null)
        {
            _host.UpdateAvailable -= _onUpdate;
            _host.UpdateStatus -= _onUpdateStatus;
        }
        Close();
    }

    /// <summary>Tray "Open UFlow": show and focus, creating nothing new.</summary>
    public void Reveal()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
        if (_showingSettings) StyleTabs();
        else Refresh();
    }
}

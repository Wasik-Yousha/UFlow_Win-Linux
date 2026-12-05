using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using UFlow.Core;
using UFlow.Core.Bangla;
using UFlow.Core.Hooking;
using UFlow.UI.Deck;

namespace UFlow.UI;

/// <summary>
/// The Settings page under the deck, ported from the Mac's SettingsPage: the
/// same recessed modules, silkscreen labels and hardware controls as the rest
/// of the window. Everyday choices in two side-by-side modules (Shortcut,
/// General); the rest folded under More settings.
///
/// The page is rebuilt from the current settings after every change. Token
/// brushes are baked in when a control is built, and the whole page is a few
/// dozen controls, so rebuilding is simpler than keeping each one in sync.
/// </summary>
public sealed partial class SettingsView : UserControl
{
    private readonly ISettingsHost _host;
    private readonly AppPaths _paths;
    private readonly ScrollViewer _scroll;
    private readonly Action<Settings> _onSettings;
    private readonly Action<bool> _onHeld;

    private bool _moreExpanded;
    private bool _lampOn;
    private Border? _lamp;

    // Record a shortcut…
    private RecorderSlot? _recorder;
    private string? _recordMessage;

    /// <summary>Whose turn it is to take the recorder back out of the hotkey
    /// listener: the key thread (once the recorded key is released) or the UI
    /// (Cancel, leaving the page), whichever comes first.</summary>
    private sealed class RecorderSlot(HotkeyRecorder recorder)
    {
        public HotkeyRecorder Recorder { get; } = recorder;
        private int _installed = 1;
        public bool TakeInstalled() => Interlocked.Exchange(ref _installed, 0) == 1;
    }

    public SettingsView(ISettingsHost host, AppPaths paths)
    {
        _host = host;
        _paths = paths;
        _scroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            // Scrolls without a bar, like the Mac page: an overlay bar would sit
            // on top of the right-hand module.
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
        };
        Content = _scroll;

        _onSettings = _ => Rebuild();
        _onHeld = held => Dispatcher.UIThread.Post(() =>
        {
            _lampOn = held;
            if (_lamp is { } l) DeckParts.SetLamp(l, held);
        });
        _host.SettingsChanged += _onSettings;
        AttachCleanup();
        if (_host.Hotkey is { } hk)
        {
            hk.ChordHeldChanged += _onHeld;
            _lampOn = hk.ChordHeld;
        }

        Rebuild();
    }

    /// <summary>More settings folded open (also the screenshot tests' switch).</summary>
    public bool MoreExpanded
    {
        get => _moreExpanded;
        set
        {
            if (_moreExpanded == value) return;
            _moreExpanded = value;
            Rebuild();
        }
    }

    public bool IsRecording => _recorder is not null;

    /// <summary>Leaving the page or hiding the window: a recording in progress
    /// would otherwise hold the keyboard and leave the hotkey dead.</summary>
    public void CancelRecording()
    {
        if (_recorder is not { } slot) return;
        _recorder = null;
        Uninstall(slot);
        slot.Recorder.Cancel();
        Rebuild();
    }

    /// <summary>The window is going away: stop listening to the app.</summary>
    public void Detach()
    {
        if (_recorder is { } slot)
        {
            _recorder = null;
            Uninstall(slot);
        }
        _host.SettingsChanged -= _onSettings;
        DetachCleanup();
        if (_host.Hotkey is { } hk) hk.ChordHeldChanged -= _onHeld;
        DetachLanguage();
    }

    // -----------------------------------------------------------------
    // Layout
    // -----------------------------------------------------------------

    private void Rebuild()
    {
        var s = _host.Settings;
        var rack = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("1.25*,*"),
            RowDefinitions = new RowDefinitions("Auto,Auto"),
            ColumnSpacing = Tok.S.S16,
            RowSpacing = Tok.S.S16,
        };
        rack.Children.Add(Panel("Shortcut", ShortcutModule(s)));
        // Language beside Shortcut, as on the Mac (SettingsView.Language.cs).
        var language = Panel("Language", LanguageModule(s));
        Grid.SetColumn(language, 1);
        rack.Children.Add(language);
        // Second row as on the Mac: Clean-up | General.
        var general = Panel("General", GeneralModule(s));
        Grid.SetRow(general, 1);
        if (CleanupPanel(s) is { } cleanup)
        {
            Grid.SetRow(cleanup, 1);
            rack.Children.Add(cleanup);
            Grid.SetColumn(general, 1);
        }
        rack.Children.Add(general);

        var page = new StackPanel
        {
            Spacing = Tok.S.S16,
            Margin = new Thickness(0, Tok.S.S4, 0, Tok.S.S24),
            Children = { rack },
        };
        page.Children.Add(MoreModule(s));
        _scroll.Content = page;
    }

    /// <summary>A recessed module with a silkscreened title, like the deck's.</summary>
    private static Control Panel(string title, Control content) => new Border
    {
        Background = Tok.C.PanelFace,
        CornerRadius = new CornerRadius(Tok.R.Panel),
        BorderThickness = new Thickness(Tok.W.Hairline),
        BorderBrush = Tok.Grad.Emboss,
        Padding = new Thickness(Tok.S.S16, Tok.S.S8, Tok.S.S16, Tok.S.S16),
        Child = new StackPanel
        {
            Spacing = Tok.S.S12,
            Children = { DeckParts.SilkLabel(title), content },
        },
    };

    /// <summary>One line in a module: a name on the left, a control on the right.</summary>
    private static Control Row(string label, Control control)
    {
        var g = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = Tok.S.S12,
            MinHeight = 30,
        };
        var name = Tok.Text(label, Tok.T.Term, Tok.C.TextPrimary);
        name.VerticalAlignment = VerticalAlignment.Center;
        g.Children.Add(name);
        control.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(control, 1);
        g.Children.Add(control);
        return g;
    }

    /// <summary>Small explanatory text under a row.</summary>
    private static Control Note(string text, IBrush? tint = null)
    {
        var tb = Tok.Text(text, Tok.T.Caption, tint ?? Tok.C.TextSecondary);
        tb.TextWrapping = TextWrapping.Wrap;
        tb.LineHeight = Tok.T.Caption.Size + 5;
        return tb;
    }

    private static Control Column(params Control?[] children)
    {
        var p = new StackPanel { Spacing = Tok.S.S8 };
        foreach (var c in children)
            if (c is not null) p.Children.Add(c);
        return p;
    }

    // -----------------------------------------------------------------
    // Shortcut
    // -----------------------------------------------------------------

    private static readonly UKey[] KeyChoices =
    [
        UKey.Space, UKey.Enter, UKey.Tab, UKey.Escape,
        .. Enumerable.Range(0, 26).Select(i => UKey.A + i),
        .. Enumerable.Range(1, 9).Select(i => UKey.D0 + i), UKey.D0,
        .. Enumerable.Range(0, 20).Select(i => UKey.F1 + i),
        UKey.Left, UKey.Right, UKey.Up, UKey.Down,
    ];

    private static bool SameModifiers(IReadOnlyList<UKey> a, IReadOnlyList<UKey> b) =>
        a.ToHashSet().SetEquals(b);

    private static string HoldName(IReadOnlyList<UKey> modifiers) =>
        modifiers.Count == 0 ? "Nothing (F key alone)" : new HotkeyTrigger { Modifiers = modifiers }.DisplayName;

    private Control ShortcutModule(Settings s)
    {
        var trigger = s.EffectiveHotkey;
        var mode = HotkeyMachine.EffectiveMode(trigger, s.HotkeyMode);

        // The Hold menu, plus the current combination if it was recorded and
        // isn't one of the standard choices.
        var holds = HotkeyTrigger.HoldChoices.Select(m => (IReadOnlyList<UKey>)m).ToList();
        if (!holds.Any(m => SameModifiers(m, trigger.Modifiers))) holds.Insert(0, trigger.Modifiers);
        var hold = holds.First(m => SameModifiers(m, trigger.Modifiers));

        // Keys that make a valid shortcut with that Hold (no Shift + letter,
        // only F keys alone), plus a recorded key that isn't in the list.
        var keys = new List<UKey?>();
        if (trigger.Modifiers.Count > 0) keys.Add(null);
        var valid = KeyChoices
            .Where(k => new HotkeyTrigger { Modifiers = trigger.Modifiers, Key = k }.Problem is null)
            .ToList();
        if (trigger.Key is { } current && !valid.Contains(current)) keys.Add(current);
        keys.AddRange(valid.Select(k => (UKey?)k));

        var hk = _host.Hotkey;
        var canSwallow = hk?.CanSwallow ?? !OperatingSystem.IsLinux();
        string? leak = !canSwallow && trigger.Key is { } typed && !UKeys.IsFunctionKey(typed)
            ? $"Linux can't keep {UKeys.Name(typed)} from the app you're in, so it also types there. "
              + "Hold a key alone (Right Ctrl) or use an F key instead."
            : null;

        return Column(
            Row("Hold", Menu("hold", hold, holds, HoldName, SetHold)),
            Row("And press", Menu("key", trigger.Key, keys,
                k => k is { } key ? UKeys.Name(key) : "Nothing",
                k => _host.UpdateSettings(x => x with { Hotkey = x.EffectiveHotkey with { Key = k } }))),
            // Only a two-key shortcut can toggle: alone, every stray tap would record.
            trigger.Key is null ? null : Row("Mode", Segments("mode", mode,
                [(HotkeyMode.Hold, "Hold"), (HotkeyMode.Toggle, "Tap")],
                m => _host.UpdateSettings(x => x with { HotkeyMode = m }))),
            Note(trigger.Equals(HotkeyTrigger.Default) && mode == HotkeyMode.Hold
                ? "Hold Right Ctrl, talk, let go. No Right Ctrl? Pick another key under Hold."
                : mode == HotkeyMode.Toggle
                    ? "Tap once to start, tap again to stop."
                    : "Hold the shortcut while you talk; let go to stop."),
            leak is null ? null : Note(leak, Tok.C.Warning),
            RecordAndTestRow(hk),
            _recordMessage is { } msg ? Note(msg, Tok.C.Danger) : null);
    }

    private void SetHold(IReadOnlyList<UKey> modifiers)
    {
        _host.UpdateSettings(s =>
        {
            var t = s.EffectiveHotkey with { Modifiers = modifiers.ToArray() };
            if (t.Problem is not null) t = t with { Key = modifiers.Count == 0 ? UKey.F5 : null };
            return s with { Hotkey = t };
        });
    }

    /// <summary>
    /// Record a shortcut… on the left; on the right the Test lamp, lit while
    /// UFlow sees the shortcut held, labelled like the deck's REC lamp.
    /// </summary>
    private Control RecordAndTestRow(HotkeyService? hk)
    {
        var record = new StackPanel { Orientation = Orientation.Horizontal, Spacing = Tok.S.S8 };
        if (_recorder is not null)
        {
            var prompt = Tok.Text("Press your shortcut…", Tok.T.Caption, Tok.C.Accent);
            prompt.VerticalAlignment = VerticalAlignment.Center;
            record.Children.Add(prompt);
            record.Children.Add(TextButton("cancel-record", "Cancel", Tok.C.TextSecondary, bordered: false, CancelRecording));
        }
        else
        {
            record.Children.Add(TextButton("record", "Record a shortcut…", Tok.C.Accent, bordered: true, StartRecording));
        }

        _lamp = DeckParts.Lamp(hk is not null && _lampOn, 9);
        var hint = Tok.Text(hk is null ? "Keyboard listener off" : "Hold it to test",
            Tok.T.Caption, Tok.C.TextTertiary);
        var test = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = Tok.S.S6,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                Centered(hint),
                new Border { Width = Tok.S.S4 },
                _lamp,
                Centered(Tok.Text("Test", Tok.T.Hardware, Tok.C.TextSecondary)),
            },
        };
        ToolTip.SetTip(test, "Lights while UFlow sees your shortcut held.");

        var row = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            MinHeight = 30,
            Margin = new Thickness(0, Tok.S.S4, 0, 0),
        };
        record.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(record);
        Grid.SetColumn(test, 2);
        row.Children.Add(test);
        return row;
    }

    private void StartRecording()
    {
        var hk = _host.Hotkey;
        if (hk is null)
        {
            _recordMessage = "UFlow isn't listening to the keyboard right now, so it can't record a shortcut.";
            Rebuild();
            return;
        }
        CancelRecording();
        _recordMessage = null;
        // The keys about to be pressed may also reach this window (Linux):
        // nothing focused, so nothing types or gets pressed.
        TopLevel.GetTopLevel(this)?.FocusManager?.ClearFocus();

        var slot = new RecorderSlot(new HotkeyRecorder());
        slot.Recorder.Finished += r => Dispatcher.UIThread.Post(() => OnRecorded(slot, r));
        _recorder = slot;
        hk.SetRecorder((key, down) =>
        {
            // Key thread, under the listener's lock: decide fast, post the rest.
            var action = slot.Recorder.OnKey(key, down);
            if (slot.Recorder.CanUninstall && slot.TakeInstalled()) hk.SetRecorder(null);
            return action;
        });
        Rebuild();
    }

    private void OnRecorded(RecorderSlot slot, HotkeyRecordResult result)
    {
        if (!ReferenceEquals(slot, _recorder)) return; // cancelled meanwhile
        _recorder = null;
        // Normally the key thread takes the recorder out when the key comes
        // back up; if that release was lost, don't leave the hotkey dead.
        DispatcherTimer.RunOnce(() => Uninstall(slot), TimeSpan.FromSeconds(1.5));

        if (result.Trigger is { } t)
        {
            _recordMessage = null;
            _host.UpdateSettings(s => s with { Hotkey = t });
            return; // SettingsChanged rebuilds the page
        }
        _recordMessage = result.Problem; // null when cancelled with Esc
        Rebuild();
    }

    private void Uninstall(RecorderSlot slot)
    {
        if (slot.TakeInstalled()) _host.Hotkey?.SetRecorder(null);
    }

    // -----------------------------------------------------------------
    // General
    // -----------------------------------------------------------------

    private Control GeneralModule(Settings s) => Column(
        Row("Sounds", Switch("sounds", s.Sounds, on => _host.UpdateSettings(x => x with { Sounds = on }))),
        Row("Open at login", Switch("open-at-login", s.OpenAtLogin,
            on => _host.UpdateSettings(x => x with { OpenAtLogin = on }))),
        Note("Ctrl+Alt+V pastes your last dictation again. Everything runs on this computer; nothing you say leaves it."));

    // -----------------------------------------------------------------
    // More settings
    // -----------------------------------------------------------------

    private Control MoreModule(Settings s)
    {
        var tint = _moreExpanded ? Tok.C.Accent : Tok.C.TextSecondary;
        var header = new DeckButton
        {
            Name = "more",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = Tok.S.S8,
                Height = 28,
                Children =
                {
                    DeckParts.Disclosure(_moreExpanded, tint),
                    Centered(Tok.Text("More settings", Tok.T.Tab, tint)),
                },
            },
        };
        header.Click += (_, _) => MoreExpanded = !MoreExpanded;

        var body = new StackPanel { Spacing = Tok.S.S12, Children = { header } };
        if (_moreExpanded)
        {
            var columns = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("*,*"),
                ColumnSpacing = Tok.S.S32,
                Margin = new Thickness(0, 0, 0, Tok.S.S8),
            };
            columns.Children.Add(Column(
                CleanupModelRow(),
                PolishRow(s),
                Row("Leave out spoken padding", Switch("drop-padding", s.DropPadding,
                    on => _host.UpdateSettings(x => x with { DropPadding = on }))),
                Row("Format for the app I'm in", Switch("format-for-app", s.FormatForApp,
                    on => _host.UpdateSettings(x => x with { FormatForApp = on }))),
                s.Language.UsesWhisper()
                    ? Row("Transcribe long Bangla while I talk", Switch("chunk-bangla", s.ChunkBanglaWhileTalking,
                        on => _host.UpdateSettings(x => x with { ChunkBanglaWhileTalking = on })))
                    : null,
                Row("Appearance", Segments("appearance", s.Appearance,
                    [(Appearance.System, "Auto"), (Appearance.Light, "Light"), (Appearance.Dark, "Dark")],
                    a => _host.UpdateSettings(x => x with { Appearance = a }))),
                OperatingSystem.IsLinux()
                    ? Row("Paste with", Segments("paste-keys", s.PasteKeys,
                        [(PasteKeys.ShiftInsert, "Shift+Insert"), (PasteKeys.CtrlV, "Ctrl+V"),
                         (PasteKeys.CtrlShiftV, "Ctrl+Shift+V")],
                        p => _host.UpdateSettings(x => x with { PasteKeys = p })))
                    : null,
                OperatingSystem.IsLinux()
                    ? Note("Shift+Insert pastes in terminals as well as editors and browsers; Ctrl+V doesn't paste in most terminals.")
                    : null));
            var recordings = new Recordings(System.IO.Path.Combine(_paths.Root, "recordings"));
            var right = Column(
                Row("Keep recordings on this computer", Switch("keep-recordings", s.KeepRecordings,
                    on => _host.UpdateSettings(x => x with { KeepRecordings = on }))),
                Row("Check for updates", Switch("check-for-updates", s.CheckForUpdates,
                    on => _host.UpdateSettings(x => x with { CheckForUpdates = on }))),
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = Tok.S.S16,
                    Margin = new Thickness(0, Tok.S.S4, 0, 0),
                    Children =
                    {
                        TextButton("reveal-dictionary", "Dictionary file", Tok.C.Accent, bordered: true,
                            () => RevealInFileManager(_paths.DictionaryFile)),
                        TextButton("open-recordings", $"Recordings ({recordings.Count})", Tok.C.Accent, bordered: true,
                            () =>
                            {
                                System.IO.Directory.CreateDirectory(recordings.Directory);
                                RevealInFileManager(recordings.Directory);
                            }),
                    },
                },
                RemoveCleanupButton(),
                Note(VersionLine, Tok.C.TextTertiary));
            Grid.SetColumn(right, 1);
            columns.Children.Add(right);
            body.Children.Add(columns);
        }

        return new Border
        {
            Background = Tok.C.PanelFace,
            CornerRadius = new CornerRadius(Tok.R.Panel),
            BorderThickness = new Thickness(Tok.W.Hairline),
            BorderBrush = Tok.Grad.Emboss,
            Padding = new Thickness(Tok.S.S16, Tok.S.S8),
            Child = body,
        };
    }

    private static string VersionLine
    {
        get
        {
            var asm = typeof(SettingsView).Assembly;
            var v = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                    ?? asm.GetName().Version?.ToString(3) ?? "";
            var plus = v.IndexOf('+');
            return $"UFlow {(plus > 0 ? v[..plus] : v)}";
        }
    }

    /// <summary>Shows the file in the OS file manager: selected in Explorer on
    /// Windows, its folder opened with xdg-open on Linux.</summary>
    /// <summary>Shows a file in its folder, or opens a folder.</summary>
    private static void RevealInFileManager(string file)
    {
        try
        {
            var dir = Directory.Exists(file) ? file : Path.GetDirectoryName(file)!;
            Directory.CreateDirectory(dir);
            ProcessStartInfo psi;
            if (OperatingSystem.IsWindows())
                psi = File.Exists(file)
                    ? new ProcessStartInfo("explorer.exe", $"/select,\"{file}\"")
                    : new ProcessStartInfo("explorer.exe", $"\"{dir}\"");
            else if (OperatingSystem.IsMacOS())
                psi = new ProcessStartInfo("open", $"\"{dir}\"");
            else
                psi = new ProcessStartInfo("xdg-open") { ArgumentList = { dir } };
            psi.UseShellExecute = false;
            Process.Start(psi)?.Dispose();
        }
        catch (Exception ex) { Log.Warn("settings", $"reveal failed: {ex.GetType().Name}"); }
    }

    // -----------------------------------------------------------------
    // Hardware controls
    // -----------------------------------------------------------------

    private static Control Centered(Control c)
    {
        c.VerticalAlignment = VerticalAlignment.Center;
        return c;
    }

    /// <summary>A rocker switch: a dark well with a lit lamp when on.</summary>
    private static Control Switch(string name, bool isOn, Action<bool> set)
    {
        var knob = new Border
        {
            Width = 14,
            Height = 14,
            CornerRadius = new CornerRadius(7),
            Background = isOn ? Tok.C.LedLamp : Tok.C.StopTop,
            BoxShadow = isOn ? Tok.Sh.LedGlow : default,
            Margin = new Thickness(3, 0),
            HorizontalAlignment = isOn ? HorizontalAlignment.Right : HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var b = new DeckButton
        {
            Name = name,
            Content = new Border
            {
                Width = 40,
                Height = 20,
                CornerRadius = new CornerRadius(10),
                Background = Tok.C.Field,
                BorderBrush = Tok.C.PanelRule,
                BorderThickness = new Thickness(Tok.W.Hairline),
                Child = knob,
            },
        };
        b.Click += (_, _) => set(!isOn);
        return b;
    }

    /// <summary>Hardware keys side by side; the chosen one is lit.</summary>
    private static Control Segments<T>(string name, T value, (T Value, string Title)[] options, Action<T> select)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = Tok.S.S4, Name = name };
        foreach (var (option, title) in options)
        {
            var selected = EqualityComparer<T>.Default.Equals(option, value);
            var text = Tok.Text(title, Tok.T.Button, selected ? Tok.C.Accent : Tok.C.TextSecondary);
            text.VerticalAlignment = VerticalAlignment.Center;
            text.HorizontalAlignment = HorizontalAlignment.Center;
            var face = new Grid
            {
                Children =
                {
                    new Border { Padding = new Thickness(Tok.S.S12, 0), Child = text },
                    new Border
                    {
                        Height = Tok.W.Medium,
                        Background = Tok.C.Accent,
                        VerticalAlignment = VerticalAlignment.Bottom,
                        IsVisible = selected,
                    },
                },
            };
            var key = new Border
            {
                Height = 28,
                CornerRadius = new CornerRadius(Tok.R.Panel),
                ClipToBounds = true,
                Background = selected ? Tok.C.SurfaceRaised : Tok.C.Field,
                BorderThickness = new Thickness(Tok.W.Hairline),
                BorderBrush = selected ? Tok.Grad.Emboss : Tok.Grad.EmbossInset,
                Child = face,
            };
            var b = new DeckButton { Content = key, Tag = option };
            b.HoverChanged += over => { if (!selected) text.Foreground = over ? Tok.C.TextPrimary : Tok.C.TextSecondary; };
            b.Click += (_, _) => { if (!selected) select(option); };
            row.Children.Add(b);
        }
        return row;
    }

    /// <summary>A recessed readout that opens a menu: the current value and a chevron.</summary>
    private static Control Menu<T>(string name, T value, IReadOnlyList<T> options, Func<T, string> label, Action<T> select)
    {
        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        foreach (var option in options)
        {
            var item = new MenuItem
            {
                Header = label(option),
                ToggleType = MenuItemToggleType.Radio,
                IsChecked = EqualityComparer<T>.Default.Equals(option, value),
            };
            item.Click += (_, _) =>
            {
                if (!EqualityComparer<T>.Default.Equals(option, value)) select(option);
            };
            menu.Items.Add(item);
        }

        var text = Tok.Text(label(value), Tok.T.Term, Tok.C.Accent);
        text.VerticalAlignment = VerticalAlignment.Center;
        var b = new DeckButton
        {
            Name = name,
            Flyout = menu,
            Content = new Border
            {
                Height = 30,
                MinWidth = 96,
                Padding = new Thickness(Tok.S.S12, 0),
                CornerRadius = new CornerRadius(Tok.R.Card),
                Background = Tok.C.Field,
                BorderThickness = new Thickness(Tok.W.Hairline),
                BorderBrush = Tok.Grad.EmbossInset,
                Child = new Grid
                {
                    ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                    ColumnSpacing = Tok.S.S8,
                    Children = { text, At(DeckParts.MenuChevron(), 1) },
                },
            },
        };
        b.HoverChanged += over => text.Foreground = over ? Tok.C.AccentPressed : Tok.C.Accent;
        return b;
    }

    private static Control At(Control c, int column)
    {
        Grid.SetColumn(c, column);
        return c;
    }

    /// <summary>The small uppercase actions: RECORD A SHORTCUT…, REVEAL, CANCEL.</summary>
    private static Control TextButton(string name, string title, IBrush tint, bool bordered, Action action)
    {
        var text = Tok.Text(title, Tok.T.Button, tint);
        var tintColor = ((SolidColorBrush)tint).Color;
        IBrush Edge(double o) => new SolidColorBrush(tintColor, o);
        var face = new Border
        {
            Padding = bordered ? new Thickness(Tok.S.S8, Tok.S.S4) : new Thickness(0, Tok.S.S4),
            CornerRadius = new CornerRadius(Tok.R.Chip),
            BorderThickness = new Thickness(bordered ? Tok.W.Hairline : 0),
            BorderBrush = Edge(0.45),
            Child = text,
        };
        var b = new DeckButton { Name = name, Content = face };
        b.HoverChanged += over =>
        {
            text.Foreground = over ? Tok.C.AccentPressed : tint;
            face.BorderBrush = Edge(over ? 0.9 : 0.45);
        };
        b.Click += (_, _) => action();
        return b;
    }
}

using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using UFlow.Core;
using UFlow.Core.Bangla;
using UFlow.Core.Speech;
using UFlow.UI.Deck;

namespace UFlow.UI;

/// <summary>
/// Settings → Language: the Mac's <c>LanguageModule</c>. One selector per
/// mode, the mode's description, and for the Bangla modes the model's state
/// (download, progress, installed) and the models' credit line.
/// </summary>
public sealed partial class SettingsView
{
    private bool _languageAttached;
    private TextBlock? _languageProgress;
    private (EngineState, bool)? _languageShown;

    private ILanguageHost? LanguageHost => _host as ILanguageHost;

    private void AttachLanguage()
    {
        if (_languageAttached || LanguageHost is not { } host) return;
        _languageAttached = true;
        host.LanguageModelChanged += OnLanguageModelChanged;
    }

    private void DetachLanguage()
    {
        if (LanguageHost is { } host) host.LanguageModelChanged -= OnLanguageModelChanged;
        _languageAttached = false;
    }

    private void OnLanguageModelChanged() => Dispatcher.UIThread.Post(() =>
    {
        if (LanguageHost?.Languages?.EngineFor(_host.Settings.Language) is not { } engine) return;
        // Progress updates the readout in place; a change of state redraws.
        if (_languageShown != (engine.State, engine.ModelOnDisk())) { Rebuild(); return; }
        if (_languageProgress is not null && engine.LastProgress is { } p)
            _languageProgress.Text = $"{p.Percent}%";
    });

    private Control LanguageModule(Settings s)
    {
        AttachLanguage();
        var mode = s.Language;
        var selectors = new StackPanel { Spacing = Tok.S.S4 };
        foreach (var m in LanguageModes.All)
            selectors.Children.Add(Selector($"language-{m.CliName()}", m.Label(), m == mode,
                () => _host.UpdateSettings(x => x with { Language = m })));

        return Column(
            selectors,
            Note(mode.Detail()),
            mode.UsesWhisper() ? ModelState(mode) : null,
            mode.UsesWhisper() ? Note(WhisperModels.Attribution, Tok.C.TextTertiary) : null);
    }

    /// <summary>The mode's model: download it, its progress, or installed.</summary>
    private Control? ModelState(LanguageMode mode)
    {
        _languageProgress = null;
        if (LanguageHost is not { } host || host.Languages?.EngineFor(mode) is not { } engine) return null;
        _languageShown = (engine.State, engine.ModelOnDisk());
        var model = engine.Model;
        if (engine.ModelOnDisk())
        {
            var installed = Tok.Text("Installed", Tok.T.Term, Tok.C.Accent);
            return Column(
                Row($"Whisper medium · {model.SizeLabel}", installed),
                engine.State == EngineState.Failed && engine.FailureReason is { } why ? Note(why, Tok.C.TextSecondary) : null);
        }
        switch (engine.State)
        {
            case EngineState.Downloading:
            {
                _languageProgress = Tok.Text(engine.LastProgress is { } p ? $"{p.Percent}%" : "0%", Tok.T.Term, Tok.C.TextSecondary);
                _languageProgress.VerticalAlignment = VerticalAlignment.Center;
                var controls = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = Tok.S.S12,
                    Children =
                    {
                        _languageProgress,
                        TextButton("language-cancel", "Cancel", Tok.C.TextSecondary, bordered: false, host.CancelModelDownload),
                    },
                };
                return Row("Downloading", controls);
            }
            case EngineState.Failed:
                return Column(
                    Row("Download failed", TextButton("language-retry", "Try again", Tok.C.Accent, bordered: true,
                        () => host.DownloadModel(mode))),
                    engine.FailureReason is { } reason ? Note(reason, Tok.C.TextSecondary) : null);
            default:
                return Row($"Whisper medium · {model.SizeLabel}",
                    TextButton("language-download", "Download", Tok.C.Accent, bordered: true, () => host.DownloadModel(mode)));
        }
    }

    /// <summary>The Mac's DeckSelector: a lamp that is lit for the chosen row.</summary>
    private static Control Selector(string name, string title, bool selected, Action choose)
    {
        var lamp = new Border
        {
            Width = 8,
            Height = 8,
            CornerRadius = new CornerRadius(4),
            Background = selected ? Tok.C.LedLamp : Tok.C.StopTop,
            BoxShadow = selected ? Tok.Sh.LedGlow : default,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var text = Tok.Text(title, Tok.T.Term, selected ? Tok.C.TextPrimary : Tok.C.TextSecondary);
        text.VerticalAlignment = VerticalAlignment.Center;
        var b = new DeckButton
        {
            Name = name,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = Tok.S.S8,
                MinHeight = 26,
                Children = { lamp, text },
            },
        };
        b.HoverChanged += over => { if (!selected) text.Foreground = over ? Tok.C.TextPrimary : Tok.C.TextSecondary; };
        b.Click += (_, _) => { if (!selected) choose(); };
        return b;
    }
}

using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using UFlow.Core;
using UFlow.Core.Cleanup;

namespace UFlow.UI;

/// <summary>
/// Settings → Clean-up, ported from the Mac's <c>CleanupModule</c>: the switch
/// (shown off and disabled until a model is installed), the model's download
/// (Download, progress with Cancel, Installed, Try again), and the note. The
/// finer controls (model menu, Polish like an editor, Remove clean-up model)
/// are in More settings, as on the Mac. Hidden when the host has no clean-up
/// service (headless tests).
/// </summary>
public sealed partial class SettingsView
{
    private CleanupService? Cleanup => _host.Cleanup;

    // The download bar is updated in place; anything else rebuilds the page.
    private ProgressBar? _cleanupBar;
    private TextBlock? _cleanupPercent;
    private Type? _cleanupPhaseBuilt;
    private Action? _onCleanupChanged;

    /// <summary>Called from the constructor: follow the store (download progress, installs).</summary>
    private void AttachCleanup()
    {
        if (Cleanup is not { } cleanup) return;
        _onCleanupChanged = () => Dispatcher.UIThread.Post(() =>
        {
            var phase = cleanup.Store.Phase;
            if (phase is CleanupPhase.Downloading d && _cleanupPhaseBuilt == typeof(CleanupPhase.Downloading)
                && _cleanupBar is { } bar && _cleanupPercent is { } pct)
            {
                bar.Value = d.Fraction;
                pct.Text = $"{(int)(d.Fraction * 100)}%";
                return;
            }
            Rebuild();
        });
        cleanup.Store.Changed += _onCleanupChanged;
    }

    private void DetachCleanup()
    {
        if (Cleanup is { } cleanup && _onCleanupChanged is not null) cleanup.Store.Changed -= _onCleanupChanged;
        _onCleanupChanged = null;
    }

    /// <summary>The Clean-up module, or null without a clean-up service.</summary>
    private Control? CleanupPanel(Settings s) =>
        Cleanup is { } cleanup ? Panel("Clean-up", CleanupModule(s, cleanup)) : null;

    private Control CleanupModule(Settings s, CleanupService cleanup)
    {
        var store = cleanup.Store;
        var ready = store.IsReady;
        var phase = store.Phase;
        _cleanupPhaseBuilt = phase.GetType();
        _cleanupBar = null;
        _cleanupPercent = null;

        var toggle = Switch("cleanup-enabled", s.CleanupEnabled && ready,
            on => _host.UpdateSettings(x => x with { CleanupEnabled = on }));
        Disable(toggle, !ready);

        Control? state = null, stateNote = null;
        switch (phase)
        {
            case CleanupPhase.NotDownloaded:
                state = Row($"{store.Model.DisplayName} · {CleanupModelStore.SizeText(store.Model.Bytes)}",
                    TextButton("cleanup-download", "Download", Tok.C.Accent, bordered: true, store.StartDownload));
                if (store.StandIn is { } standIn) stateNote = Note($"Using {standIn.DisplayName} until then.");
                break;
            case CleanupPhase.Downloading d:
                _cleanupBar = new ProgressBar
                {
                    Name = "cleanup-progress",
                    Minimum = 0,
                    Maximum = 1,
                    Value = d.Fraction,
                    Width = 110,
                    MinWidth = 110,
                    Height = 4,
                    MinHeight = 4,
                    Foreground = Tok.C.Accent,
                    Background = Tok.C.Field,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                _cleanupPercent = Tok.Text($"{(int)(d.Fraction * 100)}%", Tok.T.Count, Tok.C.TextSecondary);
                _cleanupPercent.MinWidth = 34;
                _cleanupPercent.VerticalAlignment = VerticalAlignment.Center;
                state = Row("Downloading", new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = Tok.S.S8,
                    Children =
                    {
                        _cleanupBar,
                        _cleanupPercent,
                        TextButton("cleanup-cancel", "Cancel", Tok.C.TextSecondary, bordered: false, store.CancelDownload),
                    },
                });
                break;
            case CleanupPhase.Ready:
                state = Row(store.Model.DisplayName, Tok.Text("Installed", Tok.T.Count, Tok.C.MicLive));
                break;
            case CleanupPhase.Failed f:
                state = Row("Download failed",
                    TextButton("cleanup-retry", "Try again", Tok.C.Accent, bordered: true, store.StartDownload));
                stateNote = Note(f.Reason, Tok.C.Danger);
                break;
        }

        return Column(
            Row("Clean up what I say", toggle),
            state,
            stateNote,
            cleanup.RuntimeProblem is { } problem ? Note($"Clean-up can't run here: {problem}.", Tok.C.Danger) : null,
            Note("Removes stutters and slips (“at five, no sorry, six” → “at six”) and adds punctuation. "
                 + "Runs on this computer."));
    }

    /// <summary>More settings: the model menu (only when there is a choice).</summary>
    private Control? CleanupModelRow()
    {
        if (Cleanup is not { } cleanup || cleanup.Store.Choices.Count <= 1) return null;
        var store = cleanup.Store;
        return Row("Clean-up model", Menu("cleanup-model", store.Model, store.Choices,
            m => $"{m.DisplayName} — {m.Tradeoff}",
            m => _host.UpdateSettings(x => x with { CleanupModelId = m.Id })));
    }

    /// <summary>More settings: Polish like an editor (disabled until a model is installed).</summary>
    private Control? PolishRow(Settings s)
    {
        if (Cleanup is not { } cleanup) return null;
        var toggle = Switch("polish-cleanup", s.PolishCleanup,
            on => _host.UpdateSettings(x => x with { PolishCleanup = on }));
        Disable(toggle, !cleanup.Store.IsReady);
        return Row("Polish like an editor", toggle);
    }

    /// <summary>More settings: Remove clean-up model (only when one is installed).</summary>
    private Control? RemoveCleanupButton()
    {
        if (Cleanup is not { } cleanup || !cleanup.Store.IsReady) return null;
        var b = TextButton("remove-cleanup-model", "Remove clean-up model", Tok.C.Danger, bordered: false,
            () => _ = cleanup.RemoveAsync());
        b.HorizontalAlignment = HorizontalAlignment.Left;
        return b;
    }

    private static void Disable(Control c, bool disabled)
    {
        if (!disabled) return;
        c.IsEnabled = false;
        c.Opacity = 0.4;
    }
}

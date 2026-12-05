namespace UFlow.Core.Cleanup;

/// <summary>
/// Clean-up as the app runs it: the model files (<see cref="Store"/>), the
/// loaded model for the one in use, and the rules for when it runs (the Mac's
/// <c>CleanupController</c> plus the <c>AppState</c> wiring).
///
/// Clean-up runs only when switched on AND a model is installed, so a
/// dictation never waits on a missing model. The model loads on key-down
/// while the user talks (<see cref="WarmUp"/>), and is freed after idle.
///
/// Memory: there is no portable memory-pressure signal on Windows/Linux, so
/// the available memory is read instead. A model that isn't loaded is not
/// loaded into a machine that can't hold its working set; a loaded one is
/// freed when memory runs critically low, and clean-up is then skipped for
/// <see cref="CleanupRuntimeDefaults.PressureCooldown"/>, as after the Mac's
/// critical pressure event.
/// </summary>
public sealed class CleanupService : ICleanupHook, IDisposable
{
    /// <summary>Below this, a loaded model is freed and clean-up pauses.</summary>
    public const ulong CriticalAvailable = 300UL << 20;
    /// <summary>On top of half the weights, to load at all. The weights are mapped
    /// file pages (reclaimable, and often already in the page cache), so only
    /// part of them has to fit; the context and buffers (~0.4 GB for E2B) have
    /// to fit outright.</summary>
    public const ulong LoadHeadroom = 768UL << 20;

    private readonly Func<Settings> _settings;
    private readonly object _gate = new();
    private LlamaCleanupModel? _model;
    private DateTime _pausedUntil;

    public CleanupService(string modelsDirectory, Func<Settings> settings)
    {
        _settings = settings;
        Store = new CleanupModelStore(modelsDirectory, SystemMemory.Total, settings().CleanupModelId);
        Store.Changed += DropStaleModel;
    }

    public CleanupModelStore Store { get; }

    /// <summary>The switch as Settings shows it: on, and a model installed.</summary>
    public bool IsOn => _settings().CleanupEnabled && Store.IsReady;

    /// <summary>Why llama.cpp can't run here (Windows without the VC++ runtime, not
    /// x64), once something tried to load it; null otherwise.</summary>
    public string? RuntimeProblem => LlamaRuntime.EnsureLoadedTried(out var p) ? p : null;

    public void WarmUp()
    {
        try
        {
            if (!IsOn) return;
            Store.Refresh();
            if (CurrentModel() is not { } model || !MemoryAllows(model)) return;
            // The layout pass's prefix too: cold, it costs seconds on a CPU,
            // and the first list or email would miss its budget.
            model.Preload(WarmPrompt(), CleanupPrompts.Layout(""));
        }
        catch (Exception ex) { Log.Warn("cleanup", $"warm-up failed: {ex.GetType().Name}"); }
    }

    public CleanupSetup? Begin()
    {
        if (!IsOn) return null;
        Store.Refresh();
        if (CurrentModel() is not { } model || !MemoryAllows(model)) return null;
        if (!LlamaRuntime.EnsureLoaded(out _)) return null;
        return new CleanupSetup(model, _settings().PolishCleanup);
    }

    /// <summary>Applies a Settings change: the model choice, and freeing the model when
    /// clean-up is switched off.</summary>
    public void ApplySettings(Settings old, Settings now)
    {
        if (old.CleanupModelId != now.CleanupModelId && CleanupModels.ById(now.CleanupModelId) is { } choice)
            Store.Choose(choice);
        if (old.CleanupEnabled && !now.CleanupEnabled)
            lock (_gate) _model?.Unload();
    }

    /// <summary>Remove clean-up model: frees it, then deletes the files.</summary>
    public async Task RemoveAsync()
    {
        LlamaCleanupModel? model;
        lock (_gate) { model = _model; _model = null; }
        if (model is not null)
        {
            await model.UnloadAsync().ConfigureAwait(false);
            model.Dispose();
        }
        await Task.Run(Store.Remove).ConfigureAwait(false);
    }

    /// <summary>The system prompt and examples the next dictation will use, evaluated
    /// ahead of time (the user text is not part of the prefix).</summary>
    private CleanupPrompt WarmPrompt() =>
        _settings().PolishCleanup ? CleanupPrompts.Polish("") : CleanupPrompts.Pass1("");

    private LlamaCleanupModel? CurrentModel()
    {
        var active = Store.Active;
        if (active is null) return null;
        lock (_gate)
        {
            if (_model?.Info != active)
            {
                Retire(_model);
                _model = new LlamaCleanupModel(active, Store.PathOf(active));
            }
            return _model;
        }
    }

    /// <summary>A download finished or a model was removed: a model no longer in use
    /// is freed (a stand-in once the chosen one is installed).</summary>
    private void DropStaleModel()
    {
        lock (_gate)
        {
            if (_model is null || _model.Info == Store.Active) return;
            Retire(_model);
            _model = null;
        }
    }

    private static void Retire(LlamaCleanupModel? model)
    {
        if (model is not null) _ = Task.Run(model.Dispose);
    }

    private bool MemoryAllows(LlamaCleanupModel model)
    {
        if (DateTime.UtcNow < _pausedUntil) return false;
        if (SystemMemory.Available is not { } available) return true;
        if (model.IsLoaded)
        {
            if (available >= CriticalAvailable) return true;
            Log.Warn("cleanup", $"memory critically low ({available >> 20} MB free): clean-up model freed, clean-up paused");
            model.Unload();
            _pausedUntil = DateTime.UtcNow + CleanupRuntimeDefaults.PressureCooldown;
            return false;
        }
        var needed = (ulong)model.Info.Bytes / 2 + LoadHeadroom;
        if (available >= needed) return true;
        Log.Info("cleanup", $"not loading {model.Info.File}: {available >> 20} MB available, needs {needed >> 20} MB");
        return false;
    }

    public void Dispose()
    {
        Store.Changed -= DropStaleModel;
        Store.Dispose();
        lock (_gate)
        {
            _model?.Dispose();
            _model = null;
        }
    }
}

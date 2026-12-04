using System.Diagnostics;
using UFlow.Core.Text;

namespace UFlow.Core.Cleanup;

/// <summary>What a dictation needs from the clean-up model (CleanupService is the real one).</summary>
public interface ICleanupHook
{
    /// <summary>Load the model in the background while the user talks (key-down).
    /// Must return at once: it is called under the session's lock.</summary>
    void WarmUp();

    /// <summary>The model and settings for one dictation, or null to type the text as
    /// transcribed: clean-up off, no model installed, or skipped (low memory).</summary>
    CleanupSetup? Begin();
}

/// <param name="Polish">Settings → More → Polish like an editor.</param>
public sealed record CleanupSetup(ICleanupModel Model, bool Polish);

/// <summary>
/// The clean-up step of a dictation or voice note, as the delegate
/// <see cref="TextPipeline.ProcessAsync"/> runs between padding removal and
/// punctuation tidy (the Mac's <c>SpeechEngine.finish</c>).
/// </summary>
public static class SessionCleanup
{
    /// <summary>Nobody waits at a cursor for a voice note: clean-up may take its time (the Mac's).</summary>
    public static readonly TimeSpan VoiceNoteBudget = TimeSpan.FromSeconds(45);

    /// <summary>
    /// The step for one dictation, or null when clean-up won't run. The model
    /// gets the length-scaled <see cref="CleanupPipeline.Budget"/> (or
    /// <paramref name="budget"/>); on timeout, a null reply or any error the
    /// text goes on exactly as it came in. Lists and paragraphs are left out
    /// where they don't belong (code editors, terminals), as the Mac's
    /// <c>AppStyle.allowsLayout</c>.
    /// </summary>
    public static Func<string, CancellationToken, Task<string>>? Step(
        ICleanupHook? hook, TextContext context, TimeSpan? budget = null, string tag = "session")
    {
        CleanupSetup? setup;
        try { setup = hook?.Begin(); }
        catch (Exception ex)
        {
            Log.Warn(tag, $"clean-up unavailable: {ex.GetType().Name}");
            return null;
        }
        if (setup is null) return null;
        var app = context.FormatForApp ? context.App : AppKind.Other;
        var options = new CleanupOptions
        {
            Polish = setup.Polish,
            Layout = app is not (AppKind.CodeEditor or AppKind.Terminal),
            Budget = budget,
        };
        return async (text, ct) =>
        {
            var clock = Stopwatch.StartNew();
            try
            {
                // As SpeechEngine.finish: fillers out once more right before the model.
                var result = await CleanupPipeline.RunAsync(FillerFilter.Apply(text), setup.Model, options, ct)
                    .ConfigureAwait(false);
                Log.Info(tag, $"clean-up: {result.Outcome} in {clock.ElapsedMilliseconds} ms"
                              + (result.Error is { } e ? $" ({e.GetType().Name})" : ""));
                return result.Text;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                // Never in the way: the dictation goes out as transcribed.
                Log.Warn(tag, $"clean-up failed after {clock.ElapsedMilliseconds} ms: {ex.GetType().Name}");
                return text;
            }
        };
    }
}

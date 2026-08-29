using UFlow.Core;
using UFlow.Core.Speech;
using Xunit;

namespace UFlow.Tests;

/// <summary>
/// Regression coverage for the window's own RECORD/STOP path: SessionController
/// used to own a private toggle channel that <see cref="SessionController.ToggleNow"/>
/// wrote into but that no worker loop ever read, so the boombox window's
/// buttons silently did nothing (only the global hotkey, which feeds a
/// different channel via AttachToHook, worked). This proves a write through
/// ToggleNow is actually consumed without needing a hook, a mic, or a model.
/// </summary>
public class SessionControllerTests
{
    private static SessionController Build()
    {
        var root = Directory.CreateTempSubdirectory("uflow-session-test").FullName;
        var paths = new AppPaths(root);
        paths.EnsureDirectories();
        return new SessionController(
            new ParakeetEngine(paths.ParakeetDir),
            new DictionaryService(paths.DictionaryFile),
            new HistoryStore(paths.HistoryFile));
    }

    [Fact]
    public async Task ToggleNowIsConsumedWithoutAHook()
    {
        using var session = Build();
        var statusChanged = new TaskCompletionSource();
        session.StatusChanged += _ => statusChanged.TrySetResult();

        session.ToggleNow(DictationSource.Window);

        // No real mic in CI/dev sandboxes: BeginRecording catches
        // MicUnavailableException and still publishes status, so this
        // fires either way — the point is that *something* read the toggle.
        var completed = await Task.WhenAny(statusChanged.Task, Task.Delay(TimeSpan.FromSeconds(5)));
        Assert.Same(statusChanged.Task, completed);
    }
}

namespace UFlow.UI;

/// <summary>
/// What the main window needs from the running agent beyond settings:
/// voice notes dropped on it, and the "UFlow x.y.z is ready" strip.
/// <see cref="AppServices"/> is the real one; hosted without one (the headless
/// UI tests use a fake) the window simply never shows the strip and ignores
/// drops.
/// </summary>
public interface IWindowHost
{
    /// <summary>The newer version waiting to install, or null.</summary>
    string? AvailableUpdate { get; }

    /// <summary>A newer version was found. May be raised on any thread.</summary>
    event Action<string>? UpdateAvailable;

    /// <summary>Install progress ("Downloading update… 40%"). Any thread.</summary>
    event Action<string>? UpdateStatus;

    /// <summary>"Update now": download, verify, swap in, reopen.</summary>
    void InstallUpdate();

    /// <summary>Audio files dropped on the window: transcribe into history.</summary>
    Task TranscribeFilesAsync(IReadOnlyList<string> paths);
}

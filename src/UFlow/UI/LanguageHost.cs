using UFlow.Core.Bangla;
using UFlow.Core.Speech;

namespace UFlow.UI;

/// <summary>
/// What the Language module and the tray's Language menu need beyond
/// <see cref="ISettingsHost"/>: the Bangla models' state, and starting or
/// cancelling their download. Implemented by <see cref="AppServices"/>; a
/// host without it (tests, screenshots) shows the module without model state.
/// </summary>
public interface ILanguageHost
{
    LanguageTranscriber? Languages { get; }

    /// <summary>Starts (or joins) the download of <paramref name="mode"/>'s model.</summary>
    void DownloadModel(LanguageMode mode);

    void CancelModelDownload();

    /// <summary>A model's state or download progress changed. Any thread.</summary>
    event Action? LanguageModelChanged;
}

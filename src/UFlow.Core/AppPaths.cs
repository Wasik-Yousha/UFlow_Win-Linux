namespace UFlow.Core;

/// <summary>
/// All on-disk locations the agent uses. Everything lives under
/// %LOCALAPPDATA%\UFlow so uninstall is two deletions (program dir + this).
/// Pure and injectable so tests can point it anywhere.
/// </summary>
public sealed class AppPaths
{
    public string Root { get; }
    public string ModelsRoot => Path.Combine(Root, "models");
    public string ParakeetDir => Path.Combine(ModelsRoot, "parakeet-v2");
    public string LogsDir => Path.Combine(Root, "logs");
    /// <summary>The dictionary is a plain text file the user may edit directly.</summary>
    public string DictionaryFile => Path.Combine(Root, DictionaryStore.FileName);
    public string HistoryFile => Path.Combine(Root, "history.json");
    public string SettingsFile => Path.Combine(Root, "settings.json");

    public AppPaths(string localAppDataRoot)
    {
        Root = Path.Combine(localAppDataRoot, "UFlow");
    }

    /// <summary>Builds from %LOCALAPPDATA%.</summary>
    public static AppPaths CreateDefault()
    {
        var lac = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrEmpty(lac))
            lac = AppContext.BaseDirectory; // last resort (portable/dev runs)
        return new AppPaths(lac);
    }

    public void EnsureDirectories()
    {
        Directory.CreateDirectory(Root);
        Directory.CreateDirectory(ModelsRoot);
        Directory.CreateDirectory(LogsDir);
    }
}

namespace UFlow.Core;

/// <summary>
/// Event-only logger. Contract: logs record events, never dictated words.
/// Rotates uflow.log to uflow.log.old at ~512 KB.
/// </summary>
public static class Log
{
    private static readonly object Gate = new();
    private static string _filePath = null!;
    private const long RotateBytes = 512 * 1024;

    public static void Init(AppPaths paths)
    {
        lock (Gate)
        {
            paths.EnsureDirectories();
            _filePath = Path.Combine(paths.LogsDir, "uflow.log");
        }
        Info("log", "initialized");
    }

    public static void Info(string area, string message) => Write("INFO", area, message);
    public static void Warn(string area, string message) => Write("WARN", area, message);
    public static void Error(string area, string message) => Write("ERR ", area, message);

    private static void Write(string level, string area, string message)
    {
        try
        {
            lock (Gate)
            {
                if (_filePath is null) return; // logging not initialized yet
                if (File.Exists(_filePath) && new FileInfo(_filePath).Length > RotateBytes)
                {
                    var old = Path.Combine(
                        Path.GetDirectoryName(_filePath)!,
                        Path.GetFileNameWithoutExtension(_filePath) + ".log.old");
                    File.Move(_filePath, old, overwrite: true);
                }
                File.AppendAllText(_filePath,
                    $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {level} [{area}] {message}{Environment.NewLine}");
            }
        }
        catch
        {
            // Logging must never take the agent down.
        }
    }
}

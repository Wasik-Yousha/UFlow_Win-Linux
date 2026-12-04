using System.Net.Sockets;
using System.Threading;
using UFlow.Core;

namespace UFlow.Platform;

/// <summary>
/// One agent per user. A second launch pings the first (which shows its
/// window, or transcribes the audio files the launch was given: "Open with
/// UFlow" on a voice note) and exits.
///  - Windows: named mutex + named event.
///  - Linux: an exclusive lock on a file in the data folder (released by the
///    kernel if the agent dies) + a Unix socket for the ping.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    private const string MutexName = @"Local\UFlow.Agent.SingleInstance";
    private const string ShowEventName = @"Local\UFlow.Agent.Show";

    private readonly bool _isPrimary;
    private Mutex? _mutex;
    private EventWaitHandle? _showEvent;
    private FileStream? _lock;
    private Socket? _listener;
    private Thread? _watcher;

    private SingleInstance(bool isPrimary) => _isPrimary = isPrimary;

    public bool IsPrimary => _isPrimary;

    private static string SocketPath => Path.Combine(
        Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") is { Length: > 0 } r ? r : AppPaths.CreateDefault().Root,
        "uflow-agent.sock");

    /// <summary>Folder where a second launch on Windows leaves the files it
    /// was opened with before setting the event (an event carries no data).</summary>
    private static string RequestDir => Path.Combine(AppPaths.CreateDefault().Root, "open-requests");

    public static SingleInstance AcquireOrSignal(IReadOnlyList<string>? files = null) =>
        OperatingSystem.IsWindows() ? AcquireWindows(files ?? []) : AcquireUnix(files ?? []);

    /// <summary>After an update the previous copy is still quitting: wait for
    /// it to let go instead of signalling it and exiting.</summary>
    public static SingleInstance AcquireAfterUpdate(TimeSpan max)
    {
        var until = DateTime.UtcNow + max;
        while (true)
        {
            var probe = OperatingSystem.IsWindows() ? TryWindows() : TryUnix();
            if (probe is not null || DateTime.UtcNow > until) return probe ?? AcquireOrSignal();
            Thread.Sleep(150);
        }
    }

    private static SingleInstance? TryWindows()
    {
        var mutex = new Mutex(initiallyOwned: true, MutexName, out var createdNew);
        if (!createdNew) { mutex.Dispose(); return null; }
        var show = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName, out _);
        return new SingleInstance(true) { _mutex = mutex, _showEvent = show };
    }

    private static SingleInstance? TryUnix()
    {
        var paths = AppPaths.CreateDefault();
        paths.EnsureDirectories();
        try
        {
            var fs = new FileStream(Path.Combine(paths.Root, "agent.lock"),
                FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            return new SingleInstance(true) { _lock = fs };
        }
        catch (IOException) { return null; }
    }

    private static SingleInstance AcquireWindows(IReadOnlyList<string> files)
    {
        var mutex = new Mutex(initiallyOwned: true, MutexName, out var createdNew);
        var show = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName, out _);
        if (!createdNew)
        {
            if (files.Count > 0)
            {
                try
                {
                    Directory.CreateDirectory(RequestDir);
                    var tmp = Path.Combine(RequestDir, Guid.NewGuid().ToString("N") + ".tmp");
                    File.WriteAllLines(tmp, files);
                    File.Move(tmp, Path.ChangeExtension(tmp, ".txt"));
                }
                catch (Exception ex) { Log.Warn("instance", $"could not hand over files: {ex.GetType().Name}"); }
            }
            try { show.Set(); } catch { }
            Log.Info("instance", "second launch detected; signaled primary");
        }
        else Log.Info("instance", "primary acquired");
        return new SingleInstance(createdNew) { _mutex = mutex, _showEvent = show };
    }

    private static SingleInstance AcquireUnix(IReadOnlyList<string> files)
    {
        var paths = AppPaths.CreateDefault();
        paths.EnsureDirectories();
        FileStream? fs = null;
        try
        {
            // .NET takes an advisory flock for FileShare.None on Unix.
            fs = new FileStream(Path.Combine(paths.Root, "agent.lock"),
                FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException)
        {
            try
            {
                using var s = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                s.Connect(new UnixDomainSocketEndPoint(SocketPath));
                // 1, then the files one per line (none: just show).
                var payload = new List<byte> { 1 };
                payload.AddRange(System.Text.Encoding.UTF8.GetBytes(string.Join('\n', files)));
                s.Send(payload.ToArray());
                s.Shutdown(SocketShutdown.Send);
            }
            catch { /* the primary is starting up or wedged; exiting is still right */ }
            Log.Info("instance", "second launch detected; signaled primary");
            return new SingleInstance(false);
        }
        Log.Info("instance", "primary acquired");
        return new SingleInstance(true) { _lock = fs };
    }

    /// <summary>Watches for second-launch pings (primary only). The handler
    /// gets the audio files that launch was opened with, or none.</summary>
    public void WatchShowRequests(Action<IReadOnlyList<string>> onShow)
    {
        if (!_isPrimary) return;
        if (OperatingSystem.IsWindows())
        {
            _watcher = new Thread(() =>
            {
                try
                {
                    while (_showEvent!.WaitOne(Timeout.Infinite))
                    {
                        Log.Info("instance", "show request from second launch");
                        try { onShow(TakeWindowsRequests()); } catch { }
                    }
                }
                catch { }
            }) { Name = "UFlow.ShowWatcher", IsBackground = true };
            _watcher.Start();
            return;
        }

        try
        {
            if (File.Exists(SocketPath)) File.Delete(SocketPath); // stale, we hold the lock
            _listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            _listener.Bind(new UnixDomainSocketEndPoint(SocketPath));
            _listener.Listen(4);
        }
        catch (Exception ex)
        {
            Log.Warn("instance", $"show socket unavailable: {ex.GetType().Name}");
            return;
        }
        _watcher = new Thread(() =>
        {
            while (true)
            {
                try
                {
                    using var c = _listener.Accept();
                    c.ReceiveTimeout = 2000;
                    var data = new MemoryStream();
                    var buf = new byte[4096];
                    try
                    {
                        int n;
                        while (data.Length < 1 << 20 && (n = c.Receive(buf)) > 0) data.Write(buf, 0, n);
                    }
                    catch (SocketException) { /* an old-style ping without EOF */ }
                    var text = data.Length > 1 ? System.Text.Encoding.UTF8.GetString(data.ToArray(), 1, (int)data.Length - 1) : "";
                    var files = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
                    Log.Info("instance", $"show request from second launch ({files.Length} file(s))");
                    try { onShow(files); } catch { }
                }
                catch { return; } // disposed
            }
        }) { Name = "UFlow.ShowWatcher", IsBackground = true };
        _watcher.Start();
    }

    private static IReadOnlyList<string> TakeWindowsRequests()
    {
        var files = new List<string>();
        try
        {
            if (!Directory.Exists(RequestDir)) return files;
            foreach (var f in Directory.GetFiles(RequestDir, "*.txt"))
            {
                try { files.AddRange(File.ReadAllLines(f).Where(l => l.Length > 0)); File.Delete(f); } catch { }
            }
        }
        catch { }
        return files;
    }

    public void Dispose()
    {
        try { if (_isPrimary) _mutex?.ReleaseMutex(); } catch { }
        _mutex?.Dispose();
        _showEvent?.Dispose();
        try { _listener?.Dispose(); if (_isPrimary && _listener is not null) File.Delete(SocketPath); } catch { }
        _lock?.Dispose();
    }
}

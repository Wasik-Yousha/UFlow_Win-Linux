using System.Net.Sockets;
using System.Threading;
using UFlow.Core;

namespace UFlow.Platform;

/// <summary>
/// One agent per user. A second launch pings the first (which shows its
/// window) and exits.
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

    public static SingleInstance AcquireOrSignal() =>
        OperatingSystem.IsWindows() ? AcquireWindows() : AcquireUnix();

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

    private static SingleInstance AcquireWindows()
    {
        var mutex = new Mutex(initiallyOwned: true, MutexName, out var createdNew);
        var show = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName, out _);
        if (!createdNew)
        {
            try { show.Set(); } catch { }
            Log.Info("instance", "second launch detected; signaled primary");
        }
        else Log.Info("instance", "primary acquired");
        return new SingleInstance(createdNew) { _mutex = mutex, _showEvent = show };
    }

    private static SingleInstance AcquireUnix()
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
                s.Send(new byte[] { 1 });
            }
            catch { /* the primary is starting up or wedged; exiting is still right */ }
            Log.Info("instance", "second launch detected; signaled primary");
            return new SingleInstance(false);
        }
        Log.Info("instance", "primary acquired");
        return new SingleInstance(true) { _lock = fs };
    }

    /// <summary>Watches for second-launch pings (primary only).</summary>
    public void WatchShowRequests(Action onShow)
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
                        try { onShow(); } catch { }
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
                    Log.Info("instance", "show request from second launch");
                    try { onShow(); } catch { }
                }
                catch { return; } // disposed
            }
        }) { Name = "UFlow.ShowWatcher", IsBackground = true };
        _watcher.Start();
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

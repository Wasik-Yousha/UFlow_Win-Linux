using System.Threading;
using UFlow.Core;

namespace UFlow.Platform;

/// <summary>
/// Named-mutex single instance. A second launch signals the primary (which
/// surfaces a friendly toast once there are windows to focus) and exits.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    private const string MutexName = @"Local\UFlow.Agent.SingleInstance";
    private const string ShowEventName = @"Local\UFlow.Agent.Show";

    private readonly Mutex _mutex;
    private readonly EventWaitHandle _showEvent;
    private readonly bool _isPrimary;
    private Thread? _watcher;

    private SingleInstance(Mutex mutex, bool isPrimary, EventWaitHandle showEvent)
    {
        _mutex = mutex;
        _isPrimary = isPrimary;
        _showEvent = showEvent;
    }

    /// <summary>Acquires the mutex; if another agent owns it, signals it.</summary>
    public static SingleInstance AcquireOrSignal()
    {
        var mutex = new Mutex(initiallyOwned: true, MutexName, out var createdNew);
        var show = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName,
            out _);
        if (!createdNew)
        {
            try { show.Set(); } catch { /* best effort */ }
            Log.Info("instance", "second launch detected; signaled primary");
            return new SingleInstance(mutex, isPrimary: false, showEvent: show);
        }
        Log.Info("instance", "primary acquired");
        return new SingleInstance(mutex, isPrimary: true, showEvent: show);
    }

    public bool IsPrimary => _isPrimary;

    /// <summary>Watches for second-launch pings (primary only).</summary>
    public void WatchShowRequests(Action onShow)
    {
        if (!_isPrimary) return;
        _watcher = new Thread(() =>
        {
            try
            {
                while (_showEvent.WaitOne(Timeout.Infinite))
                {
                    Log.Info("instance", "show request from second launch");
                    try { onShow(); } catch { }
                }
            }
            catch (AbandonedMutexException) { }
            catch { }
        })
        {
            Name = "UFlow.ShowWatcher",
            IsBackground = true,
        };
        _watcher.Start();
    }

    public void Dispose()
    {
        try
        {
            if (_isPrimary)
                _mutex.ReleaseMutex();
        }
        catch { }
        _mutex.Dispose();
        _showEvent.Dispose();
    }
}

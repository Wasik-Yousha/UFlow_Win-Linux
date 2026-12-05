using UFlow.Core;
using static UFlow.Platform.Linux.LibC;

namespace UFlow.Platform.Linux;

/// <summary>
/// Linux key source: reads every keyboard under /dev/input directly. This is
/// the one mechanism that sees both the press and the release of a bare
/// modifier on X11 and on Wayland alike, which hold-to-talk needs. It needs
/// read access to the devices (the `input` group, scripts/linux-setup.sh).
///
/// Reading is passive: keys can't be swallowed, so a chord's letter also
/// reaches the focused app. That is why the default trigger is a modifier
/// held alone.
/// </summary>
public sealed unsafe class EvdevKeyboard : IKeyboardSource
{
    public const string VirtualKeyboardName = "UFlow virtual keyboard";
    private static readonly TimeSpan RescanEvery = TimeSpan.FromSeconds(3);

    private readonly object _devLock = new();
    private readonly Dictionary<string, int> _devices = new(); // path -> fd
    private Func<UKey, bool, bool, HookAction>? _onKey;
    private Thread? _thread;
    private volatile bool _stop;
    private bool _reportedPermission;
    private bool _reportedNone;

    public event Action<string>? StartFailed;
    public bool CanSwallow => false;

    public static bool HasReadAccess(out string reason)
    {
        var events = Directory.Exists("/dev/input")
            ? Directory.GetFiles("/dev/input", "event*") : Array.Empty<string>();
        if (events.Length == 0) { reason = "no /dev/input devices"; return false; }
        foreach (var path in events)
        {
            var fd = open(path, O_RDONLY | O_NONBLOCK | O_CLOEXEC);
            if (fd >= 0) { close(fd); reason = "ok"; return true; }
        }
        reason = "permission denied on /dev/input/event* (not in the 'input' group yet)";
        return false;
    }

    public void Start(Func<UKey, bool, bool, HookAction> onKey)
    {
        _onKey = onKey;
        _thread = new Thread(Run) { Name = "UFlow.Evdev", IsBackground = true };
        _thread.Start();
    }

    private void Run()
    {
        var lastScan = DateTime.MinValue;
        var buf = new InputEvent[64];
        var pfds = new PollFd[64];
        var paths = new string[64];
        while (!_stop)
        {
            if (DateTime.UtcNow - lastScan > RescanEvery)
            {
                Rescan();
                lastScan = DateTime.UtcNow;
            }

            int n;
            lock (_devLock)
            {
                n = 0;
                foreach (var (path, fd) in _devices)
                {
                    if (n == pfds.Length) break;
                    pfds[n] = new PollFd { Fd = fd, Events = POLLIN };
                    paths[n] = path;
                    n++;
                }
            }
            if (n == 0) { Thread.Sleep(500); continue; }

            int ready;
            fixed (PollFd* p = pfds) ready = poll(p, (nuint)n, 500);
            if (ready <= 0) continue;

            for (var i = 0; i < n; i++)
            {
                var rev = pfds[i].Revents;
                if (rev == 0) continue;
                if ((rev & (POLLERR | POLLHUP | POLLNVAL)) != 0) { Drop(paths[i]); continue; }
                nint got;
                fixed (InputEvent* e = buf) got = read(pfds[i].Fd, e, sizeof(InputEvent) * buf.Length);
                if (got <= 0)
                {
                    var err = System.Runtime.InteropServices.Marshal.GetLastPInvokeError();
                    if (got < 0 && err is EAGAIN or EINTR) continue;
                    Drop(paths[i]); // unplugged
                    continue;
                }
                var count = (int)(got / sizeof(InputEvent));
                for (var j = 0; j < count; j++)
                {
                    ref var ev = ref buf[j];
                    if (ev.Type != EV_KEY) continue;
                    var key = EvdevKeys.ToUKey(ev.Code);
                    // value: 0 up, 1 down, 2 auto-repeat (a down to the machine)
                    try { _onKey?.Invoke(key, ev.Value != 0, false); }
                    catch (Exception ex) { Log.Error("evdev", $"handler: {ex.GetType().Name}"); }
                }
            }
        }
        lock (_devLock)
        {
            foreach (var fd in _devices.Values) close(fd);
            _devices.Clear();
        }
    }

    private void Rescan()
    {
        string[] events;
        try { events = Directory.GetFiles("/dev/input", "event*"); }
        catch { events = Array.Empty<string>(); }

        var denied = 0;
        foreach (var path in events)
        {
            lock (_devLock) { if (_devices.ContainsKey(path)) continue; }
            var fd = open(path, O_RDONLY | O_NONBLOCK | O_CLOEXEC);
            if (fd < 0)
            {
                if (System.Runtime.InteropServices.Marshal.GetLastPInvokeError() == EACCES) denied++;
                continue;
            }
            if (!IsKeyboard(fd, out var name))
            {
                close(fd);
                continue;
            }
            lock (_devLock) _devices[path] = fd;
            Log.Info("evdev", $"listening: {name}");
        }

        int open_;
        lock (_devLock) open_ = _devices.Count;
        if (open_ == 0 && denied > 0 && !_reportedPermission)
        {
            _reportedPermission = true;
            Log.Error("evdev", "no permission to read keyboards");
            StartFailed?.Invoke($"UFlow can't see the keyboard yet. In a terminal, run once:  {SetupHint.Command}  then log out and back in.");
        }
        else if (open_ == 0 && denied == 0 && !_reportedNone)
        {
            _reportedNone = true;
            Log.Warn("evdev", "no keyboard found");
        }
    }

    private static bool IsKeyboard(int fd, out string name)
    {
        var nameBuf = stackalloc byte[256];
        var len = ioctl_ptr(fd, EVIOCGNAME(256), nameBuf);
        name = len > 0 ? System.Text.Encoding.UTF8.GetString(nameBuf, Math.Max(0, len - 1)) : "?";
        if (name == VirtualKeyboardName) return false; // our own paste keystrokes

        var ev = stackalloc byte[8];
        if (ioctl_ptr(fd, EVIOCGBIT(0, 8), ev) < 0) return false;
        if ((ev[0] & (1 << EV_KEY)) == 0) return false;

        var keys = stackalloc byte[KeyBitmapBytes];
        if (ioctl_ptr(fd, EVIOCGBIT(EV_KEY, KeyBitmapBytes), keys) < 0) return false;
        var span = new ReadOnlySpan<byte>(keys, KeyBitmapBytes);
        // A real keyboard has letters and Ctrl; this skips mice, power buttons,
        // lid switches and media-key-only devices.
        return TestBit(span, EvdevKeys.KEY_A) && TestBit(span, EvdevKeys.KEY_LEFTCTRL);
    }

    private void Drop(string path)
    {
        lock (_devLock)
        {
            if (_devices.Remove(path, out var fd))
            {
                close(fd);
                Log.Info("evdev", "keyboard went away");
            }
        }
    }

    public IReadOnlyCollection<UKey>? PhysicallyUp(IReadOnlyCollection<UKey> keys)
    {
        var held = new byte[KeyBitmapBytes];
        var bits = stackalloc byte[KeyBitmapBytes];
        lock (_devLock)
        {
            if (_devices.Count == 0) return null;
            foreach (var fd in _devices.Values)
            {
                if (ioctl_ptr(fd, EVIOCGKEY(KeyBitmapBytes), bits) < 0) continue;
                for (var i = 0; i < KeyBitmapBytes; i++) held[i] |= bits[i];
            }
        }
        var up = new List<UKey>();
        foreach (var k in keys)
        {
            var code = EvdevKeys.ToCode(k);
            if (code >= 0 && !TestBit(held, code)) up.Add(k);
        }
        return up;
    }

    public void Dispose()
    {
        _stop = true;
        _thread?.Join(1000);
    }
}

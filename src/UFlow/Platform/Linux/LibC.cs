using System.Runtime.InteropServices;

namespace UFlow.Platform.Linux;

/// <summary>The handful of libc calls evdev and uinput need.</summary>
internal static unsafe class LibC
{
    public const int O_RDONLY = 0, O_WRONLY = 1, O_NONBLOCK = 0x800, O_CLOEXEC = 0x80000;
    public const int EAGAIN = 11, EACCES = 13, ENODEV = 19, EINTR = 4;
    public const short POLLIN = 1, POLLERR = 8, POLLHUP = 16, POLLNVAL = 32;

    [StructLayout(LayoutKind.Sequential)]
    public struct PollFd { public int Fd; public short Events; public short Revents; }

    /// <summary>struct input_event on 64-bit Linux (24 bytes).</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct InputEvent
    {
        public long Sec, Usec;
        public ushort Type, Code;
        public int Value;
    }

    [DllImport("libc", SetLastError = true)] public static extern int open(string path, int flags);
    [DllImport("libc", SetLastError = true)] public static extern int close(int fd);
    [DllImport("libc", SetLastError = true)] public static extern nint read(int fd, void* buf, nint count);
    [DllImport("libc", SetLastError = true)] public static extern nint write(int fd, void* buf, nint count);
    [DllImport("libc", SetLastError = true)] public static extern int poll(PollFd* fds, nuint nfds, int timeout);
    [DllImport("libc", EntryPoint = "ioctl", SetLastError = true)] public static extern int ioctl_ptr(int fd, nuint req, void* arg);
    [DllImport("libc", EntryPoint = "ioctl", SetLastError = true)] public static extern int ioctl_int(int fd, nuint req, nint arg);

    // _IOC(dir, type, nr, size) = dir<<30 | size<<16 | type<<8 | nr
    private static nuint Ioc(uint dir, char type, uint nr, uint size) =>
        (nuint)((dir << 30) | (size << 16) | ((uint)type << 8) | nr);
    private const uint Read = 2, Write = 1, None = 0;

    public static nuint EVIOCGNAME(uint len) => Ioc(Read, 'E', 0x06, len);
    public static nuint EVIOCGBIT(uint ev, uint len) => Ioc(Read, 'E', 0x20 + ev, len);
    public static nuint EVIOCGKEY(uint len) => Ioc(Read, 'E', 0x18, len);

    public static readonly nuint UI_SET_EVBIT = Ioc(Write, 'U', 100, 4);
    public static readonly nuint UI_SET_KEYBIT = Ioc(Write, 'U', 101, 4);
    public static readonly nuint UI_DEV_SETUP = Ioc(Write, 'U', 3, 92);
    public static readonly nuint UI_DEV_CREATE = Ioc(None, 'U', 1, 0);
    public static readonly nuint UI_DEV_DESTROY = Ioc(None, 'U', 2, 0);

    public const ushort EV_SYN = 0, EV_KEY = 1, SYN_REPORT = 0;
    public const int KEY_MAX = 0x2ff;
    public const int KeyBitmapBytes = KEY_MAX / 8 + 1;

    public static bool TestBit(ReadOnlySpan<byte> bits, int bit) =>
        bit / 8 < bits.Length && (bits[bit / 8] & (1 << (bit % 8))) != 0;
}

internal static class SetupHint
{
    /// <summary>The command that fixes keyboard/uinput access, pointing at the
    /// copy installed next to the app when there is one.</summary>
    public static string Command
    {
        get
        {
            var dir = Path.GetDirectoryName(Environment.ProcessPath ?? "") ?? "";
            var installed = Path.Combine(dir, "linux-setup.sh");
            return File.Exists(installed) ? $"bash \"{installed}\"" : "bash scripts/linux-setup.sh";
        }
    }
}

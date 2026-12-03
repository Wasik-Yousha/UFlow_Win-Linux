using System.Runtime.InteropServices;
using UFlow.Core;
using static UFlow.Platform.Linux.LibC;

namespace UFlow.Platform.Linux;

/// <summary>
/// A virtual keyboard through /dev/uinput, used to press the paste keys in
/// whatever app has focus. Works the same on X11 and Wayland, because the
/// compositor sees it as one more keyboard. Created once at startup: a new
/// device takes a moment before the compositor starts listening to it.
/// </summary>
public sealed unsafe class UinputKeyboard : IDisposable
{
    private int _fd = -1;

    public bool IsReady => _fd >= 0;
    public string? FailureReason { get; private set; }

    private static readonly int[] KeysUsed =
    {
        EvdevKeys.KEY_LEFTCTRL, EvdevKeys.KEY_LEFTSHIFT, EvdevKeys.KEY_V, EvdevKeys.KEY_INSERT,
    };

    public bool TryCreate()
    {
        if (_fd >= 0) return true;
        var fd = open("/dev/uinput", O_WRONLY | O_NONBLOCK | O_CLOEXEC);
        if (fd < 0)
        {
            var err = Marshal.GetLastPInvokeError();
            FailureReason = err == EACCES
                ? "no permission for /dev/uinput (run scripts/linux-setup.sh, then log out and in)"
                : $"/dev/uinput unavailable (errno {err})";
            Log.Error("uinput", FailureReason);
            return false;
        }

        ioctl_int(fd, UI_SET_EVBIT, EV_KEY);
        foreach (var k in KeysUsed) ioctl_int(fd, UI_SET_KEYBIT, k);

        var setup = stackalloc byte[92];
        new Span<byte>(setup, 92).Clear();
        *(ushort*)(setup + 0) = 0x06; // BUS_VIRTUAL
        *(ushort*)(setup + 2) = 0x1209;
        *(ushort*)(setup + 4) = 0x0F10;
        *(ushort*)(setup + 6) = 1;
        var name = System.Text.Encoding.ASCII.GetBytes(EvdevKeyboard.VirtualKeyboardName);
        for (var i = 0; i < name.Length && i < 79; i++) setup[8 + i] = name[i];

        if (ioctl_ptr(fd, UI_DEV_SETUP, setup) < 0 || ioctl_int(fd, UI_DEV_CREATE, 0) < 0)
        {
            FailureReason = $"uinput device setup failed (errno {Marshal.GetLastPInvokeError()})";
            Log.Error("uinput", FailureReason);
            close(fd);
            return false;
        }
        _fd = fd;
        Log.Info("uinput", "virtual keyboard created");
        return true;
    }

    /// <summary>Presses the given paste keys and lets them go.</summary>
    public bool SendPaste(PasteKeys keys)
    {
        if (_fd < 0) return false;
        int[] chord = keys switch
        {
            PasteKeys.CtrlV => new[] { EvdevKeys.KEY_LEFTCTRL, EvdevKeys.KEY_V },
            PasteKeys.CtrlShiftV => new[] { EvdevKeys.KEY_LEFTCTRL, EvdevKeys.KEY_LEFTSHIFT, EvdevKeys.KEY_V },
            _ => new[] { EvdevKeys.KEY_LEFTSHIFT, EvdevKeys.KEY_INSERT },
        };
        var ok = true;
        foreach (var k in chord) ok &= Emit(k, 1);
        Thread.Sleep(12);
        for (var i = chord.Length - 1; i >= 0; i--) ok &= Emit(chord[i], 0);
        return ok;
    }

    private bool Emit(int code, int value)
    {
        var evs = stackalloc InputEvent[2];
        evs[0] = new InputEvent { Type = EV_KEY, Code = (ushort)code, Value = value };
        evs[1] = new InputEvent { Type = EV_SYN, Code = SYN_REPORT, Value = 0 };
        var n = write(_fd, evs, sizeof(InputEvent) * 2);
        Thread.Sleep(4);
        return n == sizeof(InputEvent) * 2;
    }

    public void Dispose()
    {
        if (_fd < 0) return;
        ioctl_int(_fd, UI_DEV_DESTROY, 0);
        close(_fd);
        _fd = -1;
    }
}

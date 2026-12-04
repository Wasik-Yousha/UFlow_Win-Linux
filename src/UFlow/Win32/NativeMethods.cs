using System.Runtime.InteropServices;

namespace UFlow.Win32;

/// <summary>
/// Every raw Win32 entry point used by the agent, in one place.
/// Declarations only — all behavior lives in the services that call them.
/// </summary>
internal static partial class NativeMethods
{
    // ---------- Low-level keyboard hook ----------
    internal const int WhKeyboardLl = 13;
    internal const int WmKeyDown = 0x0100;
    internal const int WmKeyUp = 0x0101;
    internal const int WmSysKeyDown = 0x0104;
    internal const int WmSysKeyUp = 0x0105;
    internal const uint LlkhfInjected = 0x10;
    internal const uint LlkhfExtended = 0x01;
    internal const int WmQuit = 0x0012;
    internal const int VkControl = 0x11;
    internal const int VkV = 0x56;

    [StructLayout(LayoutKind.Sequential)]
    internal struct KbdLlHookStruct
    {
        public uint VkCode;
        public uint ScanCode;
        public uint Flags;
        public uint Time;
        public IntPtr ExtraInfo;
    }

    internal delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    internal static extern IntPtr SetWindowsHookExW(int idHook,
        LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

    // No A/W variants exist for the hook-chain calls — user32 exports exactly
    // "UnhookWindowsHookEx" and "CallNextHookEx". A W suffix here is an
    // EntryPointNotFoundException on every keystroke (fixed in v0.3.3).
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    internal static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode,
        IntPtr wParam, IntPtr lParam);

    // GetModuleHandleW lives in kernel32, NOT user32 — a wrong module here
    // surfaced as EntryPointNotFoundException at hook start (fixed in v0.3.2).
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    internal static extern IntPtr GetModuleHandleW(string? lpModuleName);

    // Adds a directory to the process's DLL search path. Needed because a
    // single-file app extracts its native DLLs to a temp directory that the
    // OS loader does not search when resolving one native DLL's imports of
    // another (sherpa-onnx-c-api.dll imports onnxruntime.dll).
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    internal static extern IntPtr AddDllDirectory(string newDirectory);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    internal static extern int GetModuleFileNameW(IntPtr hModule,
        System.Text.StringBuilder lpFilename, int nSize);

    [DllImport("user32.dll")]
    internal static extern int GetMessageW(out MSG lpMsg, IntPtr hWnd,
        uint wMsgFilterMin, uint wMsgFilterMax);

    [DllImport("user32.dll")]
    internal static extern bool PostThreadMessageW(uint threadId, uint msg,
        IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    internal struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public int ptX;
        public int ptY;
    }

    [DllImport("user32.dll")]
    internal static extern short GetAsyncKeyState(int vKey);

    [DllImport("kernel32.dll")]
    internal static extern uint GetCurrentThreadId();

    // A WinExe has no console, so --self-check output would vanish. Borrow the
    // launching shell's console when there is one.
    internal const uint AttachParentProcess = 0xFFFFFFFF;

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool AttachConsole(uint processId);

    // ---------- Window placement / styles (HUD) ----------
    internal const int GwlExStyle = -20;
    internal const long WsExNoactivate = 0x08000000;
    internal const long WsExToolWindow = 0x00000080;
    internal const long WsExTopmost = 0x00000008;

    [StructLayout(LayoutKind.Sequential)]
    internal struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [StructLayout(LayoutKind.Sequential)]
    internal struct POINT
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    internal static extern IntPtr GetWindowLongPtrW(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    internal static extern IntPtr SetWindowLongPtrW(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    // ---------- Foreground window / elevation ----------
    [DllImport("user32.dll")]
    internal static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    internal static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    private const uint ProcessQueryLimitedInformation = 0x1000;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inheritHandle, uint processId);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

    private const uint TokenQuery = 0x0008;
    private const int TokenElevation = 20;

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(IntPtr process, uint desiredAccess,
        out IntPtr tokenHandle);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(IntPtr tokenHandle,
        int tokenInformationClass, out uint tokenInformation, uint length,
        out uint returnLength);

    /// <summary>True when the window's owner runs elevated (run-as-admin).</summary>
    internal static bool IsWindowElevated(IntPtr hwnd)
    {
        try
        {
            if (hwnd == IntPtr.Zero) return false;
            if (GetWindowThreadProcessId(hwnd, out var pid) == 0) return false;
            var proc = OpenProcess(ProcessQueryLimitedInformation, false, pid);
            if (proc == IntPtr.Zero)
                return false; // cannot query (e.g. higher IL we can't even open):
                              // treat as unknown, not elevated — paste attempt will
                              // be silently blocked by UIPI anyway.
            try
            {
                if (!OpenProcessToken(proc, TokenQuery, out var token))
                    return false;
                try
                {
                    if (!GetTokenInformation(token, TokenElevation, out var value,
                            sizeof(uint), out _))
                        return false;
                    return value != 0;
                }
                finally { CloseHandle(token); }
            }
            finally { CloseHandle(proc); }
        }
        catch
        {
            return false;
        }
    }

    // ---------- Clipboard (raw user32; no STA dependency) ----------
    internal const uint CfUnicodeText = 13;
    private const uint GmemMoveable = 0x0002;

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool OpenClipboard(IntPtr hWndNewOwner);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool CloseClipboard();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool EmptyClipboard();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool IsClipboardFormatAvailable(uint format);

    [DllImport("user32.dll", SetLastError = true)]
    internal static extern IntPtr SetClipboardData(uint uFormat, IntPtr hMem);

    [DllImport("user32.dll", SetLastError = true)]
    internal static extern IntPtr GetClipboardData(uint uFormat);

    [DllImport("user32.dll")]
    internal static extern uint GetClipboardSequenceNumber();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalAlloc(uint flags, nuint bytes);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalLock(IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalUnlock(IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalFree(IntPtr hMem);

    /// <summary>OpenClipboard fails while another app has it open (clipboard
    /// managers, Office, Remote Desktop's rdpclip do, briefly); retry ~150 ms.</summary>
    private static bool OpenClipboardRetrying()
    {
        for (var attempt = 0; ; attempt++)
        {
            if (OpenClipboard(IntPtr.Zero)) return true;
            if (attempt >= 9) return false;
            Thread.Sleep(15);
        }
    }

    /// <summary>Copies text to the clipboard as CF_UNICODETEXT. Returns success.</summary>
    internal static bool SetClipboardText(string text)
    {
        if (!OpenClipboardRetrying()) return false;
        try
        {
            EmptyClipboard();
            var bytes = (nuint)((text.Length + 1) * 2);
            var hMem = GlobalAlloc(GmemMoveable, bytes);
            if (hMem == IntPtr.Zero) return false;
            var ptr = GlobalLock(hMem);
            if (ptr == IntPtr.Zero) { GlobalFree(hMem); return false; }
            try
            {
                Marshal.Copy(text.ToCharArray(), 0, ptr, text.Length);
                Marshal.WriteInt16(ptr, text.Length * 2, 0); // terminator
            }
            finally { GlobalUnlock(hMem); }

            // Ownership transfers to the clipboard on success.
            return SetClipboardData(CfUnicodeText, hMem) != IntPtr.Zero
                || FreeOnFailure(hMem);
        }
        finally { CloseClipboard(); }

        static bool FreeOnFailure(IntPtr hMem) { GlobalFree(hMem); return false; }
    }

    /// <summary>
    /// Best-effort read of CF_UNICODETEXT. Reports whether the clipboard held
    /// plain text at all (so callers know when a snapshot would lose data).
    /// </summary>
    internal static string? TryGetClipboardText(out bool clipboardHeldPlainText)
    {
        clipboardHeldPlainText = false;
        if (!IsClipboardFormatAvailable(CfUnicodeText)) return null;
        if (!OpenClipboardRetrying()) return null;
        try
        {
            var handle = GetClipboardData(CfUnicodeText);
            if (handle == IntPtr.Zero) return null;
            var ptr = GlobalLock(handle);
            if (ptr == IntPtr.Zero) return null;
            try
            {
                clipboardHeldPlainText = true;
                return Marshal.PtrToStringUni(ptr);
            }
            finally { GlobalUnlock(handle); }
        }
        finally { CloseClipboard(); }
    }

    // ---------- Synthetic input ----------
    [StructLayout(LayoutKind.Sequential)]
    internal struct INPUT
    {
        public uint type;
        public InputUnion U;
        public static int Size => Marshal.SizeOf<INPUT>();
    }

    [StructLayout(LayoutKind.Explicit)]
    internal struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    private const uint InputKeyboard = 1;
    private const uint KeyEventfKeyUp = 0x0002;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll")]
    internal static extern uint MapVirtualKeyW(uint uCode, uint uMapType);

    /// <summary>Synthesizes Ctrl+V against whatever has keyboard focus.</summary>
    internal static bool SendCtrlV()
    {
        var scanV = MapVirtualKeyW(VkV, 0 /*MAPVK_VK_TO_VSC*/);
        var scanCtl = MapVirtualKeyW(VkControl, 0);
        var inputs = new INPUT[4];
        inputs[0] = KeyInput(VkControl, scanCtl, down: true);
        inputs[1] = KeyInput(VkV, scanV, down: true);
        inputs[2] = KeyInput(VkV, scanV, down: false);
        inputs[3] = KeyInput(VkControl, scanCtl, down: false);
        var sent = SendInput((uint)inputs.Length, inputs, INPUT.Size);
        return sent == inputs.Length;
    }

    /// <summary>Taps vkE8, a virtual key no layout or app uses, so a Win or
    /// Alt release that follows doesn't count as a lone tap.</summary>
    internal static bool SendMenuMask()
    {
        const int vkMask = 0xE8;
        var inputs = new[] { KeyInput(vkMask, 0, down: true), KeyInput(vkMask, 0, down: false) };
        return SendInput((uint)inputs.Length, inputs, INPUT.Size) == inputs.Length;
    }

    private static INPUT KeyInput(int vk, uint scan, bool down) => new()
    {
        type = InputKeyboard,
        U = new InputUnion
        {
            ki = new KEYBDINPUT
            {
                wVk = (ushort)vk,
                wScan = (ushort)scan,
                dwFlags = down ? 0u : KeyEventfKeyUp,
                time = 0,
                dwExtraInfo = IntPtr.Zero,
            },
        },
    };
}

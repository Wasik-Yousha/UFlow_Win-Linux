using System.Runtime.InteropServices;

namespace UFlow.Core.Cleanup;

/// <summary>
/// How much memory the machine has, and how much it could hand out now
/// (Linux: MemAvailable, which counts reclaimable page cache; Windows: the
/// available physical memory). Stands in for the Mac's memory-pressure source,
/// which Windows and Linux have no portable equivalent of.
/// </summary>
internal static class SystemMemory
{
    /// <summary>Installed physical memory (what the Mac's model tiers compare).</summary>
    public static ulong Total
    {
        get
        {
            if (OperatingSystem.IsWindows() && Status() is { } s) return s.ullTotalPhys;
            if (OperatingSystem.IsLinux() && MemInfo("MemTotal") is { } kb) return kb * 1024;
            return (ulong)Math.Max(0, GC.GetGCMemoryInfo().TotalAvailableMemoryBytes);
        }
    }

    /// <summary>Memory available without swapping, or null when unknown.</summary>
    public static ulong? Available
    {
        get
        {
            try
            {
                if (OperatingSystem.IsWindows()) return Status()?.ullAvailPhys;
                if (OperatingSystem.IsLinux()) return MemInfo("MemAvailable") is { } kb ? kb * 1024 : null;
            }
            catch { }
            return null;
        }
    }

    private static ulong? MemInfo(string key)
    {
        try
        {
            foreach (var line in File.ReadLines("/proc/meminfo"))
            {
                if (!line.StartsWith(key + ":", StringComparison.Ordinal)) continue;
                var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                return parts.Length >= 2 && ulong.TryParse(parts[1], out var kb) ? kb : null;
            }
        }
        catch { }
        return null;
    }

    /// <summary>This process's resident memory split into anonymous (heap, KV
    /// cache) and file-backed (the memory-mapped weights, reclaimable) parts.
    /// Linux only; null elsewhere.</summary>
    public static (ulong Anon, ulong File)? ProcessResident()
    {
        if (!OperatingSystem.IsLinux()) return null;
        try
        {
            ulong anon = 0, file = 0;
            foreach (var line in File.ReadLines("/proc/self/status"))
            {
                var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2 || !ulong.TryParse(parts[1], out var kb)) continue;
                if (parts[0] == "RssAnon:") anon = kb * 1024;
                else if (parts[0] == "RssFile:") file = kb * 1024;
            }
            return (anon, file);
        }
        catch { return null; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);

    private static MemoryStatusEx? Status()
    {
        try
        {
            var s = new MemoryStatusEx { dwLength = (uint)Marshal.SizeOf<MemoryStatusEx>() };
            return GlobalMemoryStatusEx(ref s) ? s : null;
        }
        catch { return null; }
    }
}

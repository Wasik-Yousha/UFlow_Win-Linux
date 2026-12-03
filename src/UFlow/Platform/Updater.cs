using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using UFlow.Core;

namespace UFlow.Platform;

/// <summary>
/// The Mac's update check and one-click update, for Windows and Linux.
///  - Check: every 4 hours (and shortly after launch) ask GitHub which tag
///    "latest" points to. Only the version number is fetched; nothing is sent.
///    Off in Settings.
///  - Install: download this OS's asset and SHA256SUMS from that release,
///    verify, swap the running binary in place, reopen. Anything unexpected
///    opens the release page instead, so an update is never a dead end.
/// </summary>
public sealed class Updater : IDisposable
{
    public const string Repo = "Wasik-Yousha/UFlow_Win-Linux";
    private static readonly TimeSpan Interval = TimeSpan.FromHours(4);

    private readonly HttpClient _http = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(20),
    };
    private Timer? _timer;
    private int _busy;

    public static string CurrentVersion =>
        Environment.GetEnvironmentVariable("UFLOW_PRETEND_VERSION")
        ?? typeof(Updater).Assembly.GetName().Version?.ToString(3) ?? "0";

    /// <summary>The newer version waiting, or null.</summary>
    public string? Available { get; private set; }

    public event Action<string>? UpdateAvailable;

    /// <summary>Progress text for the UI ("Downloading update… 40%").</summary>
    public event Action<string>? Status;

    private static string AssetName => OperatingSystem.IsWindows() ? "UFlow.exe" : "UFlow-linux-x64.tar.gz";

    public void SetEnabled(bool enabled)
    {
        _timer?.Dispose();
        _timer = null;
        if (!enabled) { Available = null; return; }
        _timer = new Timer(_ => _ = CheckAsync(), null, TimeSpan.FromSeconds(30), Interval);
    }

    public async Task CheckAsync()
    {
        try
        {
            _http.DefaultRequestHeaders.UserAgent.TryParseAdd("UFlow");
            // The releases/latest redirect names the tag; unlike api.github.com
            // it has no anonymous rate limit a shared network can exhaust.
            using var resp = await _http.GetAsync($"https://github.com/{Repo}/releases/latest");
            var location = resp.Headers.Location?.ToString();
            if (location is null) return;
            var latest = UpdateVersion.FromTag(location[(location.LastIndexOf('/') + 1)..]);
            if (!UpdateVersion.IsNewer(latest, CurrentVersion)) return;
            if (Available == latest) return;
            Available = latest;
            Log.Info("update", $"available: {latest}");
            UpdateAvailable?.Invoke(latest);
        }
        catch (Exception ex)
        {
            Log.Info("update", $"check skipped: {ex.GetType().Name}"); // offline is normal
        }
    }

    /// <summary>Downloads, verifies and swaps in the new version, then calls
    /// <paramref name="quit"/> after the new copy has been started.</summary>
    public async Task InstallAsync(Action quit)
    {
        if (Available is not { } version || Interlocked.Exchange(ref _busy, 1) == 1) return;
        try
        {
            var me = Environment.GetEnvironmentVariable("APPIMAGE") is { Length: > 0 } img ? img : Environment.ProcessPath
                ?? throw new InvalidOperationException("can't tell where UFlow is installed");
            if (Path.GetFileNameWithoutExtension(me) is "dotnet")
                throw new InvalidOperationException("this copy runs under dotnet (a dev build)");

            var baseUrl = $"https://github.com/{Repo}/releases/download/v{version}/";
            using var dl = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
            dl.DefaultRequestHeaders.UserAgent.TryParseAdd("UFlow");

            Status?.Invoke("Checking the update…");
            var sums = await dl.GetStringAsync(baseUrl + "SHA256SUMS");
            var expected = UpdateVersion.ChecksumFor(sums, AssetName)
                ?? throw new InvalidOperationException("no checksum published");

            var work = Directory.CreateTempSubdirectory("UFlowUpdate-").FullName;
            var asset = Path.Combine(work, AssetName);
            await DownloadAsync(dl, baseUrl + AssetName, asset);

            string actual;
            await using (var f = File.OpenRead(asset))
                actual = Convert.ToHexString(await SHA256.HashDataAsync(f)).ToLowerInvariant();
            if (actual != expected) throw new InvalidOperationException("checksum mismatch");

            Status?.Invoke("Installing — UFlow will reopen");
            var staged = OperatingSystem.IsWindows() ? asset : ExtractLinuxBinary(asset, work);
            Swap(me, staged);
            Log.Info("update", $"installed {version}; restarting");
            Process.Start(new ProcessStartInfo(me, "--after-update") { UseShellExecute = false });
            quit();
        }
        catch (Exception ex)
        {
            Log.Error("update", $"one-click update failed: {ex.Message}");
            Status?.Invoke("Couldn't update in place, so the download page opened.");
            OpenUrl($"https://github.com/{Repo}/releases/latest");
            Interlocked.Exchange(ref _busy, 0);
        }
    }

    private async Task DownloadAsync(HttpClient http, string url, string to)
    {
        using var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
        resp.EnsureSuccessStatusCode();
        var total = resp.Content.Headers.ContentLength ?? 0;
        await using var src = await resp.Content.ReadAsStreamAsync();
        await using var dst = File.Create(to);
        var buf = new byte[81920];
        long done = 0;
        var lastPct = -1;
        int n;
        while ((n = await src.ReadAsync(buf)) > 0)
        {
            await dst.WriteAsync(buf.AsMemory(0, n));
            done += n;
            var pct = total > 0 ? (int)(100 * done / total) : 0;
            if (pct / 5 != lastPct / 5) { lastPct = pct; Status?.Invoke($"Downloading update… {pct}%"); }
        }
    }

    private static string ExtractLinuxBinary(string tarball, string work)
    {
        var dir = Path.Combine(work, "x");
        Directory.CreateDirectory(dir);
        using (var gz = new GZipStream(File.OpenRead(tarball), CompressionMode.Decompress))
            TarFile.ExtractToDirectory(gz, dir, overwriteFiles: true);
        var bin = Path.Combine(dir, "UFlow", "UFlow");
        if (!File.Exists(bin)) throw new InvalidOperationException("package has no UFlow binary");
        // Keep the installed permission script in step with the app.
        var setup = Path.Combine(dir, "UFlow", "linux-setup.sh");
        if (File.Exists(setup)) File.Copy(setup, Path.Combine(work, "linux-setup.sh"), true);
        return bin;
    }

    /// <summary>
    /// Both OSes allow renaming a running executable: the old file moves
    /// aside, the new one takes its name, and the old copy is removed on the
    /// next launch (<see cref="CleanUpAfterUpdate"/>).
    /// </summary>
    private static void Swap(string target, string staged)
    {
        var old = target + ".old";
        if (File.Exists(old)) File.Delete(old);
        var next = target + ".new";
        File.Copy(staged, next, overwrite: true);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(next, File.GetUnixFileMode(target) | UnixFileMode.UserExecute);
        File.Move(target, old);
        try { File.Move(next, target); }
        catch { File.Move(old, target); throw; } // put the working copy back
        var setup = Path.Combine(Path.GetDirectoryName(staged)!, "..", "..", "linux-setup.sh");
        var installedSetup = Path.Combine(Path.GetDirectoryName(target)!, "linux-setup.sh");
        try { if (File.Exists(setup) && File.Exists(installedSetup)) File.Copy(setup, installedSetup, true); } catch { }
    }

    public static void CleanUpAfterUpdate()
    {
        try
        {
            var me = Environment.ProcessPath;
            if (me is not null && File.Exists(me + ".old")) File.Delete(me + ".old");
            foreach (var d in Directory.GetDirectories(Path.GetTempPath(), "UFlowUpdate-*"))
                try { Directory.Delete(d, true); } catch { }
        }
        catch { }
    }

    public static void OpenUrl(string url)
    {
        try
        {
            if (OperatingSystem.IsWindows()) Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            else Process.Start("xdg-open", url);
        }
        catch { }
    }

    public void Dispose()
    {
        _timer?.Dispose();
        _http.Dispose();
    }
}

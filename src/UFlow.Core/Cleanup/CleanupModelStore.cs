using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace UFlow.Core.Cleanup;

/// <summary>Where the chosen clean-up model is (the Mac's <c>CleanupController.Phase</c>).</summary>
public abstract record CleanupPhase
{
    private CleanupPhase() { }

    public sealed record NotDownloaded : CleanupPhase;
    /// <param name="Fraction">0…1 of the file, counting a resumed part already on disk.</param>
    public sealed record Downloading(double Fraction) : CleanupPhase;
    public sealed record Ready : CleanupPhase;
    public sealed record Failed(string Reason) : CleanupPhase;
}

/// <summary>A download that could not finish; the message is shown in Settings.</summary>
public sealed class CleanupDownloadException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// The clean-up model files on disk, as Settings shows them (the Mac's
/// <c>CleanupController</c> plus the download half of <c>LocalLLM</c>).
///
/// One model is chosen (by memory, <see cref="CleanupModels.ChoicesForMemory"/>,
/// or the stored choice when it is allowed). Nothing ships inside the app:
/// <see cref="StartDownload"/> fetches the file from Hugging Face into
/// <c>&lt;file&gt;.part</c>, checks its exact size and SHA-256, and only then
/// moves it into place, so nothing half-written is ever "installed".
///
/// Different from the Mac: a cancelled or dropped download resumes where it
/// stopped (HTTP Range) instead of starting over (the Mac resumes only within
/// one attempt), and a <c>.part</c> already at full size is verified without
/// a request.
/// </summary>
public sealed class CleanupModelStore : IDisposable
{
    /// <summary>Kept free on top of the download, as on the Mac.</summary>
    public const long DiskHeadroom = 512L << 20;
    private const int MaxAttempts = 4;
    private static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(60);

    private readonly HttpClient _http;
    private readonly IReadOnlyList<CleanupModelInfo> _all;
    private readonly Func<string, long?> _freeSpace;
    private readonly object _gate = new();
    private CancellationTokenSource? _downloadCts;
    private Task? _download;
    private CleanupPhase _phase;
    private CleanupModelInfo? _active;

    public CleanupModelStore(string directory, ulong physicalMemory, string? chosenId = null,
        HttpMessageHandler? handler = null, Func<string, long?>? freeSpace = null)
        : this(directory, CleanupModels.All, CleanupModels.ChoicesForMemory(physicalMemory), chosenId, handler, freeSpace)
    {
    }

    /// <summary>With a given model set (tests use small fake files).</summary>
    internal CleanupModelStore(string directory, IReadOnlyList<CleanupModelInfo> all,
        IReadOnlyList<CleanupModelInfo> choices, string? chosenId, HttpMessageHandler? handler,
        Func<string, long?>? freeSpace)
    {
        Directory = directory;
        _all = all;
        Choices = choices;
        Model = CleanupModels.ById(chosenId) is { } stored && Choices.Contains(stored) ? stored : Choices[0];
        _http = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        _http.Timeout = Timeout.InfiniteTimeSpan;   // a stall timeout guards each read instead
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("UFlow");
        _freeSpace = freeSpace ?? FreeSpace;
        _phase = IsInstalled(Model) ? new CleanupPhase.Ready() : new CleanupPhase.NotDownloaded();
        _active = FindActive();
    }

    /// <summary>models/ under the app's data folder.</summary>
    public string Directory { get; }

    /// <summary>The models this machine's memory allows, default first; more than one only at 18 GB+.</summary>
    public IReadOnlyList<CleanupModelInfo> Choices { get; }

    /// <summary>The chosen model (what Download fetches).</summary>
    public CleanupModelInfo Model { get; private set; }

    public CleanupPhase Phase { get { lock (_gate) return _phase; } }

    /// <summary>
    /// The model clean-up actually runs on: the chosen one when installed,
    /// otherwise the largest smaller one already on disk (a stand-in while
    /// the chosen one downloads); never one above the chosen model. Null when
    /// none is installed.
    /// </summary>
    public CleanupModelInfo? Active { get { lock (_gate) return _active; } }

    /// <summary>A smaller installed model standing in for the chosen one, shown in Settings.</summary>
    public CleanupModelInfo? StandIn => Active is { } a && a != Model ? a : null;

    /// <summary>Clean-up can run: some suitable model is installed.</summary>
    public bool IsReady => Active is not null;

    /// <summary>Phase, choice or the installed set changed. Any thread.</summary>
    public event Action? Changed;

    /// <summary><see cref="CleanupModels.ActiveModel"/> over this store's models.</summary>
    private CleanupModelInfo? FindActive() =>
        _all.Where(m => m.Bytes <= Model.Bytes && IsInstalled(m)).MaxBy(m => m.Bytes);

    public string PathOf(CleanupModelInfo model) => Path.Combine(Directory, model.File);

    private string PartOf(CleanupModelInfo model) => PathOf(model) + ".part";

    /// <summary>Installed: present at exactly its size (the checksum is checked before
    /// the file is moved into place).</summary>
    public bool IsInstalled(CleanupModelInfo model)
    {
        try
        {
            var info = new FileInfo(PathOf(model));
            return info.Exists && info.Length == model.Bytes;
        }
        catch { return false; }
    }

    /// <summary>Bytes of a partial download on disk (what a Download resumes from).</summary>
    public long PartialBytes(CleanupModelInfo model)
    {
        try
        {
            var info = new FileInfo(PartOf(model));
            return info.Exists ? info.Length : 0;
        }
        catch { return 0; }
    }

    /// <summary>"2.8 GB".</summary>
    public static string SizeText(long bytes) => $"{bytes / 1e9:0.0} GB";

    /// <summary>Re-reads what is on disk (cheap: file sizes). Called at each dictation,
    /// so a model installed or removed elsewhere is picked up.</summary>
    public void Refresh()
    {
        bool changed;
        lock (_gate)
        {
            var before = (_phase, _active);
            var installed = IsInstalled(Model);
            if (installed && _phase is CleanupPhase.NotDownloaded or CleanupPhase.Failed) _phase = new CleanupPhase.Ready();
            else if (!installed && _phase is CleanupPhase.Ready) _phase = new CleanupPhase.NotDownloaded();
            _active = FindActive();
            changed = before != (_phase, _active);
        }
        if (changed) Raise();
    }

    /// <summary>Switches the chosen model (Settings menu). A download in progress for the
    /// old choice is cancelled; the new one needs its own Download unless it is on disk.</summary>
    public bool Choose(CleanupModelInfo choice)
    {
        lock (_gate)
        {
            if (choice == Model || !Choices.Contains(choice)) return false;
            _downloadCts?.Cancel();
            Model = choice;
            _phase = IsInstalled(choice) ? new CleanupPhase.Ready() : new CleanupPhase.NotDownloaded();
            _active = FindActive();
        }
        Raise();
        return true;
    }

    /// <summary>Starts (or resumes) downloading the chosen model in the background.
    /// No-op while one runs or when it is installed.</summary>
    public void StartDownload() => _ = DownloadAsync(CancellationToken.None);

    /// <summary>
    /// <see cref="StartDownload"/>, awaitable (the CLI, tests). Joins a download
    /// already running. Ends in <see cref="CleanupPhase.Ready"/>,
    /// <see cref="CleanupPhase.NotDownloaded"/> (cancelled: the part stays for
    /// the next attempt) or <see cref="CleanupPhase.Failed"/>; never throws.
    /// </summary>
    public Task DownloadAsync(CancellationToken ct)
    {
        lock (_gate)
        {
            if (_download is { IsCompleted: false } running) return running;
            if (_phase is CleanupPhase.Ready && IsInstalled(Model)) return Task.CompletedTask;
            var model = Model;
            var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            _downloadCts = cts;
            _lastReported = -1;
            _phase = new CleanupPhase.Downloading(Math.Min(1, PartialBytes(model) / (double)model.Bytes));
            _download = Task.Run(() => RunDownloadAsync(model, cts));
        }
        Raise();
        return _download;
    }

    /// <summary>For a Cancel button: stops a download in progress (no-op otherwise).</summary>
    public void CancelDownload()
    {
        lock (_gate) _downloadCts?.Cancel();
    }

    /// <summary>
    /// Deletes the chosen model, any stand-in in use and their partial downloads
    /// (Remove clean-up model). The caller must have unloaded them first:
    /// Windows can't delete a mapped file.
    /// </summary>
    public void Remove()
    {
        Task? running;
        lock (_gate)
        {
            _downloadCts?.Cancel();
            running = _download;
        }
        try { running?.Wait(TimeSpan.FromSeconds(5)); } catch { }
        lock (_gate)
        {
            foreach (var m in new[] { Model, _active }.OfType<CleanupModelInfo>().Distinct())
            {
                TryDelete(PathOf(m));
                TryDelete(PartOf(m));
            }
            _phase = new CleanupPhase.NotDownloaded();
            _active = FindActive();
        }
        Raise();
    }

    private async Task RunDownloadAsync(CleanupModelInfo model, CancellationTokenSource cts)
    {
        CleanupPhase end;
        try
        {
            await InstallAsync(model, f => SetProgress(model, f), cts.Token).ConfigureAwait(false);
            end = new CleanupPhase.Ready();
            Log.Info("cleanup", $"installed {model.File}");
        }
        catch (OperationCanceledException)
        {
            end = new CleanupPhase.NotDownloaded();
            Log.Info("cleanup", $"download of {model.File} cancelled at {PartialBytes(model) >> 20} MB");
        }
        catch (Exception ex)
        {
            var reason = ex is CleanupDownloadException ? ex.Message : $"Clean-up model download failed ({ex.Message})";
            end = new CleanupPhase.Failed(reason);
            Log.Warn("cleanup", $"download of {model.File} failed: {ex.GetType().Name}: {ex.Message}");
        }
        lock (_gate)
        {
            if (model == Model) _phase = end;
            _active = FindActive();
            if (ReferenceEquals(_downloadCts, cts)) _downloadCts = null;
        }
        cts.Dispose();
        Raise();
    }

    private double _lastReported = -1;

    private void SetProgress(CleanupModelInfo model, double fraction)
    {
        lock (_gate)
        {
            if (model != Model || _phase is not CleanupPhase.Downloading) return;
            // About every 0.2%: enough for a smooth bar without flooding the UI.
            if (fraction < 1 && Math.Abs(fraction - _lastReported) < 0.002) return;
            _lastReported = fraction;
            _phase = new CleanupPhase.Downloading(fraction);
        }
        Raise();
    }

    /// <summary>Downloads (resuming a partial file), verifies and installs one model.</summary>
    internal async Task InstallAsync(CleanupModelInfo model, Action<double> progress, CancellationToken ct)
    {
        if (IsInstalled(model)) return;
        System.IO.Directory.CreateDirectory(Directory);
        var part = PartOf(model);
        long have = PartialBytes(model);
        if (have > model.Bytes) { TryDelete(part); have = 0; }

        var needed = model.Bytes - have + DiskHeadroom;
        if (_freeSpace(Directory) is { } free && free < needed)
            throw new CleanupDownloadException(
                $"Not enough disk space for the clean-up model (needs {SizeText(needed)})");

        int attempt = 0;
        while (have < model.Bytes)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                have = await FetchAsync(model, part, have, progress, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or TimeoutException
                                       && !ct.IsCancellationRequested && ++attempt < MaxAttempts)
            {
                // A dropped connection resumes from where it stopped.
                Log.Warn("cleanup", $"download interrupted at {have >> 20} MB ({ex.GetType().Name}); retrying");
                await Task.Delay(TimeSpan.FromSeconds(2 * attempt), ct).ConfigureAwait(false);
                have = PartialBytes(model);
            }
        }
        progress(1);

        // A truncated or corrupted file would load as garbage or crash
        // llama.cpp, so nothing is installed unless it matches exactly.
        if (new FileInfo(part).Length != model.Bytes || !string.Equals(
                await Sha256Async(part, ct).ConfigureAwait(false), model.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            TryDelete(part);
            throw new CleanupDownloadException("Clean-up model download was corrupted. Try again.");
        }
        ct.ThrowIfCancellationRequested();
        File.Move(part, PathOf(model), overwrite: true);
    }

    /// <summary>One request from <paramref name="have"/> on; returns the bytes now on disk.</summary>
    private async Task<long> FetchAsync(CleanupModelInfo model, string part, long have, Action<double> progress,
        CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, model.Url);
        if (have > 0) request.Headers.Range = new RangeHeaderValue(have, null);
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)
            .ConfigureAwait(false);

        if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
        {
            // Nothing past what we have: complete if the size is right (the hash
            // decides), otherwise the part is bad; start over.
            if (have == model.Bytes) return have;
            TryDelete(part);
            throw new HttpRequestException("range not satisfiable; restarting the download");
        }
        if (!response.IsSuccessStatusCode)
            throw new CleanupDownloadException($"Clean-up model download failed (HTTP {(int)response.StatusCode})");

        bool resumed = response.StatusCode == HttpStatusCode.PartialContent
                       && response.Content.Headers.ContentRange?.From == have;
        if (!resumed) have = 0;   // a plain 200 (the server ignored Range): from the start

        await using var file = new FileStream(part, resumed ? FileMode.Append : FileMode.Create, FileAccess.Write,
            FileShare.Read, 1 << 20, useAsync: true);
        await using var body = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        var buffer = new byte[1 << 20];
        using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
        while (true)
        {
            stall.CancelAfter(StallTimeout);
            int n;
            try { n = await body.ReadAsync(buffer, stall.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new TimeoutException("the download stalled");
            }
            if (n == 0) break;
            if (have + n > model.Bytes)
            {
                file.Close();
                TryDelete(part);
                throw new CleanupDownloadException("Clean-up model download was corrupted. Try again.");
            }
            await file.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
            have += n;
            progress(have / (double)model.Bytes);
        }
        await file.FlushAsync(ct).ConfigureAwait(false);
        if (have < model.Bytes) throw new IOException("the connection closed early");
        return have;
    }

    /// <summary>SHA-256 as lowercase hex, streamed (several GB: never all in memory).</summary>
    public static async Task<string> Sha256Async(string path, CancellationToken ct)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 8 << 20,
            useAsync: true);
        var hash = await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static long? FreeSpace(string directory)
    {
        try { return new DriveInfo(Path.GetFullPath(directory)).AvailableFreeSpace; }
        catch { return null; }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception ex) { Log.Warn("cleanup", $"could not delete {Path.GetFileName(path)}: {ex.GetType().Name}"); }
    }

    private void Raise()
    {
        try { Changed?.Invoke(); }
        catch (Exception ex) { Log.Warn("cleanup", $"Changed handler: {ex.GetType().Name}"); }
    }

    public void Dispose()
    {
        CancelDownload();
        _http.Dispose();
    }
}

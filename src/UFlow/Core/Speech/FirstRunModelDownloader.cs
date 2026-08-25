using System.Diagnostics;
using UFlow.Core;

namespace UFlow.Core.Speech;

public sealed record ModelDownloadProgress(
    string CurrentFile,
    long CompletedBytes,
    long TotalBytes)
{
    public int Percent => TotalBytes <= 0 ? 0 : (int)(100.0 * CompletedBytes / TotalBytes);
}

/// <summary>
/// Fetches the Parakeet int8 artifacts into %LOCALAPPDATA%\UFlow\models\parakeet-v2\
/// on first run. Entirely inside the app: a plain HttpClient stream, no
/// browser, no popups, no external downloader. Supports resume via HTTP Range
/// so an interrupted download continues instead of restarting.
/// </summary>
public sealed class FirstRunModelDownloader
{
    private readonly HttpClient _http;
    private readonly string _modelDir;

    /// <summary>Throttled progress for quiet surfaces (tray tooltip).</summary>
    public event Action<ModelDownloadProgress>? Progress;

    public FirstRunModelDownloader(string modelDir)
    {
        _modelDir = modelDir;
        _http = new HttpClient(new SocketsHttpHandler
        {
            AutomaticDecompression = System.Net.DecompressionMethods.None,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
        });
        _http.Timeout = Timeout.InfiniteTimeSpan; // large file; we handle stalls ourselves
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("UFlow-Windows/0.1");
        _http.DefaultRequestHeaders.ConnectionClose = false;
    }

    public bool IsModelPresent() => ModelManifest.IsComplete(_modelDir);

    /// <summary>
    /// Ensures every artifact exists and is complete; downloads what's missing.
    /// Safe to call repeatedly (idempotent, resumes partial files).
    /// </summary>
    public async Task EnsureModelAsync(CancellationToken ct)
    {
        Directory.CreateDirectory(_modelDir);
        var total = ModelManifest.TotalBytes;

        foreach (var file in ModelManifest.Files)
        {
            ct.ThrowIfCancellationRequested();
            if (ModelManifest.IsFileOk(_modelDir, file))
                continue;

            Log.Info("model", $"downloading {file.FileName} ({file.ExpectedBytes} bytes)");
            await DownloadOneAsync(file, ct);
            if (!ModelManifest.IsFileOk(_modelDir, file))
            {
                Log.Error("model", $"integrity check failed after download: {file.FileName}");
                throw new InvalidOperationException(
                    $"Downloaded model file failed verification: {file.FileName}");
            }
            Report(file, completedSoFar(file), total);
        }

        Log.Info("model", "all artifacts present");
    }

    private long completedSoFar(ModelFile justFinished)
    {
        long done = 0;
        foreach (var f in ModelManifest.Files)
        {
            if (!ModelManifest.IsFileOk(_modelDir, f)) continue;
            done += f == justFinished ? f.ExpectedBytes : f.ExpectedBytes;
        }
        return done;
    }

    private async Task DownloadOneAsync(ModelFile file, CancellationToken ct)
    {
        var destPath = Path.Combine(_modelDir, file.FileName);
        var partPath = destPath + ".part";

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var existing = File.Exists(partPath) ? new FileInfo(partPath).Length : 0;

            using var request = new HttpRequestMessage(HttpMethod.Get, file.Url);
            if (existing > 0)
                request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(existing, null);

            using var response = await _http.SendAsync(request,
                HttpCompletionOption.ResponseHeadersRead, ct);
            if ((int)response.StatusCode >= 400 && response.StatusCode != System.Net.HttpStatusCode.RequestedRangeNotSatisfiable)
                throw new InvalidOperationException(
                    $"Model download failed: HTTP {(int)response.StatusCode} for {file.FileName}");

            long startOffset = existing;
            if (response.StatusCode == System.Net.HttpStatusCode.RequestedRangeNotSatisfiable)
            {
                // .part is already complete server-side; finalize below.
                FinalizePart(partPath, destPath);
                return;
            }
            if (existing > 0 &&
                response.StatusCode == System.Net.HttpStatusCode.OK)
            {
                // Server ignored the range; restart from zero.
                startOffset = 0;
                DeleteQuietly(partPath);
            }

            await using var remote = await response.Content.ReadAsStreamAsync(ct);
            await using var local = new FileStream(partPath, FileMode.Append,
                FileAccess.Write, FileShare.None, 256 * 1024, useAsync: true);
            if (startOffset > 0 && local.Length != startOffset)
                throw new InvalidOperationException(".part size desync");

            var buffer = new byte[256 * 1024];
            var lastReport = Stopwatch.StartNew();
            int read;
            while ((read = await remote.ReadAsync(buffer, ct)) > 0)
            {
                await local.WriteAsync(buffer.AsMemory(0, read), ct);
                if (lastReport.ElapsedMilliseconds > 250)
                {
                    lastReport.Restart();
                    long done = 0;
                    foreach (var f in ModelManifest.Files)
                        if (f != file && ModelManifest.IsFileOk(_modelDir, f))
                            done += f.ExpectedBytes;
                    done += Math.Min(local.Length, file.ExpectedBytes);
                    Progress?.Invoke(new ModelDownloadProgress(file.FileName, done, ModelManifest.TotalBytes));
                }
            }
            await local.FlushAsync(ct);

            FinalizePart(partPath, destPath);
            return;
        }
    }

    private static void FinalizePart(string partPath, string destPath)
    {
        if (File.Exists(destPath)) DeleteQuietly(destPath);
        File.Move(partPath, destPath);
    }

    private void Report(ModelFile file, long done, long total) =>
        Progress?.Invoke(new ModelDownloadProgress(file.FileName, done, total));

    private static void DeleteQuietly(string path)
    {
        try { File.Delete(path); } catch { /* best effort */ }
    }
}

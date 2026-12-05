using System.Net;
using System.Security.Cryptography;
using UFlow.Core.Cleanup;
using Xunit;

namespace UFlow.Tests;

/// <summary>
/// CleanupModelStore's states and downloads, against small fake model files
/// served by a fake HTTP handler, in a temp directory (never the real models
/// folder).
/// </summary>
public class CleanupModelStoreTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("uflow-cleanup-store").FullName;

    private static readonly byte[] SmallBytes = Fill(48_000, 1);
    private static readonly byte[] BigBytes = Fill(96_000, 2);
    private static readonly CleanupModelInfo Small = Info("e2b", "small.gguf", SmallBytes);
    private static readonly CleanupModelInfo Big = Info("e4b", "big.gguf", BigBytes);

    private static byte[] Fill(int n, int seed)
    {
        var b = new byte[n];
        new Random(seed).NextBytes(b);
        return b;
    }

    private static CleanupModelInfo Info(string id, string file, byte[] content) =>
        new(id, id.ToUpperInvariant(), "test", file, "test-repo", content.Length,
            Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant());

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    /// <summary>Serves a model's bytes, honouring Range unless told not to; records requests.</summary>
    private sealed class FakeServer : HttpMessageHandler
    {
        public readonly List<string?> Ranges = new();
        public Func<HttpRequestMessage, byte[], HttpResponseMessage?>? Override;
        public bool IgnoreRange;
        public Stream? SlowBody;
        private readonly Dictionary<string, byte[]> _files;

        public FakeServer(params (CleanupModelInfo Info, byte[] Bytes)[] files) =>
            _files = files.ToDictionary(f => f.Info.Url, f => f.Bytes);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Ranges.Add(request.Headers.Range?.ToString());
            if (!_files.TryGetValue(request.RequestUri!.ToString(), out var bytes))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            if (Override?.Invoke(request, bytes) is { } custom) return Task.FromResult(custom);
            if (SlowBody is not null)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(SlowBody) });
            var from = request.Headers.Range?.Ranges.First().From;
            if (from is { } start && !IgnoreRange)
            {
                if (start >= bytes.Length)
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.RequestedRangeNotSatisfiable));
                var part = new HttpResponseMessage(HttpStatusCode.PartialContent)
                {
                    Content = new ByteArrayContent(bytes, (int)start, bytes.Length - (int)start),
                };
                part.Content.Headers.ContentRange = new System.Net.Http.Headers.ContentRangeHeaderValue(
                    start, bytes.Length - 1, bytes.Length);
                return Task.FromResult(part);
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) });
        }
    }

    /// <summary>Sends a first chunk, then waits until the read is cancelled.</summary>
    private sealed class StallingStream(byte[] first) : Stream
    {
        private bool _sent;
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            if (!_sent)
            {
                _sent = true;
                first.CopyTo(buffer);
                return first.Length;
            }
            await Task.Delay(Timeout.Infinite, ct);
            return 0;
        }
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) =>
            ReadAsync(buffer.AsMemory(offset, count), ct).AsTask();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => 0; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private CleanupModelStore Store(FakeServer server, CleanupModelInfo[]? choices = null, long? free = null) =>
        new(_dir, new[] { Small, Big }, choices ?? new[] { Small }, null, server, _ => free);

    private string Part(CleanupModelInfo m) => Path.Combine(_dir, m.File + ".part");

    [Fact]
    public void ChoicesFollowMemoryAndAStoredChoiceOnlyWhenAllowed()
    {
        const ulong gib = 1UL << 30;
        Assert.Equal(new[] { CleanupModels.E2B }, new CleanupModelStore(_dir, 8 * gib).Choices);
        Assert.Equal(CleanupModels.E4B, new CleanupModelStore(_dir, 24 * gib).Model);
        Assert.Equal(CleanupModels.E12B, new CleanupModelStore(_dir, 24 * gib, "e12b").Model);
        Assert.Equal(CleanupModels.E2B, new CleanupModelStore(_dir, 8 * gib, "e12b").Model);   // not allowed at 8 GB
        var store = new CleanupModelStore(_dir, 8 * gib);
        Assert.IsType<CleanupPhase.NotDownloaded>(store.Phase);
        Assert.False(store.IsReady);
        Assert.Null(store.Active);
    }

    [Fact]
    public async Task DownloadsVerifiesAndInstalls()
    {
        var server = new FakeServer((Small, SmallBytes));
        using var store = Store(server);
        var seen = new List<CleanupPhase>();
        store.Changed += () => { lock (seen) seen.Add(store.Phase); };

        await store.DownloadAsync(CancellationToken.None);

        Assert.IsType<CleanupPhase.Ready>(store.Phase);
        Assert.Equal(Small, store.Active);
        Assert.True(store.IsReady);
        Assert.Null(store.StandIn);
        Assert.Equal(SmallBytes, File.ReadAllBytes(store.PathOf(Small)));
        Assert.False(File.Exists(Part(Small)));
        Assert.Equal(new string?[] { null }, server.Ranges);
        lock (seen)
        {
            Assert.IsType<CleanupPhase.Downloading>(seen[0]);
            Assert.Contains(seen, p => p is CleanupPhase.Downloading { Fraction: 1 });
        }
    }

    [Fact]
    public async Task ResumesAPartialDownloadWithARangeRequest()
    {
        File.WriteAllBytes(Part(Small), SmallBytes[..20_000]);
        var server = new FakeServer((Small, SmallBytes));
        using var store = Store(server);

        await store.DownloadAsync(CancellationToken.None);

        Assert.IsType<CleanupPhase.Ready>(store.Phase);
        Assert.Equal(new[] { "bytes=20000-" }, server.Ranges);
        Assert.Equal(SmallBytes, File.ReadAllBytes(store.PathOf(Small)));
    }

    [Fact]
    public async Task AFullSizePartIsVerifiedWithoutARequest()
    {
        File.WriteAllBytes(Part(Small), SmallBytes);
        var server = new FakeServer((Small, SmallBytes));
        using var store = Store(server);

        await store.DownloadAsync(CancellationToken.None);

        Assert.IsType<CleanupPhase.Ready>(store.Phase);
        Assert.Empty(server.Ranges);
    }

    [Fact]
    public async Task AServerThatIgnoresRangeStartsOver()
    {
        File.WriteAllBytes(Part(Small), new byte[20_000]);   // wrong bytes: must not be kept
        var server = new FakeServer((Small, SmallBytes)) { IgnoreRange = true };
        using var store = Store(server);

        await store.DownloadAsync(CancellationToken.None);

        Assert.IsType<CleanupPhase.Ready>(store.Phase);
        Assert.Equal(SmallBytes, File.ReadAllBytes(store.PathOf(Small)));
    }

    [Fact]
    public async Task RangeNotSatisfiableOnAShortPartRestartsFromZero()
    {
        File.WriteAllBytes(Part(Small), SmallBytes[..1000]);
        var server = new FakeServer((Small, SmallBytes))
        {
            Override = (req, _) => req.Headers.Range is not null
                ? new HttpResponseMessage(HttpStatusCode.RequestedRangeNotSatisfiable) : null,
        };
        using var store = Store(server);

        await store.DownloadAsync(CancellationToken.None);

        Assert.IsType<CleanupPhase.Ready>(store.Phase);
        Assert.Equal(new[] { "bytes=1000-", null }, server.Ranges);
    }

    [Fact]
    public async Task ACorruptedDownloadFailsAndKeepsNothing()
    {
        var wrong = (byte[])SmallBytes.Clone();
        wrong[^1] ^= 0xFF;
        using var store = Store(new FakeServer((Small, wrong)));

        await store.DownloadAsync(CancellationToken.None);

        var failed = Assert.IsType<CleanupPhase.Failed>(store.Phase);
        Assert.Contains("corrupted", failed.Reason);
        Assert.False(File.Exists(store.PathOf(Small)));
        Assert.False(File.Exists(Part(Small)));
        Assert.False(store.IsReady);
    }

    [Fact]
    public async Task HttpErrorsAndShortDisksFailWithAReason()
    {
        using var missing = Store(new FakeServer());   // 404
        await missing.DownloadAsync(CancellationToken.None);
        Assert.Contains("HTTP 404", Assert.IsType<CleanupPhase.Failed>(missing.Phase).Reason);

        using var full = Store(new FakeServer((Small, SmallBytes)), free: 1000);
        await full.DownloadAsync(CancellationToken.None);
        Assert.Contains("disk space", Assert.IsType<CleanupPhase.Failed>(full.Phase).Reason);
    }

    [Fact]
    public async Task CancelKeepsThePartAndTheNextDownloadResumes()
    {
        var server = new FakeServer((Small, SmallBytes)) { SlowBody = new StallingStream(SmallBytes[..10_000]) };
        using var store = Store(server);
        var started = new TaskCompletionSource();
        store.Changed += () => { if (store.Phase is CleanupPhase.Downloading { Fraction: > 0 }) started.TrySetResult(); };

        var download = store.DownloadAsync(CancellationToken.None);
        Assert.Same(download, store.DownloadAsync(CancellationToken.None));   // joins the running one
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        store.CancelDownload();
        await download.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.IsType<CleanupPhase.NotDownloaded>(store.Phase);
        Assert.Equal(10_000, new FileInfo(Part(Small)).Length);

        server.SlowBody = null;
        await store.DownloadAsync(CancellationToken.None);
        Assert.IsType<CleanupPhase.Ready>(store.Phase);
        Assert.Equal("bytes=10000-", server.Ranges[^1]);
        Assert.Equal(SmallBytes, File.ReadAllBytes(store.PathOf(Small)));
    }

    [Fact]
    public void ASmallerInstalledModelStandsInForTheChosenOne()
    {
        File.WriteAllBytes(Path.Combine(_dir, Small.File), SmallBytes);
        using var store = Store(new FakeServer(), choices: new[] { Big });

        Assert.Equal(Big, store.Model);
        Assert.IsType<CleanupPhase.NotDownloaded>(store.Phase);
        Assert.Equal(Small, store.Active);
        Assert.Equal(Small, store.StandIn);
        Assert.True(store.IsReady);

        // Never a model above the chosen one.
        File.WriteAllBytes(Path.Combine(_dir, Big.File), BigBytes);
        using var smallOnly = Store(new FakeServer(), choices: new[] { Small });
        Assert.Equal(Small, smallOnly.Active);
    }

    [Fact]
    public void RefreshChooseAndRemove()
    {
        using var store = Store(new FakeServer(), choices: new[] { Small, Big });
        int changes = 0;
        store.Changed += () => changes++;

        // Installed elsewhere (another copy, a manual download): picked up on refresh.
        File.WriteAllBytes(store.PathOf(Small), SmallBytes);
        store.Refresh();
        Assert.IsType<CleanupPhase.Ready>(store.Phase);
        Assert.Equal(Small, store.Active);

        Assert.True(store.Choose(Big));
        Assert.IsType<CleanupPhase.NotDownloaded>(store.Phase);
        Assert.Equal(Small, store.StandIn);
        Assert.False(store.Choose(Big));

        File.WriteAllBytes(Part(Big), BigBytes[..100]);
        store.Remove();
        Assert.IsType<CleanupPhase.NotDownloaded>(store.Phase);
        Assert.False(File.Exists(store.PathOf(Small)));   // the stand-in in use goes too
        Assert.False(File.Exists(Part(Big)));
        Assert.Null(store.Active);
        Assert.True(changes >= 3);
    }

    [Fact]
    public async Task AnInstalledModelNeedsNoDownload()
    {
        File.WriteAllBytes(Path.Combine(_dir, Small.File), SmallBytes);
        var server = new FakeServer((Small, SmallBytes));
        using var store = Store(server);
        Assert.IsType<CleanupPhase.Ready>(store.Phase);
        await store.DownloadAsync(CancellationToken.None);
        Assert.Empty(server.Ranges);

        // A wrong-size file is not installed.
        File.WriteAllBytes(store.PathOf(Small), SmallBytes[..10]);
        store.Refresh();
        Assert.IsType<CleanupPhase.NotDownloaded>(store.Phase);
        Assert.False(store.IsReady);
    }
}

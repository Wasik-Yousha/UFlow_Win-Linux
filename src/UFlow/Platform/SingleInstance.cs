using System.IO.Pipes;
using System.Threading;
using UFlow.Core;

namespace UFlow.Platform;

/// <summary>
/// Named-mutex single instance. A second launch passes its command to the
/// primary over a per-user pipe and exits: "show" for a plain relaunch,
/// "toggle" for `UFlow --toggle` — the hook-free way to dictate, bindable as
/// a desktop shortcut where global key grabs are impossible (Wayland).
///
/// A pipe rather than a named event because named events only exist on
/// Windows; .NET maps named pipes to Unix domain sockets on Linux.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    public const string ShowCommand = "show";
    public const string ToggleCommand = "toggle";

    private const string MutexName = @"Local\UFlow.Agent.SingleInstance";
    private static readonly string PipeName = $"UFlow.Agent.{Environment.UserName}";

    private readonly Mutex _mutex;
    private readonly bool _isPrimary;
    private readonly CancellationTokenSource _stop = new();

    private SingleInstance(Mutex mutex, bool isPrimary)
    {
        _mutex = mutex;
        _isPrimary = isPrimary;
    }

    /// <summary>Acquires the mutex; if another agent owns it, sends it <paramref name="command"/>.</summary>
    public static SingleInstance AcquireOrSignal(string command = ShowCommand)
    {
        var mutex = new Mutex(initiallyOwned: true, MutexName, out var createdNew);
        if (!createdNew)
        {
            try
            {
                using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out,
                    PipeOptions.CurrentUserOnly);
                // The primary may still be starting up; give it a moment.
                client.Connect(3000);
                using var writer = new StreamWriter(client);
                writer.WriteLine(command);
            }
            catch (Exception ex) { Log.Warn("instance", $"signal failed: {ex.GetType().Name}"); }
            Log.Info("instance", $"second launch detected; sent '{command}' to primary");
            return new SingleInstance(mutex, isPrimary: false);
        }
        Log.Info("instance", "primary acquired");
        return new SingleInstance(mutex, isPrimary: true);
    }

    public bool IsPrimary => _isPrimary;

    /// <summary>Serves second-launch commands (primary only). <paramref name="onCommand"/>
    /// runs on a background thread.</summary>
    public void WatchRequests(Action<string> onCommand)
    {
        if (!_isPrimary) return;
        // On Unix the pipe is a socket file that outlives a crashed primary
        // and would block the bind. We hold the mutex, so any file there is stale.
        if (!OperatingSystem.IsWindows())
            try { File.Delete(Path.Combine(Path.GetTempPath(), "CoreFxPipe_" + PipeName)); } catch { }
        _ = Task.Run(async () =>
        {
            while (!_stop.IsCancellationRequested)
            {
                try
                {
                    await using var server = new NamedPipeServerStream(PipeName, PipeDirection.In, 1,
                        PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    await server.WaitForConnectionAsync(_stop.Token);
                    using var reader = new StreamReader(server);
                    var command = (await reader.ReadLineAsync(_stop.Token))?.Trim();
                    Log.Info("instance", $"request from second launch: {command}");
                    try { onCommand(command ?? ShowCommand); } catch { }
                }
                catch (OperationCanceledException) { return; }
                catch (Exception ex)
                {
                    // A broken client must not end the listener for good.
                    Log.Warn("instance", $"request listener error: {ex.GetType().Name}");
                    await Task.Delay(500);
                }
            }
        });
    }

    public void Dispose()
    {
        _stop.Cancel();
        try
        {
            if (_isPrimary)
                _mutex.ReleaseMutex();
        }
        catch { }
        _mutex.Dispose();
    }
}

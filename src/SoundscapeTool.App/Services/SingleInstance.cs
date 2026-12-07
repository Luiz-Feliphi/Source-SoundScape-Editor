using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace SoundscapeTool.App.Services;

/// <summary>A forwarded launch: the second instance's arguments, as an array, and the folder they are relative to.</summary>
public sealed record ForwardedLaunch(string WorkingDirectory, string[] Args);

/// <summary>
/// One running editor per user session. A second launch (double-clicking another .ssp or soundscape while the editor is open)
/// sends its arguments to the running one over a named pipe as JSON — an array, never a joined command line — and exits.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    private readonly Mutex _mutex;
    private readonly string _pipeName;
    private readonly CancellationTokenSource _stop = new();

    private SingleInstance(Mutex mutex, string pipeName)
    {
        _mutex = mutex;
        _pipeName = pipeName;
    }

    /// <summary>Raised on a background thread for each launch forwarded by another instance.</summary>
    public event Action<ForwardedLaunch>? Received;

    /// <summary>
    /// Becomes the running instance, or forwards <paramref name="args"/> to the one already running and returns null.
    /// If the running instance does not answer (hung or closing), this instance starts on its own.
    /// </summary>
    public static SingleInstance? Acquire(string[] args, string id = "SoundscapeTool")
    {
        string key = $"{id}.{Environment.UserName}.{System.Diagnostics.Process.GetCurrentProcess().SessionId}";
        var mutex = new Mutex(initiallyOwned: true, $@"Local\{key}", out bool created);
        if (!created)
        {
            if (TrySend(key, new ForwardedLaunch(Environment.CurrentDirectory, args)))
            {
                mutex.Dispose();
                return null;
            }

            // shortcut: the running instance did not answer, so this one runs alone without a pipe server; fine until it is restarted.
            return new SingleInstance(mutex, key);
        }

        var instance = new SingleInstance(mutex, key);
        instance.Listen();
        return instance;
    }

    public static bool TrySend(string pipeName, ForwardedLaunch launch, int timeoutMs = 1500)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.Out);
            client.Connect(timeoutMs);
            byte[] json = JsonSerializer.SerializeToUtf8Bytes(launch);
            client.Write(BitConverter.GetBytes(json.Length));
            client.Write(json);
            client.Flush();
            return true;
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private void Listen() => _ = Task.Run(async () =>
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                await using var server = new NamedPipeServerStream(_pipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                await server.WaitForConnectionAsync(_stop.Token);
                if (await ReadAsync(server, _stop.Token) is { } launch)
                {
                    Received?.Invoke(launch);
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                // A broken or malformed message is dropped; the next launch connects again.
            }
        }
    });

    /// <summary>Length-prefixed JSON; anything over 1 MB or not a <see cref="ForwardedLaunch"/> is refused.</summary>
    public static async Task<ForwardedLaunch?> ReadAsync(Stream stream, CancellationToken token)
    {
        var header = new byte[4];
        await stream.ReadExactlyAsync(header, token);
        int length = BitConverter.ToInt32(header);
        if (length <= 0 || length > 1 << 20)
        {
            return null;
        }

        var body = new byte[length];
        await stream.ReadExactlyAsync(body, token);
        var launch = JsonSerializer.Deserialize<ForwardedLaunch>(Encoding.UTF8.GetString(body));
        return launch is { Args: not null, WorkingDirectory: not null } ? launch : null;
    }

    public void Dispose()
    {
        _stop.Cancel();
        try
        {
            _mutex.ReleaseMutex();
        }
        catch (ApplicationException)
        {
            // not owned (a fallback instance)
        }

        _mutex.Dispose();
    }
}

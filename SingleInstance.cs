using System.IO;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Qinglan;

public sealed record SingleInstanceMessage(string? Path);

public sealed class SingleInstanceHost : IDisposable
{
    private readonly Mutex? _mutex;
    private readonly CancellationTokenSource _cts = new();
    private Task? _serverTask;
    private bool _disposed;

    private SingleInstanceHost(Mutex? mutex) => _mutex = mutex;

    public static string PipeNameFor(string dataRoot)
    {
        string normalized = Path.GetFullPath(dataRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).ToUpperInvariant();
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)))[..16];
        return $"Qinglan.SingleInstance.{Environment.UserName}.{hash}";
    }

    public static SingleInstanceHost? TryAcquirePrimary(string pipeName)
    {
        var mutex = new Mutex(true, @"Local\" + pipeName + ".Mutex", out bool createdNew);
        if (createdNew) return new SingleInstanceHost(mutex);
        mutex.Dispose();
        return null;
    }

    public static bool TryForward(string pipeName, string? path, int timeoutMs = 600)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.Out);
            client.Connect(timeoutMs);
            byte[] payload = JsonSerializer.SerializeToUtf8Bytes(new SingleInstanceMessage(path));
            using var writer = new BinaryWriter(client, Encoding.UTF8, false);
            writer.Write(payload.Length);
            writer.Write(payload);
            writer.Flush();
            return true;
        }
        catch
        {
            return false;
        }
    }

    public void StartServer(string pipeName, Action<string?> onOpen)
    {
        if (_disposed || _serverTask != null) return;
        _serverTask = Task.Run(() => AcceptLoopAsync(pipeName, onOpen, _cts.Token));
    }

    private static async Task AcceptLoopAsync(string pipeName, Action<string?> onOpen, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                await using var server = new NamedPipeServerStream(pipeName, PipeDirection.In, 4, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                await server.WaitForConnectionAsync(token).ConfigureAwait(false);
                var lenBuf = new byte[4];
                await server.ReadExactlyAsync(lenBuf, token).ConfigureAwait(false);
                int len = BitConverter.ToInt32(lenBuf, 0);
                if (len is >= 2 and <= 65536)
                {
                    var jsonBuf = new byte[len];
                    await server.ReadExactlyAsync(jsonBuf, token).ConfigureAwait(false);
                    var msg = JsonSerializer.Deserialize<SingleInstanceMessage>(jsonBuf);
                    if (msg != null) onOpen(msg.Path);
                }
            }
            catch (OperationCanceledException) { break; }
            catch { await Task.Delay(50, token).ConfigureAwait(false); }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cts.Cancel();
        try { _mutex?.ReleaseMutex(); } catch { }
        _mutex?.Dispose();
        _cts.Dispose();
    }
}

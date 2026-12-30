using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using DropShelf.Core.Services;

namespace DropShelf.Platform.Windows;

/// <summary>
/// Single-instance per-user Named Pipe IPC bridge for CLI commands, Explorer context menu,
/// and dropshelf:// URI invocations.
/// </summary>
public sealed class IpcCommandBridge : IDisposable
{
    public const string PipeName = "DropPad_Windows_IPC_v1";

    private CancellationTokenSource? _cts;
    private Task? _listenTask;

    public event EventHandler<ShelfCommandRequest>? CommandReceived;

    public void StartServer()
    {
        if (_cts is not null)
        {
            return;
        }

        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _listenTask = Task.Run(() => ListenLoopAsync(token), token);
    }

    public static bool TrySendToRunningInstance(ShelfCommandRequest command, int timeoutMs = 1500)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out, PipeOptions.None);
            client.Connect(timeoutMs);

            var json = JsonSerializer.Serialize(command);
            var bytes = Encoding.UTF8.GetBytes(json);
            client.Write(bytes, 0, bytes.Length);
            client.Flush();
            return true;
        }
        catch
        {
            return false;
        }
    }

    private async Task ListenLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await using var server = new NamedPipeServerStream(
                    PipeName,
                    PipeDirection.In,
                    maxNumberOfServerInstances: 4,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

                await server.WaitForConnectionAsync(ct).ConfigureAwait(false);

                using var reader = new StreamReader(server, Encoding.UTF8);
                var json = await reader.ReadToEndAsync(ct).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(json))
                {
                    var command = JsonSerializer.Deserialize<ShelfCommandRequest>(json);
                    if (command is not null)
                    {
                        CommandReceived?.Invoke(this, command);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                await Task.Delay(100, ct).ConfigureAwait(false);
            }
        }
    }

    public void Dispose()
    {
        try
        {
            _cts?.Cancel();
            _cts?.Dispose();
        }
        catch
        {
        }

        _cts = null;
    }
}

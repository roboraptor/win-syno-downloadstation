using System.IO;
using System.IO.Pipes;
using System.Text;

namespace SynoDownloadStation.Services;

public sealed class SingleInstanceService : IDisposable
{
    private const string ShowCommand = "SHOW";

    private readonly string _mutexName;
    private readonly string _pipeName;
    private Mutex? _mutex;
    private CancellationTokenSource? _cts;
    private Task? _listenTask;
    private bool _disposed;

    public SingleInstanceService(string? customInstanceId = null)
    {
        string rawId = string.IsNullOrWhiteSpace(customInstanceId)
            ? $"SynoDownloadStation_{Environment.UserName}"
            : customInstanceId;

        string safeId = SanitizeId(rawId);
        _mutexName = $"Local\\{safeId}";
        _pipeName = $"{safeId}_pipe";
    }

    public bool TryStartPrimary(Action<string?> onSecondaryMessage)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(onSecondaryMessage);

        var mutex = new Mutex(initiallyOwned: true, name: _mutexName, out bool createdNew);
        if (!createdNew)
        {
            mutex.Dispose();
            return false;
        }

        _mutex = mutex;
        _cts = new CancellationTokenSource();
        _listenTask = Task.Run(() => ListenLoopAsync(onSecondaryMessage, _cts.Token));
        return true;
    }

    public bool NotifyPrimaryInstance(string? startupArg, int timeoutMs = 1500)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", _pipeName, PipeDirection.Out);
            client.Connect(timeoutMs);

            string payload = string.IsNullOrWhiteSpace(startupArg) ? ShowCommand : startupArg.Trim();
            using var writer = new StreamWriter(client, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            writer.WriteLine(payload);
            writer.Flush();
            return true;
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private async Task ListenLoopAsync(Action<string?> onSecondaryMessage, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var server = new NamedPipeServerStream(
                    _pipeName,
                    PipeDirection.In,
                    maxNumberOfServerInstances: 1,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous);

                await server.WaitForConnectionAsync(ct).ConfigureAwait(false);

                using var reader = new StreamReader(server, Encoding.UTF8);
                string? line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(line))
                {
                    string? arg = string.Equals(line, ShowCommand, StringComparison.Ordinal) ? null : line;
                    onSecondaryMessage(arg);
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (IOException)
            {
                // Client disconnected early; continue listening for the next invocation.
            }
            catch (ObjectDisposedException)
            {
                break;
            }
        }
    }

    private static string SanitizeId(string raw)
    {
        var sb = new StringBuilder(raw.Length);
        foreach (char c in raw)
        {
            sb.Append(char.IsLetterOrDigit(c) || c == '_' || c == '-' ? c : '_');
        }

        return sb.Length > 0 ? sb.ToString() : "SynoDownloadStation";
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_cts is not null)
        {
            _cts.Cancel();
            _cts.Dispose();
            _cts = null;
        }

        if (_mutex is not null)
        {
            try
            {
                _mutex.ReleaseMutex();
            }
            catch (ApplicationException)
            {
                // Ignore if released from a different thread than acquired.
            }

            _mutex.Dispose();
            _mutex = null;
        }
    }
}

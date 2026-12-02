using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PinyinIme.Linux.Services;

/// <summary>
/// Lightweight local Unix Domain Socket bridge allowing detached Linux tool windows
/// (Handwriting, Voice, Snippet Palette) to commit text and cursor-left steps directly
/// into the running <c>PinyinIme.Linux --ibus</c> engine host.
/// </summary>
public static class LinuxCommitBridge
{
    public static string SocketPath =>
        Path.Combine(Path.GetTempPath(), $"pinyinvg-commit-{Environment.UserName}.sock");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public static async Task<bool> TrySendCommitAsync(
        string text,
        int cursorLeftSteps = 0,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        var socketPath = SocketPath;
        if (!File.Exists(socketPath))
        {
            return false;
        }

        try
        {
            using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromMilliseconds(500));

            await socket.ConnectAsync(new UnixDomainSocketEndPoint(socketPath), timeoutCts.Token).ConfigureAwait(false);
            var payload = JsonSerializer.Serialize(new CommitPayload(text, Math.Max(0, cursorLeftSteps)), JsonOptions) + "\n";
            var bytes = Encoding.UTF8.GetBytes(payload);
            await socket.SendAsync(bytes, SocketFlags.None, timeoutCts.Token).ConfigureAwait(false);
            return true;
        }
        catch
        {
            return false;
        }
    }

    internal sealed record CommitPayload(
        [property: JsonPropertyName("text")] string Text,
        [property: JsonPropertyName("cursorLeftSteps")] int CursorLeftSteps);
}

public sealed class LinuxCommitBridgeServer : IAsyncDisposable
{
    private readonly string _socketPath;
    private readonly Action<string, int> _onCommit;
    private readonly CancellationTokenSource _cts = new();
    private Socket? _listener;
    private Task? _acceptLoopTask;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public LinuxCommitBridgeServer(Action<string, int> onCommit, string? socketPath = null)
    {
        _onCommit = onCommit ?? throw new ArgumentNullException(nameof(onCommit));
        _socketPath = string.IsNullOrWhiteSpace(socketPath) ? LinuxCommitBridge.SocketPath : socketPath;
    }

    public void Start()
    {
        TryDeleteSocketFile();

        _listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        _listener.Bind(new UnixDomainSocketEndPoint(_socketPath));
        _listener.Listen(8);

        _acceptLoopTask = Task.Run(() => AcceptLoopAsync(_cts.Token));
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        var listener = _listener;
        if (listener is null)
        {
            return;
        }

        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var client = await listener.AcceptAsync(ct).ConfigureAwait(false);
                await HandleClientAsync(client, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch
            {
                // Keep listener alive on transient client errors.
            }
        }
    }

    private async Task HandleClientAsync(Socket client, CancellationToken ct)
    {
        using var stream = new NetworkStream(client, ownsSocket: false);
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, bufferSize: 4096, leaveOpen: true);

        while (!ct.IsCancellationRequested)
        {
            var line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
            if (line is null)
            {
                break;
            }

            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            try
            {
                var payload = JsonSerializer.Deserialize<LinuxCommitBridge.CommitPayload>(line, JsonOptions);
                if (payload is not null && !string.IsNullOrEmpty(payload.Text))
                {
                    _onCommit(payload.Text, Math.Max(0, payload.CursorLeftSteps));
                }
            }
            catch
            {
                // Ignore malformed payloads.
            }
        }
    }

    private void TryDeleteSocketFile()
    {
        try
        {
            if (File.Exists(_socketPath))
            {
                File.Delete(_socketPath);
            }
        }
        catch
        {
            // Best-effort cleanup.
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _cts.CancelAsync().ConfigureAwait(false);
        try
        {
            _listener?.Dispose();
        }
        catch
        {
            // Ignore dispose errors.
        }

        if (_acceptLoopTask is not null)
        {
            try
            {
                await _acceptLoopTask.ConfigureAwait(false);
            }
            catch
            {
                // Ignore cancellation exceptions.
            }
        }

        TryDeleteSocketFile();
        _cts.Dispose();
    }
}

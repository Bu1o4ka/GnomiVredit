using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using DotAndGame.Shared;

namespace DotAndGame.Services;

public sealed class TcpGameClient : IDisposable
{
    private readonly TcpClient _socket = new();
    private readonly SemaphoreSlim _writeLock = new(1);
    private SslStream? _stream;
    private GameMessageReader? _reader;
    private StreamWriter? _writer;

    public async Task<GameMessage?> ConnectAsync(string host, int port, string name, string fingerprint)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await _socket.ConnectAsync(host, port, timeout.Token).ConfigureAwait(false);
        var stream = new SslStream(_socket.GetStream(), false, (_, certificate, _, _) =>
            string.Equals(certificate?.GetCertHashString(HashAlgorithmName.SHA256), fingerprint,
                StringComparison.OrdinalIgnoreCase));
        _stream = stream;
        await stream.AuthenticateAsClientAsync(
            new SslClientAuthenticationOptions { TargetHost = host }, timeout.Token).ConfigureAwait(false);
        _reader = new GameMessageReader(stream);
        _writer = new StreamWriter(stream) { AutoFlush = true };
        await SendAsync(new GameMessage { Type = GameMessageType.Join, Name = name }, timeout.Token)
            .ConfigureAwait(false);
        return await _reader.ReadAsync(timeout.Token).ConfigureAwait(false);
    }

    public Task<GameMessage?> ReadMessageAsync() =>
        (_reader ?? throw new InvalidOperationException("Сначала подключитесь к серверу.")).ReadAsync();

    public async Task SendMoveAsync(Move move)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await SendAsync(new GameMessage { Type = GameMessageType.Action, Move = move }, timeout.Token)
            .ConfigureAwait(false);
    }

    private async Task SendAsync(GameMessage message, CancellationToken cancellationToken)
    {
        StreamWriter writer = _writer ?? throw new InvalidOperationException("Сначала подключитесь к серверу.");
        string json = JsonSerializer.Serialize(message, GameJsonContext.Default.GameMessage);
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await writer.WriteLineAsync(json.AsMemory(), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public void Dispose()
    {
        _socket.Dispose();
        _stream?.Dispose();
    }
}

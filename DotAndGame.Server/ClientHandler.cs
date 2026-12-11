using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Threading.Channels;
using DotAndGame.Shared;

namespace DotAndGame.Server;

internal sealed class ClientHandler(TcpClient socket, X509Certificate2 certificate)
{
    private readonly Channel<GameMessage> _outgoing = Channel.CreateBounded<GameMessage>(
        new BoundedChannelOptions(256) { SingleReader = true });

    public async Task RunAsync(TcpGameServer server, CancellationToken shutdownToken)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(shutdownToken);
        using TcpClient connection = socket;
        CancellationToken cancellationToken = lifetime.Token;
        try
        {
            using var stream = new SslStream(connection.GetStream());
            using var handshake = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            handshake.CancelAfter(TimeSpan.FromSeconds(15));
            await stream.AuthenticateAsServerAsync(
                new SslServerAuthenticationOptions { ServerCertificate = certificate }, handshake.Token);
            using var reader = new GameMessageReader(stream);
            var writer = new StreamWriter(stream) { AutoFlush = true };
            GameMessage? request = await reader.ReadAsync(handshake.Token);
            if (request is null)
            {
                return;
            }

            string? name = request.Name?.Trim();
            if (request.Type != GameMessageType.Join || string.IsNullOrEmpty(name) || name.Length > 48 ||
                name.Any(char.IsControl))
            {
                await SendErrorAsync(writer, "Введите имя от 1 до 48 символов.", handshake.Token);
                return;
            }

            if (!server.TryJoin(this, name))
            {
                await SendErrorAsync(writer, "Партия уже началась или в комнате нет свободных мест.", handshake.Token);
                return;
            }

            Task receive = ReadActionsAsync(reader, server, cancellationToken);
            Task send = WriteEventsAsync(writer, cancellationToken);
            await Task.WhenAny(receive, send);
            await lifetime.CancelAsync();
            await Task.WhenAll(receive, send);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is IOException or SocketException or JsonException or OperationCanceledException
            or AuthenticationException)
        {
            Console.Error.WriteLine($"Подключение завершено. {ex.Message}");
        }
        finally
        {
            server.Leave(this);
        }
    }

    public void Enqueue(GameMessage message)
    {
        if (!_outgoing.Writer.TryWrite(message))
        {
            _outgoing.Writer.TryComplete(new IOException("Клиент не успевает принимать состояние игры."));
        }
    }

    private async Task ReadActionsAsync(GameMessageReader reader, TcpGameServer server, CancellationToken cancellationToken)
    {
        while (await reader.ReadAsync(cancellationToken) is { } message)
        {
            if (message.Type == GameMessageType.Action && message.Move is { } move)
                server.Play(this, move);
            else
                Enqueue(new GameMessage { Type = GameMessageType.Error, Error = "Ожидается игровое действие." });
        }
    }

    private async Task WriteEventsAsync(StreamWriter writer, CancellationToken cancellationToken)
    {
        await foreach (GameMessage message in _outgoing.Reader.ReadAllAsync(cancellationToken))
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            await WriteMessageAsync(writer, message, timeout.Token);
        }
    }

    private static Task SendErrorAsync(StreamWriter writer, string error, CancellationToken cancellationToken) =>
        WriteMessageAsync(writer, new GameMessage { Type = GameMessageType.Error, Error = error }, cancellationToken);

    private static Task WriteMessageAsync(StreamWriter writer, GameMessage message, CancellationToken cancellationToken)
    {
        string json = JsonSerializer.Serialize(message, GameJsonContext.Default.GameMessage);
        return writer.WriteLineAsync(json.AsMemory(), cancellationToken);
    }
}

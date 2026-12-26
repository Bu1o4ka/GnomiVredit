using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using DotAndGame.Shared;

namespace DotAndGame.Server;

internal sealed class TcpGameServer(IPAddress address, int port, X509Certificate2 certificate)
{
    private static readonly object Gate = new();
    private static readonly GameState State = GameState.Instance;
    private static readonly Dictionary<ClientHandler, Player> Connections = new();

    public async Task RunAsync(CancellationToken shutdownToken)
    {
        using var shutdown = CancellationTokenSource.CreateLinkedTokenSource(shutdownToken);
        CancellationToken cancellationToken = shutdown.Token;
        var listener = new TcpListener(address, port);
        var handlers = new HashSet<Task>();
        listener.Start();
        Console.WriteLine($"Игровой сервер слушает TCP-порт {port}.");

        try
        {
            while (true)
            {
                TcpClient socket = await listener.AcceptTcpClientAsync(cancellationToken);
                handlers.RemoveWhere(task => task.IsCompletedSuccessfully);
                handlers.Add(new ClientHandler(socket, certificate).RunAsync(this, cancellationToken));
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        finally
        {
            listener.Stop();
            await shutdown.CancelAsync();
            await Task.WhenAll(handlers);
        }
    }

    public string? Join(ClientHandler connection, string name)
    {
        lock (Gate)
        {
            if (State.TryAddPlayer(name, out string? error) is not { } player)
                return error;

            connection.Enqueue(new GameMessage
            {
                Type = GameMessageType.Welcome,
                PlayerId = player.Id,
                State = State.Snapshot(player.Id)
            });
            Connections.Add(connection, player);
            BroadcastState(connection);
            return null;
        }
    }

    public void Play(ClientHandler connection, Move move)
    {
        lock (Gate)
        {
            if (!Connections.TryGetValue(connection, out Player? player))
                return;

            if (State.Apply(player.Id, move, out GoalClue? clue) is { } error)
            {
                connection.Enqueue(new GameMessage { Type = GameMessageType.Error, Error = error });
                return;
            }
            if (clue is not null)
                connection.Enqueue(new GameMessage { Type = GameMessageType.GoalClue, Clue = clue });
            BroadcastState();
        }
    }

    public void Leave(ClientHandler connection)
    {
        lock (Gate)
        {
            if (Connections.Remove(connection, out Player? player))
            {
                bool ended = State.RemovePlayer(player.Id);
                BroadcastState();
                if (ended)
                {
                    foreach (ClientHandler remaining in Connections.Keys)
                        remaining.Enqueue(new GameMessage
                        {
                            Type = GameMessageType.Error,
                            Error = $"{player.Name} отключился. Текущая партия завершена."
                        });
                }
            }
        }
    }

    private static void BroadcastState(ClientHandler? except = null)
    {
        foreach ((ClientHandler connection, Player player) in Connections)
        {
            if (connection != except)
                connection.Enqueue(new GameMessage { Type = GameMessageType.State, State = State.Snapshot(player.Id) });
        }
    }
}

using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using DotAndGame.Shared;

namespace DotAndGame.Server;

internal sealed class TcpGameServer(int port, X509Certificate2 certificate)
{
    private readonly object _gate = new();
    private readonly GameState _state = new();
    private readonly Dictionary<ClientHandler, Player> _connections = new();

    public async Task RunAsync(CancellationToken shutdownToken)
    {
        using var shutdown = CancellationTokenSource.CreateLinkedTokenSource(shutdownToken);
        CancellationToken cancellationToken = shutdown.Token;
        var listener = new TcpListener(IPAddress.Any, port);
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

    public bool TryJoin(ClientHandler connection, string name)
    {
        lock (_gate)
        {
            if (_state.TryAddPlayer(name) is not { } player)
            {
                return false;
            }

            connection.Enqueue(new GameMessage
            {
                Type = GameMessageType.Welcome,
                PlayerId = player.Id,
                State = _state.Snapshot(player.Id)
            });
            _connections.Add(connection, player);
            BroadcastState(connection);
            return true;
        }
    }

    public void Play(ClientHandler connection, Move move)
    {
        lock (_gate)
        {
            if (!_connections.TryGetValue(connection, out Player? player))
                return;

            if (_state.Apply(player.Id, move, out GoalClue? clue) is { } error)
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
        lock (_gate)
        {
            if (_connections.Remove(connection, out Player? player))
            {
                bool ended = _state.RemovePlayer(player.Id);
                BroadcastState();
                if (ended)
                {
                    foreach (ClientHandler remaining in _connections.Keys)
                        remaining.Enqueue(new GameMessage
                        {
                            Type = GameMessageType.Error,
                            Error = $"{player.Name} отключился. Текущая партия завершена."
                        });
                }
            }
        }
    }

    private void BroadcastState(ClientHandler? except = null)
    {
        foreach ((ClientHandler connection, Player player) in _connections)
        {
            if (connection != except)
                connection.Enqueue(new GameMessage { Type = GameMessageType.State, State = _state.Snapshot(player.Id) });
        }
    }
}

using System.Net.Sockets;
using System.Security.Authentication;
using System.Text.Json;
using DotAndGame.Graphics;
using DotAndGame.Services;
using DotAndGame.Shared;
using Cell = DotAndGame.Shared.Cell;

namespace DotAndGame;

public partial class MainPage : ContentPage
{
    private readonly GameFieldDrawable _field = new();
    private readonly List<string> _clues = [];
    private TcpGameClient? _client;
    private GameSnapshot? _state;
    private string? _myId;
    private Card? _selectedCard;
    private Tool? _selectedTool;
    private bool _flipped;
    private bool _pending;

    public MainPage()
    {
        InitializeComponent();
        GameBoard.Drawable = _field;
        BoardFrame.SizeChanged += (_, _) =>
        {
            if (BoardFrame.Width > 0)
                GameBoard.HeightRequest = Math.Clamp(BoardFrame.Width * 0.58, 250, 560);
        };
        HostEntry.Text = DeviceInfo.Platform == DevicePlatform.Android ? "10.0.2.2" : "127.0.0.1";
        Unloaded += (_, _) => DisconnectButton_Clicked(this, EventArgs.Empty);
    }

    private async void ConnectButton_Clicked(object? sender, EventArgs e)
    {
        if (_client is not null)
            return;
        string name = NameEntry.Text?.Trim() ?? "";
        string host = HostEntry.Text?.Trim() ?? "";
        string fingerprint = (FingerprintEntry.Text ?? "").Replace(" ", "").Replace(":", "");
        if (name.Length == 0 || host.Length == 0 || fingerprint.Length != 64 || !fingerprint.All(Uri.IsHexDigit))
        {
            LoginStatus.Text = "Проверьте имя, адрес и отпечаток SHA-256.";
            return;
        }

        var client = new TcpGameClient();
        _client = client;
        ConnectButton.IsEnabled = false;
        LoginStatus.Text = "Подключение…";
        try
        {
            GameMessage? initial = await client.ConnectAsync(host, 8888, name, fingerprint);
            if (_client != client)
                return;
            if (initial?.Type != GameMessageType.Welcome || initial.PlayerId is not { } playerId ||
                initial.State is not { } state)
            {
                EndSession(client, initial?.Error ?? "Сервер не подтвердил вход.");
                return;
            }
            _myId = playerId;
            LoginLayout.IsVisible = false;
            GameLayout.IsVisible = DisconnectButton.IsVisible = true;
            ShowState(state);
            while (await client.ReadMessageAsync() is { } message && _client == client)
            {
                if (message.Type == GameMessageType.State && message.State is { } update)
                    ShowState(update);
                else if (message.Type == GameMessageType.Error)
                {
                    _pending = false;
                    ActionStatus.Text = message.Error;
                    UpdateControls();
                }
                else if (message.Type == GameMessageType.GoalClue && message.Clue is { } clue)
                {
                    string site = clue.Cell.Y < 0 ? "верхняя" : clue.Cell.Y > 0 ? "нижняя" : "средняя";
                    _clues.Add($"{site} цель — {(clue.IsGold ? "золото" : "камень")}");
                    ShowClues();
                }
            }
            EndSession(client, "Сервер закрыл соединение.");
        }
        catch (AuthenticationException)
        {
            EndSession(client, "Проверьте отпечаток TLS в консоли сервера.");
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or JsonException
            or OperationCanceledException or ArgumentException)
        {
            EndSession(client, GameLayout.IsVisible ? "Соединение прервано." : "Проверьте адрес и запуск сервера.");
        }
    }

    private bool CanPlay => !_pending && _state is { Phase: GamePhase.Playing } && _state.ActivePlayerId == _myId;

    private void ShowState(GameSnapshot state)
    {
        GameSnapshot? previous = _state;
        if (previous?.Round != state.Round)
        {
            _clues.Clear();
            ShowClues();
        }
        _state = state;
        _pending = false;
        _selectedCard = null;
        _selectedTool = null;
        _flipped = false;
        ActionStatus.Text = "";

        string? activeName = state.Players.FirstOrDefault(player => player.Id == state.ActivePlayerId)?.Name;
        PlayerView? host = state.Players.FirstOrDefault();
        MatchStatus.Text = state.Phase switch
        {
            GamePhase.Lobby => $"Игроки: {state.Players.Length}/{MatchLimits.MaxPlayers} · для старта нужно {MatchLimits.MinPlayers}",
            GamePhase.Playing => $"Раунд {state.Round}/3 · {(state.ActivePlayerId == _myId ? "ваш ход" : $"ходит {activeName}")} · колода {state.DeckCount}",
            GamePhase.Rewards => $"Раунд {state.Round}/3 · золото выбирает {activeName}",
            GamePhase.RoundOver => $"Раунд {state.Round}/3 завершён",
            _ => "Партия завершена"
        };
        string name = state.Players.FirstOrDefault(player => player.Id == _myId)?.Name ?? "";
        ProfileLabel.Text = state.YourRole is { } role
            ? $"{name} · {RoleName(role)} · золото {state.YourScore}" : name;
        Players.Children.Clear();
        foreach (PlayerView player in state.Players)
        {
            string broken = player.BrokenTools.Length == 0 ? "Инструменты целы"
                : $"Сломано: {string.Join(", ", player.BrokenTools.Select(ToolName))}";
            string details = state.Phase == GamePhase.Lobby
                ? player == host ? "\nВедущий" : ""
                : $"\nКарт: {player.CardCount} · {broken}";
            if (player.RevealedRole is { } revealed)
                details += $"\n{RoleName(revealed)}";
            if (player.Score is { } score)
                details += $" · золото {score}";
            Players.Children.Add(new Border
            {
                Padding = new Thickness(10, 7), Margin = new Thickness(0, 0, 8, 8),
                BackgroundColor = Color.FromArgb("#29312A"), Stroke = Color.FromArgb(player.Color), StrokeThickness = 2,
                Content = new Label { Text = player.Name + details, MaxLines = 3, LineBreakMode = LineBreakMode.TailTruncation,
                    FontAttributes = player.Id == state.ActivePlayerId ? FontAttributes.Bold : FontAttributes.None }
            });
        }
        PlayerPicker.ItemsSource = state.Players.Select(player => player.Name).ToArray();
        PlayerPicker.SelectedIndex = Array.FindIndex(state.Players, player => player.Id == _myId);
        BoardFrame.IsVisible = state.Board.Length > 0;
        _field.Board = state.Board;
        if (previous is not null && previous.Round == state.Round && state.Board.FirstOrDefault(tile =>
                tile.Kind == BoardKind.Tunnel && !previous.Board.Any(old => old.Cell == tile.Cell)) is { } placed)
        {
            GameBoard.AbortAnimation("TunnelAdded");
            _field.AnimatedCell = placed.Cell;
            _field.RevealProgress = 0.2f;
            new Animation(value =>
            {
                _field.RevealProgress = (float)value;
                GameBoard.Invalidate();
            }, 0.2, 1).Commit(GameBoard, "TunnelAdded", 16, 320, Easing.CubicOut);
        }
        UpdateControls();
        ShowResult(state, previous);
    }

    private void ShowResult(GameSnapshot state, GameSnapshot? previous)
    {
        ResultBanner.IsVisible = state.RoundWinner.HasValue;
        if (state.RoundWinner is not { } winner)
            return;
        if (state.Phase == GamePhase.Finished)
        {
            string names = string.Join(", ", state.Players.Where(player => state.Winners.Contains(player.Id))
                .Select(player => player.Name));
            ResultLabel.Text = state.Winners.Length == 1 ? $"Победитель партии: {names}" : $"Победители партии: {names}";
        }
        else
        {
            int saboteurs = state.Players.Count(player => player.RevealedRole == Role.Saboteur);
            ResultLabel.Text = winner == Role.Miner ? "Золото найдено! Победили золотоискатели." : saboteurs switch
            {
                0 => "Золото осталось в шахте. Вредителей в этом раунде не было.",
                1 => "Золото осталось в шахте. Победил вредитель.",
                _ => "Золото осталось в шахте. Победили вредители."
            };
        }
        if (previous?.RoundWinner is null || state.Phase == GamePhase.Finished && previous.Phase != GamePhase.Finished)
        {
            ResultBanner.AbortAnimation("ResultReveal");
            ResultBanner.Opacity = 0;
            ResultBanner.Scale = 0.92;
            new Animation(value =>
            {
                ResultBanner.Opacity = value;
                ResultBanner.Scale = 0.92 + value * 0.08;
            }).Commit(ResultBanner, "ResultReveal", 16, 500, Easing.CubicOut);
        }
    }

    private void UpdateControls()
    {
        if (_state is not { } state)
            return;
        TurnControls.IsVisible = state.Phase == GamePhase.Playing;
        Hand.Children.Clear();
        foreach (Card card in state.Hand)
        {
            Button button = Choice(CardName(card), _selectedCard == card);
            button.IsEnabled = CanPlay;
            button.Clicked += (_, _) =>
            {
                _selectedCard = card;
                _selectedTool = card.Tools.Length == 1 ? card.Tools[0] : null;
                _flipped = false;
                UpdateControls();
            };
            Hand.Children.Add(button);
        }
        SelectionLabel.Text = _selectedCard is { } selected ? $"Выбрано: {CardName(selected)}" : "";
        BoardHelp.Text = _selectedCard?.Kind switch
        {
            CardKind.Tunnel => "Выберите свободную клетку возле тоннеля.",
            CardKind.Map => "Коснитесь ? чтобы посмотреть цель тайно.",
            CardKind.Collapse => "Выберите тоннель, который хотите обрушить.",
            _ => BoardFrame.IsVisible ? "В — вход, ? — закрытая цель, ◆ — золото." : ""
        };
        RotateButton.IsVisible = _selectedCard?.Kind == CardKind.Tunnel;
        RotateButton.IsEnabled = CanPlay;
        PlayerPicker.IsVisible = ToolButton.IsVisible = _selectedCard?.Kind is CardKind.Break or CardKind.Repair;
        PlayerPicker.IsEnabled = CanPlay;
        ToolButton.IsEnabled = CanPlay && _selectedTool.HasValue;
        Tools.Children.Clear();
        if (_selectedCard is { Tools.Length: > 1 } choosing)
        {
            foreach (Tool tool in choosing.Tools)
            {
                Button button = Choice(ToolName(tool), _selectedTool == tool);
                button.IsEnabled = CanPlay;
                button.Clicked += (_, _) => { _selectedTool = tool; UpdateControls(); };
                Tools.Children.Add(button);
            }
        }
        PassButton.IsEnabled = CanPlay && (_selectedCard is not null || state.Hand.Length == 0);
        PassButton.Text = state.Hand.Length == 0 ? "Пропустить" : "Сбросить и пропустить";
        _field.Preview = _selectedCard?.Kind == CardKind.Tunnel ? _selectedCard.Exits : null;
        _field.FlippedPreview = _flipped;
        _field.DeadEndPreview = _selectedCard?.DeadEnd ?? false;
        GameBoard.Invalidate();

        Rewards.Children.Clear();
        if (state.Offer is { } offer)
        {
            for (int i = 0; i < offer.Values.Length; i++)
            {
                int index = i;
                Button button = Choice($"Взять золото: {offer.Values[i]}", false);
                button.IsEnabled = !_pending;
                button.Clicked += async (_, _) => await SendAsync(new Move(MoveKind.TakeGold, RewardIndex: index));
                Rewards.Children.Add(button);
            }
        }
        StartButton.IsVisible = state.Phase == GamePhase.Lobby && state.Players.FirstOrDefault()?.Id == _myId;
        StartButton.IsEnabled = !_pending && state.Players.Length >= MatchLimits.MinPlayers;
        NextButton.IsVisible = state.Phase == GamePhase.RoundOver;
        NextButton.IsEnabled = !_pending;
    }

    private static Button Choice(string text, bool selected) => new()
    {
        Text = text, Margin = new Thickness(0, 0, 8, 8),
        BackgroundColor = Color.FromArgb(selected ? "#F2CB81" : "#394438"),
        TextColor = Color.FromArgb(selected ? "#211B11" : "#ECE9D9")
    };

    private async void BoardTapped(object? sender, TouchEventArgs e)
    {
        if (CanPlay && _selectedCard is { Kind: CardKind.Tunnel or CardKind.Collapse or CardKind.Map } card &&
            e.Touches.Length > 0 && _field.TryGetCell(e.Touches[0], out Cell cell))
            await SendAsync(new Move(MoveKind.Play, card.Id, cell, _flipped));
    }

    private void RotateClicked(object? sender, EventArgs e) { _flipped = !_flipped; UpdateControls(); }

    private async void ToolClicked(object? sender, EventArgs e)
    {
        if (CanPlay && _state is { } state && _selectedCard is { } card && PlayerPicker.SelectedIndex >= 0)
            await SendAsync(new Move(MoveKind.Play, card.Id,
                TargetPlayerId: state.Players[PlayerPicker.SelectedIndex].Id, Tool: _selectedTool));
    }

    private async void PassClicked(object? sender, EventArgs e) =>
        await SendAsync(new Move(MoveKind.Discard, _selectedCard?.Id));

    private async void StartClicked(object? sender, EventArgs e) => await SendAsync(new Move(MoveKind.StartMatch));

    private async void NextClicked(object? sender, EventArgs e) => await SendAsync(new Move(MoveKind.NextRound));

    private async Task SendAsync(Move move)
    {
        if (_client is not { } client || _pending)
            return;
        _pending = true;
        ActionStatus.Text = "";
        UpdateControls();
        try
        {
            await client.SendMoveAsync(move);
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or OperationCanceledException)
        {
            EndSession(client, "Не удалось отправить ход.");
        }
    }

    private void DisconnectButton_Clicked(object? sender, EventArgs e)
    {
        if (_client is { } client)
            EndSession(client, "Вы вышли из игры.");
    }

    private void EndSession(TcpGameClient client, string status)
    {
        if (_client != client)
            return;
        _client = null;
        _state = null;
        _myId = null;
        _pending = false;
        _clues.Clear();
        ShowClues();
        client.Dispose();
        GameLayout.IsVisible = DisconnectButton.IsVisible = false;
        LoginLayout.IsVisible = ConnectButton.IsEnabled = true;
        LoginStatus.Text = status;
    }

    private void ShowClues() => ClueLabel.Text = _clues.Count == 0 ? "" : $"Только вам: {string.Join("; ", _clues)}";

    private static string RoleName(Role role) => role == Role.Miner ? "Золотоискатель" : "Вредитель";

    private static string ToolName(Tool tool) => tool switch
    {
        Tool.Lamp => "лампа", Tool.Cart => "вагонетка", _ => "кирка"
    };

    private static string CardName(Card card) => card.Kind switch
    {
        CardKind.Tunnel => $"{(card.DeadEnd ? "Тупик" : "Тоннель")} {string.Concat(
            Tunnels.Directions.Where(direction => card.Exits.HasFlag(direction))
                .Select(direction => direction switch { Exits.North => "↑", Exits.East => "→", Exits.South => "↓", _ => "←" }))}",
        CardKind.Break => $"Сломать: {ToolName(card.Tools[0])}",
        CardKind.Repair => $"Чинить: {string.Join(" или ", card.Tools.Select(ToolName))}",
        CardKind.Collapse => "Обвал",
        _ => "Смотреть цель"
    };
}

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
        BoardFrame.SizeChanged += (_, _) =>
        {
            if (BoardFrame.Width > 0)
                GameBoard.HeightRequest = Math.Clamp(BoardFrame.Width * 0.58, 250, 560);
        };
        HostEntry.Text = DeviceInfo.Platform == DevicePlatform.Android ? "10.0.2.2" : "localhost";
        Unloaded += (_, _) => DisconnectButton_Clicked(this, EventArgs.Empty);
    }

    private async void ConnectButton_Clicked(object? sender, EventArgs e)
    {
        if (_client is not null)
            return;
        string name = NameEntry.Text?.Trim() ?? "";
        string host = HostEntry.Text?.Trim() ?? "";
        if (name.Length == 0 || host.Length == 0)
        {
            LoginStatus.Text = "Введите имя и адрес сервера.";
            return;
        }

        var client = new TcpGameClient();
        _client = client;
        ConnectButton.IsEnabled = false;
        LoginStatus.Text = "Подключение…";
        try
        {
            GameMessage? initial = await client.ConnectAsync(host, 8888, name);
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
            EndSession(client, "Не удалось проверить сертификат сервера. Проверьте адрес и доверие к сертификату.");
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
            GamePhase.Playing => $"Раунд {state.Round}/3 · {(state.ActivePlayerId == _myId ? "ваш ход" : $"ходит {activeName}")}",
            GamePhase.Rewards => $"Раунд {state.Round}/3 · золото выбирает {activeName}",
            GamePhase.RoundOver => $"Раунд {state.Round}/3 завершён",
            _ => "Партия завершена"
        };
        string name = state.Players.FirstOrDefault(player => player.Id == _myId)?.Name ?? "";
        ProfileLabel.Text = state.YourRole is { } role
            ? $"{name} · {RoleName(role)} · золото {state.YourScore}" : name;
        RoleCard.IsVisible = state.YourRole.HasValue;
        RoleCard.Source = state.YourRoleArtwork is { } roleArtwork ? roleArtwork + ".jpg" : "back_role.jpg";
        DeckStatus.IsVisible = state.Phase == GamePhase.Playing;
        DeckCountLabel.Text = $"Колода: {state.DeckCount}";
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
            var playerCard = new HorizontalStackLayout { Spacing = 8 };
            if (state.Phase != GamePhase.Lobby)
            {
                playerCard.Children.Add(new Image
                {
                    WidthRequest = 28, HeightRequest = 40,
                    Source = (player.RevealedRoleArtwork ?? "back_role") + ".jpg"
                });
            }
            playerCard.Children.Add(new Label
            {
                Text = player.Name + details, MaxLines = 3, LineBreakMode = LineBreakMode.TailTruncation,
                FontAttributes = player.Id == state.ActivePlayerId ? FontAttributes.Bold : FontAttributes.None,
                VerticalOptions = LayoutOptions.Center
            });
            Players.Children.Add(new Border
            {
                Padding = new Thickness(10, 7), Margin = new Thickness(0, 0, 8, 8),
                BackgroundColor = Color.FromArgb("#29312A"), Stroke = Color.FromArgb(player.Color), StrokeThickness = 2,
                Content = playerCard
            });
        }
        PlayerPicker.ItemsSource = state.Players.Select(player => player.Name).ToArray();
        PlayerPicker.SelectedIndex = Array.FindIndex(state.Players, player => player.Id == _myId);
        BoardFrame.IsVisible = state.Board.Length > 0;
        Cell? addedCell = previous is not null && previous.Round == state.Round
            ? state.Board.FirstOrDefault(tile => tile.Kind == BoardKind.Tunnel &&
                !previous.Board.Any(old => old.Cell == tile.Cell))?.Cell
            : null;
        GameBoard.Show(state.Board, addedCell);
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
            bool isSelected = _selectedCard == card;
            Hand.Children.Add(CardChoice(card.Artwork, CardName(card), CanPlay, isSelected, isSelected && _flipped, (_, _) =>
            {
                _selectedCard = card;
                _selectedTool = card.Tools.Length == 1 ? card.Tools[0] : null;
                _flipped = false;
                UpdateControls();
            }));
        }
        SelectionLabel.Text = _selectedCard is { } selected ? $"Выбрано: {CardName(selected)}" : "";
        BoardHelp.Text = _selectedCard?.Kind switch
        {
            CardKind.Tunnel => "Выберите свободную клетку возле тоннеля.",
            CardKind.Map => "Коснитесь закрытой цели, чтобы посмотреть её тайно.",
            CardKind.Collapse => "Выберите тоннель, который хотите обрушить.",
            _ => ""
        };
        RotateButton.IsVisible = _selectedCard?.Kind == CardKind.Tunnel;
        RotateButton.IsEnabled = CanPlay;
        string? preview = _selectedCard is { Kind: CardKind.Tunnel } ? _selectedCard.Artwork : null;
        BoardPreview.IsVisible = preview is not null;
        if (preview is not null)
        {
            BoardPreview.Source = preview + ".jpg";
            BoardPreview.Rotation = _flipped ? 180 : 0;
        }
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

        Rewards.Children.Clear();
        if (state.Offer is { } offer)
        {
            for (int i = 0; i < offer.Values.Length; i++)
            {
                int index = i;
                int value = offer.Values[i];
                Rewards.Children.Add(CardChoice($"gold_{value}", $"Взять золото: {value}", !_pending, false, false,
                    async (_, _) => await SendAsync(new Move(MoveKind.TakeGold, RewardIndex: index))));
            }
        }
        bool isHost = state.Players.FirstOrDefault()?.Id == _myId;
        StartButton.IsVisible = state.Phase == GamePhase.Lobby && isHost;
        StartButton.IsEnabled = !_pending && state.Players.Length >= MatchLimits.MinPlayers;
        NextButton.IsVisible = state.Phase == GamePhase.RoundOver && isHost;
        NextButton.IsEnabled = !_pending;
    }

    private static Button Choice(string text, bool selected) => new()
    {
        Text = text, Margin = new Thickness(0, 0, 8, 8),
        BackgroundColor = Color.FromArgb(selected ? "#F2CB81" : "#394438"),
        TextColor = Color.FromArgb(selected ? "#211B11" : "#ECE9D9")
    };

    private static View CardChoice(string? artwork, string text, bool enabled, bool selected, bool flipped,
        EventHandler clicked)
    {
        if (artwork is null)
        {
            Button fallback = Choice(text, selected);
            fallback.IsEnabled = enabled;
            fallback.Clicked += clicked;
            return fallback;
        }

        const double height = 116;
        var button = new ImageButton
        {
            Source = artwork + ".jpg", Aspect = Aspect.AspectFit, Padding = 0,
            BackgroundColor = Colors.Transparent, Rotation = flipped ? 180 : 0,
            WidthRequest = height * GameField.CardAspect, HeightRequest = height,
            IsEnabled = enabled
        };
        SemanticProperties.SetDescription(button, text);
        ToolTipProperties.SetText(button, text);
        button.Clicked += clicked;
        return new Border
        {
            Content = button, Padding = 2, Margin = new Thickness(0, 0, 8, 8),
            Stroke = selected ? Color.FromArgb("#F2CB81") : Colors.Transparent, StrokeThickness = 2
        };
    }

    private async void BoardTapped(object? sender, TappedEventArgs e)
    {
        if (CanPlay && _selectedCard is { Kind: CardKind.Tunnel or CardKind.Collapse or CardKind.Map } card &&
            e.GetPosition(GameBoard) is { } point && GameBoard.TryGetCell(point, out Cell cell))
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

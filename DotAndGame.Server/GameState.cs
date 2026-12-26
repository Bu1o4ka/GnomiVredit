using DotAndGame.Shared;

namespace DotAndGame.Server;

public sealed class GameState
{
    private static readonly string[] Colors =
        ["#9B471D", "#285D88", "#367054", "#724880", "#B44457", "#9E761E", "#258180", "#5E6B2C", "#686F8E", "#936754"];
    private static readonly Cell[] Goals = [new(8, -2), new(8, 0), new(8, 2)];
    private readonly List<Seat> _players = [];
    private readonly Dictionary<Cell, BoardTile> _board = [];
    private readonly Stack<Card> _deck = [];
    private readonly List<int> _gold = [];
    private readonly List<int> _offer = [];
    private readonly Random _random;
    private GamePhase _phase;
    private int _round;
    private int _active;
    private int _nextStarter;
    private int _passes;
    private int _lastPlayed;
    private Cell _goldCell;
    private Role? _roundWinner;

    public static GameState Instance { get; } = new(Random.Shared);

    internal GameState(Random random) => _random = random;

    public Player? TryAddPlayer(string name) => TryAddPlayer(name, out _);

    internal Player? TryAddPlayer(string name, out string? error)
    {
        name = name.Trim();
        if (_players.Any(seat => string.Equals(seat.Player.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            error = "Этот никнейм уже занят. Введите другой.";
            return null;
        }
        if (_phase != GamePhase.Lobby || _players.Count == MatchLimits.MaxPlayers)
        {
            error = "Партия уже началась или в комнате нет свободных мест.";
            return null;
        }

        string color = Colors.First(color => _players.All(seat => seat.Player.Color != color));
        var player = new Player(Guid.NewGuid().ToString("N"), name, color);
        _players.Add(new Seat(player));
        error = null;
        return player;
    }

    public bool RemovePlayer(string id)
    {
        if (_players.RemoveAll(seat => seat.Player.Id == id) == 0)
            return false;

        bool endedMatch = _phase != GamePhase.Lobby;
        _phase = GamePhase.Lobby;
        _round = 0;
        _roundWinner = null;
        _board.Clear();
        _deck.Clear();
        _gold.Clear();
        _offer.Clear();
        foreach (Seat seat in _players)
        {
            seat.Hand.Clear();
            seat.Broken.Clear();
            seat.Score = 0;
            seat.Role = Role.Miner;
        }
        return endedMatch;
    }

    public GameSnapshot Snapshot(string id)
    {
        Seat own = _players.Single(seat => seat.Player.Id == id);
        bool revealRoles = _phase is GamePhase.Rewards or GamePhase.RoundOver or GamePhase.Finished;
        int maxScore = _players.Max(seat => seat.Score);
        return new GameSnapshot(_phase, _round,
            _phase is GamePhase.Playing or GamePhase.Rewards ? _players[_active].Player.Id : null,
            _deck.Count,
            _players.Select(seat => new PlayerView(seat.Player.Id, seat.Player.Name, seat.Player.Color,
                seat.Hand.Count, [.. seat.Broken], revealRoles ? seat.Role : null,
                _phase == GamePhase.Finished ? seat.Score : null, revealRoles ? seat.RoleArtwork : null)).ToArray(),
            [.. _board.Values], _phase == GamePhase.Lobby ? null : own.Role, [.. own.Hand],
            own.Score, _phase == GamePhase.Rewards && own == _players[_active] ? new GoldOffer([.. _offer]) : null,
            _roundWinner, _phase == GamePhase.Finished
                ? _players.Where(seat => seat.Score == maxScore).Select(seat => seat.Player.Id).ToArray()
                : [], _phase == GamePhase.Lobby ? null : own.RoleArtwork);
    }

    public string? Apply(string id, Move move, out GoalClue? clue)
    {
        clue = null;
        if (!_players.Any(seat => seat.Player.Id == id))
            return "Игрок не подключён.";
        if (move.Kind == MoveKind.StartMatch && _phase == GamePhase.Lobby)
            return StartMatch(id);
        if (move.Kind == MoveKind.NextRound && _phase == GamePhase.RoundOver)
        {
            if (_players[0].Player.Id != id)
                return "Следующий раунд может начать только ведущий.";
            StartRound(_nextStarter);
            return null;
        }
        if (_phase is not (GamePhase.Playing or GamePhase.Rewards))
            return "Сейчас нельзя сделать ход.";

        Seat player = _players[_active];
        if (player.Player.Id != id)
            return "Сейчас ход другого игрока.";
        if (_phase == GamePhase.Rewards)
            return TakeGold(move);
        if (move.Kind is not (MoveKind.Play or MoveKind.Discard))
            return "Выберите карту или пропустите ход.";

        Card? card = player.Hand.Find(card => card.Id == move.CardId);
        if (card is null && (move.Kind == MoveKind.Play || move.CardId.HasValue || player.Hand.Count > 0))
            return "Выберите карту из своей руки.";

        bool foundGold = false;
        if (move.Kind == MoveKind.Play)
        {
            string? error = PlayCard(player, card!, move, out clue, out foundGold);
            if (error is not null)
                return error;
        }
        if (card is not null)
        {
            player.Hand.Remove(card);
            _lastPlayed = _active;
        }

        // Discards made while the draw pile still has cards do not count towards the end of a round.
        _passes = move.Kind == MoveKind.Discard && _deck.Count == 0 ? _passes + 1 : 0;
        if (foundGold)
        {
            EndRound(Role.Miner);
        }
        else if (_passes == _players.Count || (_deck.Count == 0 && _players.All(seat => seat.Hand.Count == 0)))
        {
            EndRound(Role.Saboteur);
        }
        else
        {
            if (_deck.TryPop(out Card? drawn))
                player.Hand.Add(drawn);
            _active = (_active + 1) % _players.Count;
        }
        return null;
    }

    private string? PlayCard(Seat player, Card card, Move move, out GoalClue? clue, out bool foundGold)
    {
        clue = null;
        foundGold = false;
        switch (card.Kind)
        {
            case CardKind.Tunnel:
                if (player.Broken.Count > 0)
                    return "Сначала почините все инструменты.";
                if (move.Cell is not { } site || site.X is < -40 or > 48 || site.Y is < -42 or > 42 ||
                    _board.ContainsKey(site))
                    return "Выберите свободную клетку рядом с тоннелем.";
                Exits exits = move.Flipped ? Tunnels.Flip(card.Exits) : card.Exits;
                HashSet<Cell> reachable = Reachable();
                if (!MatchesNeighbors(site, exits) ||
                    !Tunnels.Directions.Any(direction => exits.HasFlag(direction) &&
                        reachable.Contains(site.Step(direction)) &&
                        _board[site.Step(direction)].Exits.HasFlag(Tunnels.Flip(direction))))
                    return "Стыки должны совпадать, а новый тоннель должен соединяться со входом.";

                _board.Add(site, new BoardTile(site, BoardKind.Tunnel, exits, card.DeadEnd, card.Artwork, move.Flipped));
                foundGold = RevealGoals();
                return null;

            case CardKind.Collapse:
                if (move.Cell is not { } target || !_board.TryGetValue(target, out BoardTile? tile) ||
                    tile.Kind != BoardKind.Tunnel)
                    return "Обвалом можно убрать только карту тоннеля.";
                _board.Remove(target);
                return null;

            case CardKind.Map:
                if (move.Cell is not { } goal || !_board.TryGetValue(goal, out BoardTile? hidden) ||
                    hidden.Kind != BoardKind.HiddenGoal)
                    return "Выберите закрытую цель.";
                clue = new GoalClue(goal, goal == _goldCell);
                return null;

            case CardKind.Break:
            case CardKind.Repair:
                Seat? selected = _players.Find(seat => seat.Player.Id == move.TargetPlayerId);
                if (selected is null || move.Tool is not { } tool || !card.Tools.Contains(tool))
                    return "Выберите игрока и инструмент, обозначенный на карте.";
                bool changed = card.Kind == CardKind.Break ? selected.Broken.Add(tool) : selected.Broken.Remove(tool);
                return changed ? null : card.Kind == CardKind.Break
                    ? "У этого игрока уже сломан такой инструмент."
                    : "У этого игрока такой инструмент исправен.";
            default:
                return "Неизвестная карта.";
        }
    }

    private bool MatchesNeighbors(Cell cell, Exits exits)
    {
        return Tunnels.Directions.All(direction =>
            !_board.TryGetValue(cell.Step(direction), out BoardTile? neighbor) ||
            neighbor.Kind == BoardKind.HiddenGoal ||
            exits.HasFlag(direction) == neighbor.Exits.HasFlag(Tunnels.Flip(direction)));
    }

    private HashSet<Cell> Reachable()
    {
        var visited = new HashSet<Cell> { new(0, 0) };
        var queue = new Queue<Cell>(visited);
        while (queue.TryDequeue(out Cell cell))
        {
            foreach (Exits direction in Tunnels.Directions)
            {
                Cell next = cell.Step(direction);
                if (_board[cell].Exits.HasFlag(direction) && _board.TryGetValue(next, out BoardTile? tile) &&
                    !tile.DeadEnd && tile.Exits.HasFlag(Tunnels.Flip(direction)) && visited.Add(next))
                    queue.Enqueue(next);
            }
        }
        return visited;
    }

    private bool RevealGoals()
    {
        bool foundGold = false;
        bool revealed;
        do
        {
            revealed = false;
            HashSet<Cell> reachable = Reachable();
            foreach (Cell goal in Goals)
            {
                if (_board[goal].Kind != BoardKind.HiddenGoal)
                    continue;
                Exits incoming = Exits.None;
                foreach (Exits direction in Tunnels.Directions)
                {
                    Cell neighbor = goal.Step(direction);
                    if (reachable.Contains(neighbor) && _board[neighbor].Exits.HasFlag(Tunnels.Flip(direction)))
                        incoming |= direction;
                }
                if (incoming == Exits.None)
                    continue;

                bool gold = goal == _goldCell;
                bool westRock = goal == Goals.First(cell => cell != _goldCell);
                string artwork = gold ? "goal_gold" : westRock ? "goal_rock_west" : "goal_rock_east";
                Exits shape = gold ? Exits.All : Exits.South | (westRock ? Exits.West : Exits.East);
                Exits flipped = Tunnels.Flip(shape);
                bool rotate = flipped != shape &&
                    (!MatchesNeighbors(goal, shape) || (shape & incoming) == 0) &&
                    ((MatchesNeighbors(goal, flipped) && (flipped & incoming) != 0) || (shape & incoming) == 0);
                _board[goal] = new BoardTile(goal, gold ? BoardKind.Gold : BoardKind.Rock,
                    rotate ? flipped : shape, Artwork: artwork, Flipped: rotate);
                foundGold |= gold;
                revealed = true;
            }
        } while (revealed);
        return foundGold;
    }

    private void EndRound(Role winner)
    {
        _roundWinner = winner;
        _nextStarter = (_lastPlayed + 1) % _players.Count;
        if (winner == Role.Miner)
        {
            int rewardCount = Math.Min(_players.Count, 9);
            _offer.AddRange(_gold.GetRange(0, rewardCount));
            _gold.RemoveRange(0, rewardCount);
            _phase = GamePhase.Rewards;
            if (_players[_active].Role != Role.Miner)
                PreviousMiner();
        }
        else
        {
            Seat[] saboteurs = _players.Where(seat => seat.Role == Role.Saboteur).ToArray();
            int reward = saboteurs.Length switch { 1 => 4, 2 or 3 => 3, _ => 2 };
            foreach (Seat saboteur in saboteurs)
                saboteur.Score += reward;
            FinishRound();
        }
    }

    private string? TakeGold(Move move)
    {
        if (move.Kind != MoveKind.TakeGold || move.RewardIndex is not { } index ||
            index < 0 || index >= _offer.Count)
            return "Выберите одну карту золота из предложенных.";

        _players[_active].Score += _offer[index];
        _offer.RemoveAt(index);
        if (_offer.Count == 0)
            FinishRound();
        else
            PreviousMiner();
        return null;
    }

    private void PreviousMiner()
    {
        do
        {
            _active = (_active + _players.Count - 1) % _players.Count;
        } while (_players[_active].Role != Role.Miner);
    }

    private void FinishRound() => _phase = _round == 3 ? GamePhase.Finished : GamePhase.RoundOver;

    private string? StartMatch(string id)
    {
        if (_players[0].Player.Id != id)
            return "Партию может начать только ведущий.";
        if (_players.Count < MatchLimits.MinPlayers)
            return $"Для нач    ала партии нужно минимум {MatchLimits.MinPlayers} игрока.";

        int[] nuggets = [.. Enumerable.Repeat(1, 16), .. Enumerable.Repeat(2, 8), .. Enumerable.Repeat(3, 4)];
        _random.Shuffle(nuggets);
        _gold.AddRange(nuggets);
        StartRound(starter: 0);
        return null;
    }

    private void StartRound(int starter)
    {
        _round++;
        _phase = GamePhase.Playing;
        _roundWinner = null;
        _active = _lastPlayed = starter;
        _passes = 0;
        _board.Clear();
        _board.Add(new Cell(0, 0), new BoardTile(new Cell(0, 0), BoardKind.Entrance, Exits.All));
        foreach (Cell goal in Goals)
            _board.Add(goal, new BoardTile(goal, BoardKind.HiddenGoal, Exits.None));
        _goldCell = Goals[_random.Next(Goals.Length)];

        // The extra role stays undealt, so the actual number of saboteurs can be one lower.
        int playerCount = _players.Count;
        int saboteurCount = playerCount switch { <= 4 => 1, <= 6 => 2, <= 9 => 3, _ => 4 };
        int[] roleSlots = Enumerable.Range(0, playerCount + 1).ToArray();
        for (int i = 0; i < saboteurCount; i++)
        {
            int slot = _random.Next(i, roleSlots.Length);
            (roleSlots[slot], roleSlots[i]) = (roleSlots[i], roleSlots[slot]);
        }
        int handSize = playerCount switch { <= 5 => 6, <= 7 => 5, _ => 4 };
        Card[] cards = CreateDeck();
        _random.Shuffle(cards);
        _deck.Clear();
        foreach (Card card in cards)
            _deck.Push(card);
        int minerIndex = 0;
        int saboteurIndex = 0;
        for (int i = 0; i < playerCount; i++)
        {
            Seat seat = _players[i];
            seat.Role = roleSlots.AsSpan(0, saboteurCount).Contains(i) ? Role.Saboteur : Role.Miner;
            seat.RoleArtwork = seat.Role == Role.Miner ? $"miner_{minerIndex++}" : $"saboteur_{saboteurIndex++}";
            seat.Broken.Clear();
            seat.Hand.Clear();
            for (int j = 0; j < handSize; j++)
                seat.Hand.Add(_deck.Pop());
        }
    }

    private static Card[] CreateDeck()
    {
        List<Card> cards = [];
        void Add(int count, CardKind kind, string artwork, params Tool[] tools)
        {
            for (int i = 0; i < count; i++)
                cards.Add(new Card(cards.Count + 1, kind, Exits.None, false, tools, artwork));
        }

        const Exits n = Exits.North, e = Exits.East, s = Exits.South, w = Exits.West;
        void Path(int page, int slot, Exits exits, bool deadEnd = false) =>
            cards.Add(new Card(cards.Count + 1, CardKind.Tunnel, exits, deadEnd, [], $"tunnel_{page:00}_{slot}"));

        // Numbered slots follow the printed sheets, from left to right and top to bottom.
        Path(7, 1, n | e | w); Path(7, 2, Exits.All); Path(7, 3, Exits.All);
        Path(7, 4, n | s | w); Path(7, 5, n | s | w); Path(7, 6, s, true);
        Path(7, 7, n | e | s); Path(7, 8, n | w); Path(7, 9, n | s | w, true);
        Path(9, 1, n | w); Path(9, 2, n | s, true); Path(9, 3, n | e | s);
        Path(9, 4, e | w); Path(9, 5, e | w); Path(9, 6, n | e);
        Path(9, 7, n | s); Path(9, 8, e | s); Path(9, 9, s | w);
        Path(11, 1, e | s | w); Path(11, 2, n | e); Path(11, 3, n | s);
        Path(11, 4, n | e | w); Path(11, 5, n | s); Path(11, 6, n | s);
        Path(11, 7, n | e); Path(11, 8, n | e | s); Path(11, 9, s | w, true);
        Path(13, 1, Exits.All); Path(13, 2, e | s); Path(13, 3, e | w);
        Path(13, 4, Exits.All, true); Path(13, 5, s | w); Path(13, 6, n | e | w);
        Path(13, 7, w, true); Path(13, 8, n | e | w); Path(13, 9, Exits.All);
        Path(15, 1, Exits.All); Path(15, 2, e | s, true); Path(15, 3, e | w, true);
        Path(15, 5, n | e | w, true);

        foreach ((Tool tool, string name) in new[] { (Tool.Lamp, "lamp"), (Tool.Cart, "cart"), (Tool.Pick, "pick") })
        {
            Add(3, CardKind.Break, $"break_{name}", tool);
            Add(2, CardKind.Repair, $"repair_{name}", tool);
        }
        Add(1, CardKind.Repair, "repair_lamp_cart", Tool.Lamp, Tool.Cart);
        Add(1, CardKind.Repair, "repair_lamp_pick", Tool.Lamp, Tool.Pick);
        Add(1, CardKind.Repair, "repair_cart_pick", Tool.Cart, Tool.Pick);
        Add(3, CardKind.Collapse, "collapse");
        Add(6, CardKind.Map, "map");
        return [.. cards];
    }

    private sealed class Seat(Player player)
    {
        public Player Player { get; } = player;
        public List<Card> Hand { get; } = [];
        public HashSet<Tool> Broken { get; } = [];
        public Role Role { get; set; }
        public string? RoleArtwork { get; set; }
        public int Score { get; set; }
    }
}

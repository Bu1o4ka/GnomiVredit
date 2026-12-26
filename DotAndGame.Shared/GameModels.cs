namespace DotAndGame.Shared;

[Flags]
public enum Exits { None = 0, North = 1, East = 2, South = 4, West = 8, All = 15 }
public enum Tool { Lamp, Cart, Pick }
public enum CardKind { Tunnel, Break, Repair, Collapse, Map }
public enum BoardKind { Entrance, Tunnel, HiddenGoal, Rock, Gold }
public enum GamePhase { Lobby, Playing, Rewards, RoundOver, Finished }
public enum Role { Miner, Saboteur }
public enum MoveKind { Play, Discard, TakeGold, NextRound, StartMatch }

public static class MatchLimits
{
    public const int MinPlayers = 3;
    public const int MaxPlayers = 10;
}

public readonly record struct Cell(int X, int Y)
{
    public Cell Step(Exits direction) => direction switch
    {
        Exits.North => this with { Y = Y - 1 },
        Exits.East => this with { X = X + 1 },
        Exits.South => this with { Y = Y + 1 },
        Exits.West => this with { X = X - 1 },
        _ => this
    };
}

public static class Tunnels
{
    public static IReadOnlyList<Exits> Directions { get; } =
        Array.AsReadOnly(new[] { Exits.North, Exits.East, Exits.South, Exits.West });

    public static Exits Flip(Exits exits) => (Exits)((((int)exits << 2) | ((int)exits >> 2)) & 15);
}

public sealed record Card(int Id, CardKind Kind, Exits Exits, bool DeadEnd, Tool[] Tools, string? Artwork = null);
public sealed record BoardTile(Cell Cell, BoardKind Kind, Exits Exits, bool DeadEnd = false, string? Artwork = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    bool Flipped = false);
public sealed record Player(string Id, string Name, string Color);
public sealed record PlayerView(string Id, string Name, string Color, int CardCount, Tool[] BrokenTools,
    Role? RevealedRole, int? Score, string? RevealedRoleArtwork = null);
public sealed record Move(MoveKind Kind, int? CardId = null, Cell? Cell = null, bool Flipped = false,
    string? TargetPlayerId = null, Tool? Tool = null, int? RewardIndex = null);
public sealed record GoalClue(Cell Cell, bool IsGold);
public sealed record GoldOffer(int[] Values);
public sealed record GameSnapshot(GamePhase Phase, int Round, string? ActivePlayerId, int DeckCount,
    PlayerView[] Players, BoardTile[] Board, Role? YourRole, Card[] Hand, int YourScore, GoldOffer? Offer,
    Role? RoundWinner, string[] Winners, string? YourRoleArtwork = null);

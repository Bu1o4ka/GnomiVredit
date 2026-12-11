using System.Text.Json.Serialization;

namespace DotAndGame.Shared;

[JsonConverter(typeof(JsonStringEnumConverter<GameMessageType>))]
public enum GameMessageType { Unknown, Join, Welcome, Action, State, GoalClue, Error }

public sealed class GameMessage
{
    public GameMessageType Type { get; init; }
    public string? Name { get; init; }
    public string? PlayerId { get; init; }
    public Move? Move { get; init; }
    public GameSnapshot? State { get; init; }
    public GoalClue? Clue { get; init; }
    public string? Error { get; init; }
}

[JsonSourceGenerationOptions(DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(GameMessage))]
public partial class GameJsonContext : JsonSerializerContext;

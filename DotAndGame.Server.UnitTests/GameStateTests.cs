using DotAndGame.Shared;
using Microsoft.VisualStudio.TestTools.UnitTesting;

[assembly: Parallelize(Scope = ExecutionScope.MethodLevel)]

namespace DotAndGame.Server.UnitTests;

[TestClass]
public class GameStateTests
{
    [TestMethod]
    public void NicknamesAreUniqueUntilPlayerLeaves()
    {
        var game = new GameState(new Random(1));
        Player first = game.TryAddPlayer("Гном")!;

        Assert.IsNull(game.TryAddPlayer("Гном"));
        Assert.IsNull(game.TryAddPlayer("  гНОМ  "));
        Assert.HasCount(1, game.Snapshot(first.Id).Players);

        game.RemovePlayer(first.Id);
        Assert.IsNotNull(game.TryAddPlayer("гном"));
    }

    [TestMethod]
    public void OnlyHostCanStartWithEnoughPlayersAndPlaysFirst()
    {
        var game = new GameState(new Random(1));
        Player first = game.TryAddPlayer("Первый")!;
        Assert.AreEqual(GamePhase.Lobby, game.Snapshot(first.Id).Phase);
        Assert.IsNotNull(game.Apply(first.Id, new Move(MoveKind.StartMatch), out _));
        Player second = game.TryAddPlayer("Второй")!;
        Assert.IsNotNull(game.Apply(first.Id, new Move(MoveKind.StartMatch), out _));
        Assert.IsNotNull(game.TryAddPlayer("Третий"));

        Assert.IsNotNull(game.Apply(second.Id, new Move(MoveKind.StartMatch), out _));
        Assert.AreEqual(GamePhase.Lobby, game.Snapshot(first.Id).Phase);
        Assert.IsNull(game.Apply(first.Id, new Move(MoveKind.StartMatch), out _));
        GameSnapshot state = game.Snapshot(first.Id);
        Assert.AreEqual(GamePhase.Playing, state.Phase);
        Assert.AreEqual(first.Id, state.ActivePlayerId);
        Assert.IsNull(game.TryAddPlayer("Лишний"));
    }

    [TestMethod]
    [DataRow(3, 6, 1)]
    [DataRow(4, 6, 1)]
    [DataRow(5, 6, 2)]
    [DataRow(6, 5, 2)]
    [DataRow(7, 5, 3)]
    [DataRow(8, 4, 3)]
    [DataRow(9, 4, 3)]
    [DataRow(10, 4, 4)]
    public void PlayerCountDeterminesStartingHandsRolesAndTurnOrder(int count, int handSize, int saboteurCards)
    {
        var game = new GameState(new Random(1));
        Player[] players = Enumerable.Range(0, count).Select(i => game.TryAddPlayer($"Игрок {i}")!).ToArray();
        Assert.HasCount(count, players.Select(player => player.Color).Distinct().ToArray());
        Assert.AreEqual(GamePhase.Lobby, game.Snapshot(players[0].Id).Phase);
        if (count == MatchLimits.MaxPlayers)
            Assert.IsNull(game.TryAddPlayer("Лишний"));
        Assert.IsNull(game.Apply(players[0].Id, new Move(MoveKind.StartMatch), out _));

        GameSnapshot[] initial = players.Select(player => game.Snapshot(player.Id)).ToArray();
        Assert.IsTrue(initial.All(state => state.Hand.Length == handSize && state.DeckCount == 67 - count * handSize));
        int saboteurs = initial.Count(state => state.YourRole == Role.Saboteur);
        Assert.IsTrue(saboteurs == saboteurCards || saboteurs == saboteurCards - 1);
        for (int i = 0; i < count; i++)
        {
            GameSnapshot state = game.Snapshot(players[i].Id);
            Assert.AreEqual(players[i].Id, state.ActivePlayerId);
            Assert.IsNull(game.Apply(players[i].Id, new Move(MoveKind.Discard, state.Hand[0].Id), out _));
        }
        Assert.AreEqual(players[0].Id, game.Snapshot(players[0].Id).ActivePlayerId);

        GameSnapshot current = game.Snapshot(players[0].Id);
        for (int i = 0; current.Phase == GamePhase.Playing && i < 67; i++)
        {
            string id = current.ActivePlayerId!;
            Card? discard = game.Snapshot(id).Hand.FirstOrDefault();
            Assert.IsNull(game.Apply(id, new Move(MoveKind.Discard, discard?.Id), out _));
            current = game.Snapshot(players[0].Id);
        }
        Assert.AreEqual(GamePhase.RoundOver, current.Phase);
        Assert.AreEqual(Role.Saboteur, current.RoundWinner);
        int reward = saboteurs switch { 1 => 4, 2 or 3 => 3, _ => 2 };
        for (int i = 0; i < count; i++)
            Assert.AreEqual(initial[i].YourRole == Role.Saboteur ? reward : 0, game.Snapshot(players[i].Id).YourScore);
    }

    [TestMethod]
    public void PrivateDataIsPersonalizedAndInvalidMovesLeaveMatchUnchanged()
    {
        (GameState game, Player[] players) = CreateMatch();
        GameSnapshot first = game.Snapshot(players[0].Id);
        GameSnapshot second = game.Snapshot(players[1].Id);
        Assert.HasCount(6, first.Hand);
        Assert.HasCount(6, second.Hand);
        Assert.AreEqual(43, first.DeckCount);
        Assert.IsFalse(first.Hand.Select(card => card.Id).Intersect(second.Hand.Select(card => card.Id)).Any());
        Assert.IsFalse(first.Players.Any(player => player.RevealedRole.HasValue || player.Score.HasValue));
        Assert.HasCount(3, first.Board.Where(tile => tile.Kind == BoardKind.HiddenGoal && tile.Exits == Exits.None).ToArray());
        Assert.IsNotNull(game.Apply(players[1].Id, new Move(MoveKind.Discard, second.Hand[0].Id), out _));
        Assert.IsNotNull(game.Apply(players[0].Id, new Move(MoveKind.Discard, second.Hand[0].Id), out _));
        CollectionAssert.AreEqual(first.Hand, game.Snapshot(players[0].Id).Hand);
        Assert.AreEqual(players[0].Id, game.Snapshot(players[1].Id).ActivePlayerId);
    }

    [TestMethod]
    public void BlocksToolsAndRepairsExactlyOneSelectedTool()
    {
        (GameState game, Player[] players) = CreateMatch(12);
        Player current = players[0];
        Card breaker = SeekCard(game, ref current, CardKind.Break);
        Tool tool = breaker.Tools.Single();
        Player target = players[(Array.FindIndex(players, player => player.Id == current.Id) + 1) % 4];
        Assert.IsNull(game.Apply(current.Id,
            new Move(MoveKind.Play, breaker.Id, TargetPlayerId: target.Id, Tool: tool), out _));
        GameSnapshot blocked = game.Snapshot(target.Id);
        CollectionAssert.AreEqual(new[] { tool }, blocked.Players.Single(player => player.Id == target.Id).BrokenTools);
        if (blocked.Hand.FirstOrDefault(card => card.Kind == CardKind.Tunnel) is { } tunnel)
            StringAssert.Contains(game.Apply(target.Id, new Move(MoveKind.Play, tunnel.Id, new Cell(1, 0)), out _)!,
                "почините");

        current = target;
        Card repair = SeekCard(game, ref current, CardKind.Repair, card => card.Tools.Contains(tool));
        Assert.IsNull(game.Apply(current.Id,
            new Move(MoveKind.Play, repair.Id, TargetPlayerId: target.Id, Tool: tool), out _));
        Assert.IsEmpty(game.Snapshot(target.Id).Players.Single(player => player.Id == target.Id).BrokenTools);
    }

    [TestMethod]
    public void MapReturnsClueWithoutOpeningTheGoal()
    {
        (GameState game, Player[] players) = CreateMatch();
        Player current = players[0];
        Card card = SeekCard(game, ref current, CardKind.Map);
        var goal = new Cell(8, 0);
        Assert.IsNull(game.Apply(current.Id, new Move(MoveKind.Play, card.Id, goal), out GoalClue? clue));
        Assert.IsNotNull(clue);
        Assert.AreEqual(goal, clue.Cell);
        Assert.IsTrue(game.Snapshot(current.Id).Board.Any(tile => tile.Cell == goal && tile.Kind == BoardKind.HiddenGoal));
    }

    [TestMethod]
    [DataRow(4, 4)]
    [DataRow(10, 9)]
    public void ContinuousTunnelToGoldTriggersPrivateRewardDraft(int playerCount, int rewardCount)
    {
        bool foundGold = false;
        for (int seed = 0; seed < 100 && !foundGold; seed++)
        {
            (GameState game, Player[] players) = CreateMatch(seed, playerCount);
            int column = 1;
            int previousStarter = 0;
            while (game.Snapshot(players[0].Id) is { Phase: GamePhase.Playing } view)
            {
                Player current = players.Single(player => player.Id == view.ActivePlayerId);
                GameSnapshot acting = game.Snapshot(current.Id);
                Card? tunnel = acting.Hand.FirstOrDefault(card => !card.DeadEnd && card.Kind == CardKind.Tunnel &&
                    card.Exits.HasFlag(Exits.East | Exits.West));
                if (tunnel is not null && column <= 7)
                {
                    Assert.IsNotNull(game.Apply(current.Id, new Move(MoveKind.Play, tunnel.Id, new Cell(column, 8)), out _));
                    Assert.IsNull(game.Apply(current.Id, new Move(MoveKind.Play, tunnel.Id, new Cell(column++, 0)), out _));
                    previousStarter = Array.IndexOf(players, current);
                }
                else
                {
                    Assert.IsNull(game.Apply(current.Id, new Move(MoveKind.Discard, acting.Hand.FirstOrDefault()?.Id), out _));
                }
                if (column == 8)
                    break;
            }
            GameSnapshot result = game.Snapshot(players[0].Id);
            if (result.Phase != GamePhase.Rewards)
                continue;

            foundGold = true;
            Assert.AreEqual(Role.Miner, result.RoundWinner);
            Assert.IsTrue(result.Board.Any(tile => tile.Kind == BoardKind.Gold));
            int awarded = 0;
            for (int i = 0; i < rewardCount; i++)
            {
                Player chooser = players.Single(player => player.Id == result.ActivePlayerId);
                GameSnapshot choice = game.Snapshot(chooser.Id);
                Assert.IsNotNull(choice.Offer);
                Assert.HasCount(rewardCount - i, choice.Offer.Values);
                Assert.IsNull(game.Snapshot(players.First(player => player != chooser).Id).Offer);
                Assert.AreEqual(Role.Miner, choice.YourRole);
                awarded += choice.Offer.Values[0];
                Assert.IsNull(game.Apply(chooser.Id, new Move(MoveKind.TakeGold, RewardIndex: 0), out _));
                result = game.Snapshot(players[0].Id);
            }
            Assert.AreEqual(awarded, players.Sum(player => game.Snapshot(player.Id).YourScore));
            Assert.AreEqual(GamePhase.RoundOver, result.Phase);
            Assert.IsNull(game.Apply(players[0].Id, new Move(MoveKind.NextRound), out _));
            Assert.AreEqual(players[(previousStarter + 1) % playerCount].Id, game.Snapshot(players[0].Id).ActivePlayerId);
        }
        Assert.IsTrue(foundGold);
    }

    [TestMethod]
    public void ThreeRoundsProduceFinalScoreAndAllTiedWinners()
    {
        (GameState game, Player[] players) = CreateMatch();
        for (int round = 1; round <= 3; round++)
        {
            GameSnapshot state;
            while ((state = game.Snapshot(players[0].Id)).Phase == GamePhase.Playing)
            {
                string active = state.ActivePlayerId!;
                Card? discard = game.Snapshot(active).Hand.FirstOrDefault();
                Assert.IsNull(game.Apply(active, new Move(MoveKind.Discard, discard?.Id), out _));
            }
            Assert.AreEqual(round, state.Round);
            Assert.AreEqual(Role.Saboteur, state.RoundWinner);
            Assert.AreEqual(0, state.DeckCount);
            if (round < 3)
            {
                Assert.AreEqual("Следующий раунд может начать только ведущий.",
                    game.Apply(players[1].Id, new Move(MoveKind.NextRound), out _));
                Assert.AreEqual(GamePhase.RoundOver, game.Snapshot(players[0].Id).Phase);
                Assert.IsNull(game.Apply(players[0].Id, new Move(MoveKind.NextRound), out _));
            }
        }
        GameSnapshot finished = game.Snapshot(players[0].Id);
        Assert.AreEqual(GamePhase.Finished, finished.Phase);
        int max = finished.Players.Max(player => player.Score!.Value);
        CollectionAssert.AreEquivalent(finished.Players.Where(player => player.Score == max)
            .Select(player => player.Id).ToArray(), finished.Winners);
    }

    [TestMethod]
    public void PlayerLeavingReturnsRoomToLobbyAndReplacementStartsCleanMatch()
    {
        (GameState game, Player[] players) = CreateMatch();
        Assert.IsTrue(game.RemovePlayer(players[0].Id));
        GameSnapshot lobby = game.Snapshot(players[1].Id);
        Assert.AreEqual(GamePhase.Lobby, lobby.Phase);
        Assert.IsEmpty(lobby.Board);
        Assert.IsEmpty(lobby.Hand);
        Assert.IsNull(lobby.YourRole);
        Assert.HasCount(3, lobby.Players);
        Assert.IsNotNull(game.TryAddPlayer("Замена"));
        Assert.IsNotNull(game.Apply(players[2].Id, new Move(MoveKind.StartMatch), out _));
        Assert.IsNull(game.Apply(players[1].Id, new Move(MoveKind.StartMatch), out _));
        GameSnapshot restarted = game.Snapshot(players[1].Id);
        Assert.AreEqual(1, restarted.Round);
        Assert.AreEqual(players[1].Id, restarted.ActivePlayerId);
    }

    private static Card SeekCard(GameState game, ref Player current, CardKind kind, Func<Card, bool>? filter = null)
    {
        for (int i = 0; i < 28; i++)
        {
            GameSnapshot state = game.Snapshot(current.Id);
            Card? card = state.Hand.FirstOrDefault(card => card.Kind == kind && (filter is null || filter(card)));
            if (card is not null)
                return card;
            Assert.IsNull(game.Apply(current.Id, new Move(MoveKind.Discard, state.Hand[0].Id), out _));
            string? nextId = game.Snapshot(current.Id).ActivePlayerId;
            PlayerView next = state.Players.Single(player => player.Id == nextId);
            current = new Player(next.Id, next.Name, next.Color);
        }
        throw new AssertFailedException($"Карта {kind} не найдена.");
    }

    private static (GameState, Player[]) CreateMatch(int seed = 1, int playerCount = 4)
    {
        var game = new GameState(new Random(seed));
        Player[] players = Enumerable.Range(0, playerCount).Select(i => game.TryAddPlayer($"Игрок {i}")!).ToArray();
        Assert.IsNull(game.Apply(players[0].Id, new Move(MoveKind.StartMatch), out _));
        return (game, players);
    }
}

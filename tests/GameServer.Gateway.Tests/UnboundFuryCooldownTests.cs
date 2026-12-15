using GameServer.Core.Accounts;

namespace GameServer.Gateway.Tests;

public sealed class UnboundFuryCooldownTests : IDisposable
{
    const ushort MothersTeachingsNode = 4849;
    const ushort LessonOfTheSeasonsNode = 11597;
    const ushort AvatarOfTheWildsNode = 55509;

    readonly IGameLogic? previous = Program.GameLogicOrNull;
    readonly List<Player> players = [];

    public UnboundFuryCooldownTests()
    {
        Program.SetGameLogic(new GameServer.Modules.Game.GameLogic());
    }

    public void Dispose()
    {
        foreach (var player in players)
        {
            player.Closed = true;
            if (player.Character.Name is { Length: > 0 } name)
                PlayerInventories.Forget(name);
        }
        Program.SetGameLogic(previous!);
    }

    Player CreatePlayer()
    {
        string name = $"warden-{Guid.NewGuid():N}";
        var player = new Player(new(1, name, 1000, 1000, 100, 100, null, []), 1, 1)
        {
            Character =
            {
                Name = name,
                Experience = CharacterStats.ExperienceFor(90),
                MainAscendancy = new(null, [MothersTeachingsNode, LessonOfTheSeasonsNode, AvatarOfTheWildsNode], []),
            },
            PlayerLife = 1000,
            Instance = new(),
            LeagueModule = new(new League("test", "Standard", false, false), new HashSet<string>(["Game"])),
        };
        player.Clock.Stop();
        players.Add(player);
        return player;
    }

    [Fact]
    public void UnboundFuryCooldown_hook_overrides_default_per_ailment_cooldown()
    {
        var player = CreatePlayer();

        // Default 0.2s per-ailment cooldown.
        Assert.True(Game.RecordUnboundFuryLocked(player, Game.UnboundFuryAilment.Freeze, now: 20.0));
        Assert.False(Game.RecordUnboundFuryLocked(player, Game.UnboundFuryAilment.Freeze, now: 20.1));
        Assert.True(Game.RecordUnboundFuryLocked(player, Game.UnboundFuryAilment.Shock, now: 20.1));
        Assert.True(Game.RecordUnboundFuryLocked(player, Game.UnboundFuryAilment.Ignite, now: 20.1));
        Assert.True(Game.RecordUnboundFuryLocked(player, Game.UnboundFuryAilment.Freeze, now: 20.2));

        // UnboundFuryCooldown hook overrides the per-ailment cooldown (e.g. 0.1s) when subscribed,
        // and invalid values (negative / NaN) leave the previous cooldown intact.
        using (Game.UnboundFuryCooldown.Add("Game", (p, _, original) => ReferenceEquals(p, player) ? 0.1 : original))
        {
            Assert.True(Game.RecordUnboundFuryLocked(player, Game.UnboundFuryAilment.Chill, now: 21.0));
            Assert.False(Game.RecordUnboundFuryLocked(player, Game.UnboundFuryAilment.Chill, now: 21.05));
            Assert.True(Game.RecordUnboundFuryLocked(player, Game.UnboundFuryAilment.Chill, now: 21.1));
        }

        Assert.Equal(6, Game.UnboundAvatarStatus(player).Charges);
    }
}

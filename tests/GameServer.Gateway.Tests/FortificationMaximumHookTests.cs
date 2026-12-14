using GameServer.Core.Accounts;

namespace GameServer.Gateway.Tests;

public class FortificationMaximumHookTests
{
    // A PlayerStatSources subscriber that adds to base_max_fortification must count in the session maximum
    // the sources step reports, as an item's does.
    [Fact]
    public void A_sources_subscriber_adds_to_the_fortification_maximum()
    {
        string path = Path.Combine(Path.GetTempPath(), $"fortification-max-{Guid.NewGuid():N}.db");
        var previous = Program.GameLogicOrNull;
        Saves.Open(path);
        Program.SetGameLogic(new GameServer.Modules.Game.GameLogic());
        var player = new Player(new(1, "fortification", 100, 100, 10, 10, null, []), 1, 1)
        {
            Character = { Name = $"Fort{Guid.NewGuid():N}", Experience = CharacterStats.ExperienceFor(100) },
            PlayerLife = 1000,
            Instance = new(),
            Pools = new(100, 1000, 1000, 0, 0, Strength: 1000, Dexterity: 1000, Intelligence: 1000),
            LeagueModule = new(new League("test", "Standard", false, false), new HashSet<string>(["Game"])),
        };
        player.Clock.Stop();
        try
        {
            int Maximum() => Game.CharacterStatSources(player).Stats.GetValueOrDefault(FortificationSession.Maximum);
            int baseline = Maximum();
            using var hook = GameEvents.PlayerStatSources.Add("Game", (owner, sources) =>
                ReferenceEquals(owner, player)
                    ? new Dictionary<uint, int>(sources)
                        { [FortificationState.MaximumStat] = sources.GetValueOrDefault(FortificationState.MaximumStat) + 10 }
                    : sources);
            Assert.Equal(baseline + 10, Maximum());
        }
        finally
        {
            PlayerInventories.Forget(player.Character.Name!);
            Program.SetGameLogic(previous!);
            TestEnvironment.ReleaseSaves(path);
        }
    }
}

namespace GameServer.Gateway.Tests;

/// <summary>area_of_effect_+%_per_enemy_killed_recently joins the increased area per kill, up to the retail 50%; the server
/// stat area_of_effect_per_enemy_killed_recently_cap_% sets another cap.</summary>
public sealed class AreaPerKillNativeTests
{
    static Func<uint, int> With(params (uint Name, int Value)[] stats)
    {
        var values = stats.ToDictionary(s => s.Name, s => s.Value);
        return name => values.GetValueOrDefault(name);
    }

    [Theory]
    [InlineData(1, 0, 0)]
    [InlineData(1, 30, 30)]
    [InlineData(1, 80, 50)]
    [InlineData(2, 40, 50)]
    [InlineData(0, 40, 0)]
    public void RetailCapIsFifty(int perKill, int kills, long expected) =>
        Assert.Equal(expected, Slayer.AreaFromKillsNative(With((Stat.AreaOfEffectPlusPctPerEnemyKilledRecently, perKill),
            (Slayer.EnemiesKilledRecently, kills))));

    [Theory]
    [InlineData(80, 80)]
    [InlineData(300, 300)]
    [InlineData(2000, 1000)]
    public void GrantedCapReplacesIt(int kills, long expected) =>
        Assert.Equal(expected, Slayer.AreaFromKillsNative(With((Stat.AreaOfEffectPlusPctPerEnemyKilledRecently, 1),
            (Slayer.EnemiesKilledRecently, kills), (ServerStatIds.AreaPerKillCap, 1000))));

    [Fact]
    public void ItReachesTheStatsThroughTheSlayerSource()
    {
        using var f = new TriggeredSummonTests.Fixture();
        var player = f.Player;
        Slayer.Of(player).Killed = 70;
        using var source = GameEvents.PlayerStatSources.Add("Game", (owner, stats) =>
        {
            if (!ReferenceEquals(owner, player)) return stats;
            stats[Stat.AreaOfEffectPlusPctPerEnemyKilledRecently] = 1;
            stats[ServerStatIds.AreaPerKillCap] = 1000;
            return Slayer.PlayerStats(owner, stats);
        });
        Game.MarkPlayerStats(player, PlayerStatStep.Sources);
        Game.StepPlayerStats(player);
        Assert.Equal(70, Game.CharacterPlayerStats(player).GetValueOrDefault(SkillArea.BaseIncreased));
    }
}

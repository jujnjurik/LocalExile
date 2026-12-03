namespace GameServer.Gateway.Tests;

public sealed class OvercappedFirePenetrationCapTests
{
    [Theory]
    [InlineData(0, 0, 1000, 0)]
    [InlineData(1, 0, 1000, 200)]
    [InlineData(2, 0, 1000, 200)]
    [InlineData(300, 0, 1000, 200)]
    [InlineData(0, 200, 1000, 200)]
    [InlineData(0, 250, 1000, 250)]
    [InlineData(2, 300, 1000, 300)]
    [InlineData(0, 300, 175, 100)]
    public void OnlyTheSeparateOverrideChangesTheStockCap(int flag, int cap, int resistance, int expected)
    {
        using var f = new TriggeredSummonTests.Fixture();
        var player = f.Player;
        player.Pools = player.Pools with { FireResistance = resistance, FireMaxResistance = 75 };
        using var source = GameEvents.PlayerStatSources.Add("Game", (owner, stats) =>
        {
            if (!ReferenceEquals(owner, player)) return stats;
            stats[Stat.OvercappedFireResistanceGainAsFirePenetration] = flag;
            stats[ServerStatIds.OvercappedFirePenetrationCapOverride] = cap;
            return stats;
        });
        var values = Game.CachedPlayerStats(player, out _);
        Assert.Equal(expected, values.GetValueOrDefault(Stat.BaseReduceEnemyFireResistancePct));
    }
}

using GameServer.Core.Protocol.Instance;

namespace GameServer.Gateway.Tests;

/// <summary>overcapped_fire_resistance_gain_as_fire_penetration: the retail flag (1) caps the penetration at 200%; a value
/// above 1 is the cap.</summary>
public sealed class OvercappedFirePenetrationCapTests
{
    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 200)]
    [InlineData(200, 200)]
    [InlineData(250, 250)]
    [InlineData(300, 300)]
    public void CapFollowsTheFlagValue(int flag, int cap) => Assert.Equal(cap, Game.FirePenetrationCap(flag));

    [Theory]
    [InlineData(1, 200)]
    [InlineData(250, 250)]
    [InlineData(300, 300)]
    public void PenetrationReachesTheCapOnlyWithEnoughOvercap(int flag, int expected)
    {
        using var f = new TriggeredSummonTests.Fixture();
        var player = f.Player;
        player.Pools = player.Pools with { FireResistance = 1000, FireMaxResistance = 75 };
        using var source = GameEvents.PlayerStatSources.Add("Game", (owner, stats) =>
        {
            if (!ReferenceEquals(owner, player)) return stats;
            stats[Stat.OvercappedFireResistanceGainAsFirePenetration] = flag;
            return stats;
        });
        var values = Game.CachedPlayerStats(player, out _);
        Assert.Equal(expected, values.GetValueOrDefault(Stat.BaseReduceEnemyFireResistancePct));
    }

    [Fact]
    public void PenetrationIsTheOvercapBelowTheCap()
    {
        using var f = new TriggeredSummonTests.Fixture();
        var player = f.Player;
        player.Pools = player.Pools with { FireResistance = 175, FireMaxResistance = 75 };
        using var source = GameEvents.PlayerStatSources.Add("Game", (owner, stats) =>
        {
            if (!ReferenceEquals(owner, player)) return stats;
            stats[Stat.OvercappedFireResistanceGainAsFirePenetration] = 300;
            return stats;
        });
        var values = Game.CachedPlayerStats(player, out _);
        int penetration = values.GetValueOrDefault(Stat.BaseReduceEnemyFireResistancePct);
        Assert.Equal(100, penetration);
    }
}

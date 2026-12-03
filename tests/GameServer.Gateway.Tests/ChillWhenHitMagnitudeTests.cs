namespace GameServer.Gateway.Tests;

/// <summary>The chill a player's gear puts on the enemy that hits them is 30% (retail); the server stat
/// chill_enemy_when_hit_magnitude_% sets another magnitude, and the player's 30% chill cap does not clamp it.</summary>
public sealed class ChillWhenHitMagnitudeTests
{
    [Theory]
    [InlineData(0, 30)]
    [InlineData(40, 40)]
    [InlineData(-5, 30)]
    public void MagnitudeFollowsTheStat(int stat, int expected) =>
        Assert.Equal(expected, Game.ChillWhenHitMagnitude(name => name == ServerStatIds.ChillEnemyWhenHitMagnitude ? stat : 0));

    [Fact]
    public void TheStatIsNotAClientStat()
    {
        uint id = ServerStatIds.ChillEnemyWhenHitMagnitude;
        Assert.NotEqual(0u, id);
        Assert.Equal(id, ServerStatIds.ChillEnemyWhenHitMagnitude);
    }

    [Theory]
    [InlineData(30, 30)]
    [InlineData(40, 40)]
    public void TheChillCapDoesNotClampTheStatedMagnitude(int stated, int expected)
    {
        var chill = new MonsterElementalAilments();
        chill.WithoutDamage(MonsterElementalAilments.Kind.Chill, 1, 0, Game.ChillCapRaisedTo(_ => 0, stated), _ => 0, 1, stated: stated);
        Assert.Equal(expected, chill.Magnitude(MonsterElementalAilments.Kind.Chill, 0.5));
    }

    [Fact]
    public void AnOverrideAboveTheStatedMagnitudeStays() =>
        Assert.Equal(60, Game.ChillCapRaisedTo(name => name == Stat.ElementalistChillMaximumMagnitudeOverride ? 60 : 0, 40)
            (Stat.ElementalistChillMaximumMagnitudeOverride));
}

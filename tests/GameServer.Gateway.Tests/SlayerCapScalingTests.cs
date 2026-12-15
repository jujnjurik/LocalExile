using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

public sealed class SlayerCapScalingTests
{
    static Func<uint, int> With(params (uint Stat, int Value)[] stats) =>
        key => stats.Where(s => s.Stat == key).Sum(s => s.Value);

    static Dictionary<uint, int> Keyed(params (uint Stat, int Value)[] stats) =>
        stats.GroupBy(s => s.Stat).ToDictionary(g => g.Key, g => g.Sum(s => s.Value));

    [Fact]
    public void Slayer_overwhelm_and_impact_caps_scale_with_per_unit_stat()
    {
        // Overwhelm: min(10 * X, X x nearby), unbounded below.
        Assert.Equal(0, Slayer.CritMultiplierFromNearby(With((Slayer.CritPerNearbyEnemy, 10))));
        Assert.Equal(70, Slayer.CritMultiplierFromNearby(With((Slayer.CritPerNearbyEnemy, 10), (Slayer.NearbyEnemies, 7))));
        Assert.Equal(100, Slayer.CritMultiplierFromNearby(With((Slayer.CritPerNearbyEnemy, 10), (Slayer.NearbyEnemies, 15))));
        Assert.Equal(105, Slayer.CritMultiplierFromNearby(With((Slayer.CritPerNearbyEnemy, 15), (Slayer.NearbyEnemies, 7))));
        Assert.Equal(150, Slayer.CritMultiplierFromNearby(With((Slayer.CritPerNearbyEnemy, 15), (Slayer.NearbyEnemies, 10))));
        Assert.Equal(150, Slayer.CritMultiplierFromNearby(With((Slayer.CritPerNearbyEnemy, 15), (Slayer.NearbyEnemies, 15))));
        Assert.Equal(-30, Slayer.CritMultiplierFromNearby(With((Slayer.CritPerNearbyEnemy, -10), (Slayer.NearbyEnemies, 3))));

        var bonus = Game.PassiveBonus(Keyed((Slayer.CritPerNearbyEnemy, 10), (Slayer.NearbyEnemies, 4)), new WeaponProfile(),
            AttributeModifiers.FromWide(_ => 0));
        Assert.Equal(40, bonus.CriticalStrikeMultiplier);
        Assert.Equal(40, bonus.SpellCriticalStrikeMultiplier);

        var scaledBonus = Game.PassiveBonus(Keyed((Slayer.CritPerNearbyEnemy, 15), (Slayer.NearbyEnemies, 12)), new WeaponProfile(),
            AttributeModifiers.FromWide(_ => 0));
        Assert.Equal(150, scaledBonus.CriticalStrikeMultiplier);
        Assert.Equal(150, scaledBonus.SpellCriticalStrikeMultiplier);

        // Impact: min(10 * X, X x killed recently).
        Assert.Equal(15, Slayer.AreaFromKills(With((Slayer.AreaPerEnemyKilled, 5), (Slayer.EnemiesKilledRecently, 3))));
        Assert.Equal(50, Slayer.AreaFromKills(With((Slayer.AreaPerEnemyKilled, 5), (Slayer.EnemiesKilledRecently, 40))));
        Assert.Equal(30, Slayer.AreaFromKills(With((Slayer.AreaPerEnemyKilled, 10), (Slayer.EnemiesKilledRecently, 3))));
        Assert.Equal(100, Slayer.AreaFromKills(With((Slayer.AreaPerEnemyKilled, 10), (Slayer.EnemiesKilledRecently, 10))));
        Assert.Equal(100, Slayer.AreaFromKills(With((Slayer.AreaPerEnemyKilled, 10), (Slayer.EnemiesKilledRecently, 15))));

        Assert.Equal(10, Slayer.UpToCap(15, 10, 100));
        Assert.Equal(10, Slayer.UpToCap(15, 15, (int)Slayer.CritMultiplierCap(15)));
        Assert.Equal(10, Slayer.UpToCap(15, 10, (int)Slayer.KillAreaCap(10)));
        Assert.Equal(7, Slayer.UpToCap(7, 10, 100));
        Assert.Equal(17, Slayer.UpToCap(40, 3, 50));

        Assert.True(Slayer.NearbyEffectsChanged(9, 10, 15, Keyed()));
        Assert.False(Slayer.NearbyEffectsChanged(10, 11, 15, Keyed()));
    }
}

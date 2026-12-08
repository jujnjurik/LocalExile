namespace GameServer.Gateway.Tests;

public class VinktarFlaskTests
{
    // Vessel of Vinktar (legacy variants): each local during-flask stat reaches the character stat the combat code reads.
    [Theory]
    [InlineData(Stat.LocalUniqueFlaskMinimumAddedLightningDamageToSpellsDuringFlaskEffect, Stat.SpellMinimumAddedLightningDamage, false)]
    [InlineData(Stat.LocalUniqueFlaskMaximumAddedLightningDamageToSpellsDuringFlaskEffect, Stat.SpellMaximumAddedLightningDamage, false)]
    [InlineData(Stat.LocalUniqueFlaskLightningResistancePenetrationPctDuringFlaskEffect, Stat.BaseReduceEnemyLightningResistancePct, false)]
    [InlineData(Stat.LocalUniqueFlaskPhysicalDamagePctConvertedToLightningDuringFlaskEffect, Stat.BasePhysicalDamagePctToConvertToLightning, false)]
    [InlineData(Stat.LocalUniqueVinktarsFlaskShockEffectPlusPctDuringFlaskEffect, Stat.ShockEffectPlusPct, false)]
    [InlineData(Stat.LocalUniqueVinktarsFlaskShockProliferationRadiusDuringFlaskEffect, Stat.UniqueVinktarsFlaskShockProliferationRadius, false)]
    [InlineData(Stat.LocalUniqueFlaskLeechLightningDamagePctAsManaDuringFlaskEffect, Stat.BaseManaLeechFromLightningDamagePermyriad, false)]
    [InlineData(Stat.LocalUniqueFlaskLeechIsInstantDuringFlaskEffect, Stat.LeechIsInstant, true)]
    public void Vinktar_local_stats_map_to_character_stats(uint local, uint target, bool flag) =>
        Assert.Contains((local, target, flag), Game.ItemUtilityFlaskRows);

    [Fact]
    public void Instant_leech_flask_stat_makes_leech_from_a_hit_instant()
    {
        int Slow(uint _) => 0;
        int Instant(uint id) => id == Stat.LeechIsInstant ? 1 : 0;

        var slow = new LeechSession();
        slow.Configure(0, LeechLimits.Resolve(Slow, 1000, 1000, 1000), Slow);
        var delayed = slow.Hit(0, (100, 100, 0), false, false, false);
        Assert.Equal(0, delayed.Life);
        Assert.Equal(0, delayed.Mana);

        var instant = new LeechSession();
        instant.Configure(0, LeechLimits.Resolve(Instant, 1000, 1000, 1000), Instant);
        var now = instant.Hit(0, (100, 100, 0), false, false, false);
        Assert.True(now.Life > 0);
        Assert.True(now.Mana > 0);
    }
}

using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

/// <summary>attack_*_added_lightning_damage_per_10_dex joins the attack's added lightning per complete 10 Dexterity, as the
/// per 10 Intelligence and per 10 Strength pairs do. The stat was in the client tables but nothing read it.</summary>
public sealed class AttackAddedLightningPerDexterityTests
{
    static Func<uint, int> Stats(int dexterity, int intelligence = 0, int min = 1, int max = 12) => name => name switch
    {
        Stat.Dexterity => dexterity,
        Stat.Intelligence => intelligence,
        Stat.AttackMinimumAddedLightningDamagePer10Dex => min,
        Stat.AttackMaximumAddedLightningDamagePer10Dex => max,
        _ => 0,
    };

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(9, 0, 0)]
    [InlineData(10, 1, 12)]
    [InlineData(99, 9, 108)]
    [InlineData(100, 10, 120)]
    public void AddsPerCompleteTenDexterity(int dexterity, int min, int max)
    {
        var range = DamageStats.AttributeAdded(Stats(dexterity), DamageType.Lightning);
        Assert.Equal(min, range.Min);
        Assert.Equal(max, range.Max);
    }

    [Fact]
    public void OnlyLightningAndOnlyAttacks()
    {
        var get = Stats(100);
        Assert.Equal(new DamageRange(0, 0), DamageStats.AttributeAdded(get, DamageType.Fire));
        Assert.Equal(new DamageRange(0, 0), DamageStats.AttributeAdded(get, DamageType.Lightning, spell: true));
    }

    [Fact]
    public void StacksWithTheIntelligencePair()
    {
        uint Get(uint name) => name switch
        {
            Stat.Dexterity => 50,
            Stat.Intelligence => 30,
            Stat.AttackMinimumAddedLightningDamagePer10Dex => 1,
            Stat.AttackMaximumAddedLightningDamagePer10Dex => 12,
            Stat.AttackMinimumAddedLightningDamagePer10Int => 2,
            Stat.AttackMaximumAddedLightningDamagePer10Int => 3,
            _ => 0,
        };
        var range = DamageStats.AttributeAdded(name => (int)Get(name), DamageType.Lightning);
        Assert.Equal(5 * 1 + 3 * 2, range.Min);
        Assert.Equal(5 * 12 + 3 * 3, range.Max);
    }
}

namespace GameServer.Gateway.Tests;

public class StrengthDamagePerTenTests
{
    static Func<uint, int> Stats(params (uint Stat, int Value)[] values)
    {
        var map = values.ToDictionary(v => v.Stat, v => v.Value);
        return key => map.GetValueOrDefault(key);
    }

    [Theory]
    [InlineData(100, 0, 20)]   // the inherent bonus: 1% per 5
    [InlineData(100, 1, 20)]   // the stock flag alone is inert
    [InlineData(100, 5, 50)]   // The Iron Fortress: 5% per complete 10
    [InlineData(99, 5, 45)]
    [InlineData(9, 5, 0)]
    [InlineData(-20, 5, 0)]
    public void Strength_bonus_follows_the_per_ten_stat_when_it_is_two_or_more(int strength, int perTen, int expected) =>
        Assert.Equal(expected, DamageStats.StrengthDamageBonus(strength, noInherent: false, perTen));

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(5)]
    public void No_inherent_bonus_wins_over_the_item(int perTen) =>
        Assert.Equal(0, DamageStats.StrengthDamageBonus(500, noInherent: true, perTen));

    [Fact]
    public void Iron_Will_and_the_melee_pool_read_the_same_bonus()
    {
        var plain = Stats((Stat.Strength, 100));
        var fortress = Stats((Stat.Strength, 100), (DamageStats.StrengthDamagePerTenInstead, 5));
        var noInherent = Stats((Stat.Strength, 100), (DamageStats.StrengthDamagePerTenInstead, 5), (Stat.GainNoInherentBonusFromStrength, 1));
        Assert.Equal(20, DamageStats.StrengthDamageBonus(plain));
        Assert.Equal(50, DamageStats.StrengthDamageBonus(fortress));
        Assert.Equal(0, DamageStats.StrengthDamageBonus(noInherent));
    }
}

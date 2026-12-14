namespace GameServer.Gateway.Tests;

/// <summary>buff_time_passed_+% ("Buffs on you expire N% faster/slower") runs buffs' clocks only; debuffs have their own stat.</summary>
public class BuffTimePassedTests
{
    static Func<uint, int> Stats(params (uint Stat, int Value)[] values) => key => values.Where(v => v.Stat == key).Sum(v => v.Value);

    [Fact]
    public void Buff_time_passed_runs_buff_categories_and_not_debuff_categories()
    {
        var item = Stats((Stat.BuffTimePassedPlusPct, 50));
        foreach (int buff in new[] { 1, 3, 4, 7, 13, 16 }) Assert.Equal(1.5, RecipientEffectTime.Rate(buff, item));
        foreach (int debuff in new[] { 2, 5, 11, 14 }) Assert.Equal(1, RecipientEffectTime.Rate(debuff, item));

        var onlyBuff = Stats((Stat.BuffTimePassedPlusPctOnlyBuffCategory, 50));
        foreach (int buff in new[] { 1, 7, 13, 16 }) Assert.Equal(1.5, RecipientEffectTime.Rate(buff, onlyBuff));
        foreach (int debuff in new[] { 2, 5, 11, 14 }) Assert.Equal(1, RecipientEffectTime.Rate(debuff, onlyBuff));

        var both = Stats((Stat.BuffTimePassedPlusPct, -50), (Stat.DebuffTimePassedPlusPct, 100));
        Assert.Equal(.5, RecipientEffectTime.Rate(1, both));
        Assert.Equal(2, RecipientEffectTime.Rate(2, both));
        Assert.Equal(2, RecipientEffectTime.Rate(5, both));
        // Floor at a quarter speed; the "other than Temporal Chains" stat keeps clocking every category.
        Assert.Equal(.25, RecipientEffectTime.Rate(1, Stats((Stat.BuffTimePassedPlusPct, -100))));
        var chains = Stats((Stat.BuffTimePassedPlusPctOtherThanTemporalChains, -50));
        Assert.Equal(.5, RecipientEffectTime.Rate(2, chains));
        Assert.Equal(1, RecipientEffectTime.Rate(5, chains, temporalChains: true));
        Assert.Equal(4, RecipientEffectTime.BuffSeconds(6, Stats((Stat.BuffTimePassedPlusPct, 50))));
    }
}

namespace GameServer.Gateway.Tests;

public class RageFromLifeRegenerationTests
{
    static Func<uint, int> Stats(params (uint Stat, int Value)[] values)
    {
        var map = values.ToDictionary(v => v.Stat, v => v.Value);
        return key => map.GetValueOrDefault(key);
    }

    [Theory]
    [InlineData(90, 18000, 200)]   // 18000 Life per minute is 300 per second: 300 / 90 Rage per second is 200 per minute
    [InlineData(200, 18000, 90)]
    [InlineData(0, 18000, 0)]
    public void Rage_per_minute_is_life_regeneration_per_minute_over_the_divisor(int divisor, int life, int expected)
    {
        var get = Stats((Stat.Regenerate1RagePerXLifeRegeneration, divisor), (Stat.BaseLifeRegenerationRatePerMinute, life));
        Assert.Equal(expected, RageStats.LifeRegenerationPerMinute(get, 1000, 0), 6);
    }

    [Fact]
    public void Regeneration_increases_and_percent_of_life_count_but_a_block_or_Zealots_Oath_stops_it()
    {
        var baseStats = new[]
        {
            (Stat.Regenerate1RagePerXLifeRegeneration, 100), (Stat.BaseLifeRegenerationRatePerMinute, 6000),
            (Stat.LifeRegenerationRatePerMinutePct, 600), (Stat.LifeRegenerationRatePlusPct, 100),
        };
        // (6000 + 1000 * 6) * 2 = 24000 per minute
        Assert.Equal(240, RageStats.LifeRegenerationPerMinute(Stats(baseStats), 1000, 0), 6);
        Assert.Equal(0, RageStats.LifeRegenerationPerMinute(Stats([.. baseStats, (Stat.NoLifeRegeneration, 1)]), 1000, 0));
        Assert.Equal(0, RageStats.LifeRegenerationPerMinute(Stats([.. baseStats, (Stat.KeystoneZealotsOath, 1)]), 1000, 500));
    }

    [Fact]
    public void Suppressed_regeneration_does_not_restore_life_but_still_generates_rage()
    {
        var get = Stats((Stat.Regenerate1RagePerXLifeRegeneration, 90),
            (Stat.BaseLifeRegenerationRatePerMinute, 5400), (Stat.LifeRecoveryFromRegenerationIsNotApplied, 1));
        Assert.Equal(0, PanelStats.LifeRegeneration(get, 1000).Life);
        Assert.DoesNotContain(PanelStats.Recovery(get, 1000, 500), row => row.Stat == Stat.LifeRecoveryPerMinute);
        Assert.Equal(60, RageStats.LifeRegenerationPerMinute(get, 1000, 0), 6);
    }

}

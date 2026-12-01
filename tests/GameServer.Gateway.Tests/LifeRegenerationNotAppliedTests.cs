namespace GameServer.Gateway.Tests;

public class LifeRegenerationNotAppliedTests
{
    static Func<uint, int> Stats(params (uint Stat, int Value)[] values)
    {
        var map = values.ToDictionary(v => v.Stat, v => v.Value);
        return key => map.GetValueOrDefault(key);
    }

    [Theory]
    [InlineData(false, false, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    public void Regeneration_recovers_Life_unless_the_flag_or_Zealots_Oath_stops_it(bool flag, bool oath, bool recovers)
    {
        var get = Stats((Stat.LifeRecoveryFromRegenerationIsNotApplied, flag ? 1 : 0), (Stat.KeystoneZealotsOath, oath ? 1 : 0));
        Assert.Equal(recovers, PanelStats.RegenerationRecoversLife(get));
    }

    [Fact]
    public void The_flag_removes_the_Life_recovery_rows_but_keeps_the_regeneration_rate_for_Rage_and_the_shield_share()
    {
        (uint, int)[] baseStats =
        [
            (Stat.BaseLifeRegenerationRatePerMinute, 6000), (Stat.XPctLifeRegenerationAppliesToEnergyShield, 20),
            (Stat.Regenerate1RagePerXLifeRegeneration, 100),
        ];
        var without = Stats(baseStats);
        var with = Stats([.. baseStats, (Stat.LifeRecoveryFromRegenerationIsNotApplied, 1)]);

        var rows = PanelStats.Recovery(with, 1000, 1000, 1, 500).ToDictionary(r => r.Stat, r => r.Value);
        Assert.DoesNotContain(Stat.TotalLifeRecoveryPerMinuteFromRegeneration, rows.Keys);
        Assert.DoesNotContain(Stat.LifeRecoveryPerMinute, rows.Keys);
        Assert.Contains(PanelStats.Recovery(without, 1000, 1000, 1, 500), r => r is { Stat: Stat.LifeRecoveryPerMinute, Value: > 0 });

        // The gross regeneration, its Energy Shield share and the Rage derived from it do not change.
        Assert.Equal(PanelStats.LifeRegeneration(without, 1000, 500), PanelStats.LifeRegeneration(with, 1000, 500));
        Assert.Equal(RageStats.LifeRegenerationPerMinute(without, 1000, 500), RageStats.LifeRegenerationPerMinute(with, 1000, 500));
        Assert.True(RageStats.LifeRegenerationPerMinute(with, 1000, 500) > 0);
        Assert.True(PanelStats.LifeRegeneration(with, 1000, 500).EnergyShield > 0);
    }

    [Fact]
    public void Blocked_regeneration_still_gives_no_Rage_with_the_flag()
    {
        var get = Stats((Stat.BaseLifeRegenerationRatePerMinute, 6000), (Stat.Regenerate1RagePerXLifeRegeneration, 100),
            (Stat.LifeRecoveryFromRegenerationIsNotApplied, 1), (Stat.NoLifeRegeneration, 1));
        Assert.Equal(0, RageStats.LifeRegenerationPerMinute(get, 1000, 0));
    }
}

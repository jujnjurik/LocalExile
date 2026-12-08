namespace GameServer.Gateway.Tests;

public class FlaskMaximumResistanceTests
{
    // Divination Distillate (legacy): "+N% to all maximum Elemental Resistances" while healing.
    [Fact]
    public void Maximum_elemental_resistances_while_healing_scale_with_flask_effect_and_skip_chaos()
    {
        var local = new Dictionary<uint, int>
        {
            [Stat.LocalUniqueFlaskAdditionalMaximumAllElementalResistancesPctWhileHealing] = 6,
        };
        var sources = UtilityFlasks.DuringEffectSources(local, 1.5);
        Assert.Contains(sources, s => s is { Stat: Stat.BaseMaximumFireDamageResistancePct, Value: 9 });
        Assert.Contains(sources, s => s is { Stat: Stat.BaseMaximumColdDamageResistancePct, Value: 9 });
        Assert.Contains(sources, s => s is { Stat: Stat.BaseMaximumLightningDamageResistancePct, Value: 9 });
        Assert.DoesNotContain(sources, s => s.Stat == Stat.BaseMaximumChaosDamageResistancePct);

        var running = new Flasks.Effects();
        var recovery = new Flasks.Effect(0, 1, 121, 100, 28, 0, 5);
        running.Start(recovery);
        var stats = new UtilityFlasks.RecoveryDuringEffects();
        stats.Start([recovery], sources);
        Assert.Equal(3, stats.Sources(running).Count());
        running.End(_ => true);
        Assert.Empty(stats.Sources(running));
    }
}

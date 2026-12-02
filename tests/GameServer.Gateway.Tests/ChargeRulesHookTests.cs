namespace GameServer.Gateway.Tests;

public class ChargeRulesHookTests
{
    [Fact]
    public void A_module_rule_counts_the_charges_of_its_type_and_leaves_with_its_subscription()
    {
        const uint perPower = Stat.OldDoNotUseManaLeechFromPhysicalDamageWithClawPct, target = Stat.MineLayingSpeedPlusPct;
        Func<uint, int> get = key => key == perPower ? 10 : 0;
        Func<ChargeType, int> held = type => type == ChargeType.Power ? 3 : 5;

        Assert.DoesNotContain(ChargeScaling.Rules, rule => rule.Stat == perPower);
        Assert.Equal(0, ChargeEffects.Expand(get, held, null, ChargeScaling.Rules).GetValueOrDefault(target));
        var subscription = GameEvents.ChargeRules.Add("Game", () => [new ChargeEffects.Rule(perPower, ChargeType.Power, [target])]);
        try
        {
            Assert.Contains(perPower, ChargeScaling.RuleStats);
            Assert.Equal(30, ChargeEffects.Expand(get, held, null, ChargeScaling.Rules).GetValueOrDefault(target));
        }
        finally { subscription.Dispose(); }
        Assert.DoesNotContain(perPower, ChargeScaling.RuleStats);
        Assert.Equal(0, ChargeEffects.Expand(get, held, null, ChargeScaling.Rules).GetValueOrDefault(target));
    }
}

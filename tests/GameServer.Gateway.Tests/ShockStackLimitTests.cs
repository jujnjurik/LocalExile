namespace GameServer.Gateway.Tests;

public sealed class ShockStackLimitTests
{
    static Func<uint, int> Raw(params (string Stat, int Value)[] stats) =>
        stats.GroupBy(s => Stat.Of(s.Stat)).ToDictionary(g => g.Key, g => g.Sum(s => s.Value)).GetValueOrDefault;

    [Fact]
    public void Shock_stack_limit_override_raises_cap_only_when_stacking_is_active()
    {
        Assert.Equal(0, Game.MonsterShockRules(Raw(("shock_stack_limit_override", 65))).StackLimit);
        Assert.Equal(50, Game.MonsterShockRules(Raw(("raider_shocks_you_apply_can_stack_up_to_50_times", 1))).StackLimit);

        var shockRules65 = Game.MonsterShockRules(new Dictionary<uint, int>
        {
            [Stat.RaiderShockMaximumEffectOverridePct] = 2,
            [Stat.RaiderShocksYouApplyCanStackUpTo50Times] = 1,
            [Game.ShockStackLimitOverrideStat] = 65,
        }.GetValueOrDefault);
        Assert.Equal((2, 65), (shockRules65.MagnitudeLimit, shockRules65.StackLimit));

        var stockRules50 = Game.MonsterShockRules(new Dictionary<uint, int>
        {
            [Stat.RaiderShockMaximumEffectOverridePct] = 2,
            [Stat.RaiderShocksYouApplyCanStackUpTo50Times] = 1,
        }.GetValueOrDefault);

        var stackedMonster = new MonsterElementalAilments();
        for (int i = 0; i < 70; i++)
            stackedMonster.WithoutDamage(MonsterElementalAilments.Kind.Shock, 4, now: i * 0.01,
                _ => 0, _ => 0, area: 1, stated: 10, rules: stockRules50);
        Assert.Equal(100, stackedMonster.Magnitude(MonsterElementalAilments.Kind.Shock, 1));

        var expandedMonster = new MonsterElementalAilments();
        for (int i = 0; i < 70; i++)
            expandedMonster.WithoutDamage(MonsterElementalAilments.Kind.Shock, 4, now: i * 0.01,
                _ => 0, _ => 0, area: 1, stated: 10, rules: shockRules65);
        Assert.Equal(130, expandedMonster.Magnitude(MonsterElementalAilments.Kind.Shock, 1));
    }
}

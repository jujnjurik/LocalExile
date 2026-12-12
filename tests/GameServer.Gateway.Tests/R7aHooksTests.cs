using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

[Collection("Gateway")]
public sealed class R7aHooksTests
{
    sealed class Roll(int value) : Random
    {
        public override int Next(int minValue, int maxValue) => maxValue == 100 ? value : minValue;
        public override int Next(int maxValue) => maxValue == 100 ? value : 0;
    }

    [Fact]
    public void Area_rolls_keep_the_stock_multiplier_and_skip_inactive_policies()
    {
        var hit = DamagePacket.Of(DamageType.Physical, 100, 100);
        var stock = HitRollModifiers.From(key => key == Stat.PctChanceToDeal150PctAreaDamagePlusPctFinal ? 30 : 0)
            with { AreaHit = true };
        Assert.Equal(150, stock.RollOutgoingHit(hit, new Roll(29)).MinTotal);
        Assert.Equal(100, stock.RollOutgoingHit(hit, new Roll(30)).MinTotal);
        var stats = new Dictionary<uint, int> { [PassiveBuffAuras.AreaRollChance] = 37, [PassiveBuffAuras.AreaRollMore] = 21 };
        var policy = HitRollModifiers.From(stats);
        Assert.Equal(100, policy.RollOutgoingHit(hit, new Roll(0)).MinTotal);
        var area = policy.ForSkill(_ => 0, spell: true, area: true);
        Assert.Equal(121, area.RollOutgoingHit(hit, new Roll(36)).MinTotal, 6);
        Assert.Equal(100, area.RollOutgoingHit(hit, new Roll(37)).MinTotal);
        var actual = new Random(91);
        var expected = new Random(91);
        stock.RollOutgoingHit(hit, actual);
        expected.Next(0, 100);
        default(HitRollModifiers).RollOutgoingHit(hit, expected);
        Assert.Equal(expected.Next(), actual.Next());
    }

    [Fact]
    public void Mine_roll_is_independent_of_swift_assembly_and_never_consumed_for_traps_or_zero_chance()
    {
        int Get(uint key) => key == Stat.ChanceToPlaceAnAdditionalMinePct ? 31 :
            key == Stat.SupportAdditionalTrapMinePctChanceFor2AdditionalTrapMine ? 100 : 0;
        Assert.Equal(3, Game.RollPlacementExtras(Get, true, new Roll(30)));
        Assert.Equal(2, Game.RollPlacementExtras(Get, true, new Roll(31)));
        foreach (bool mine in new[] { false, true })
        {
            int Read(uint key) => mine && key == Stat.ChanceToPlaceAnAdditionalMinePct ? 0 : Get(key);
            var expected = new Random(17);
            var actual = new Random(17);
            Assert.Equal(Game.SwiftAssemblyExtra(Read, expected), Game.RollPlacementExtras(Read, mine, actual));
            Assert.Equal(expected.Next(), actual.Next());
        }
    }
}

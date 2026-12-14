using GameServer.Core.Protocol.Instance;

namespace GameServer.Gateway.Tests;

public sealed class ChargeRulesTests
{
    sealed class FixedRoll(int value) : Random
    {
        public int Calls { get; private set; }
        public override int Next(int maxValue)
        {
            Assert.Equal(100, maxValue);
            Calls++;
            return value;
        }
    }

    [Fact]
    public void GainFrenzyAndPowerOnKillUsesOneRollForBothCharges()
    {
        int Actor(uint stat) => stat == Stat.GainFrenzyAndPowerChargeOnKillPct ? 15 : 0;
        int Skill(uint stat) => stat == Stat.GainFrenzyAndPowerChargeOnKillPct ? 5 : 0;
        var session = new ChargeSession();
        session.Observe(Actor);

        var noneRng = new FixedRoll(0);
        session.Admit(1, [new ChargeEvent.Kill(MonsterRarity.Normal)], _ => 0, () => default, alive: true, noneRng);
        Assert.Equal(0, noneRng.Calls);

        var hitRng = new FixedRoll(19);
        session.Admit(2, [new ChargeEvent.Kill(MonsterRarity.Normal, Skill: Skill)], Actor, () => default, alive: true, hitRng);
        Assert.Equal(1, hitRng.Calls);
        Assert.Equal(1, session.Effective(ChargeType.Frenzy));
        Assert.Equal(1, session.Effective(ChargeType.Power));
        Assert.Equal(0, session.Effective(ChargeType.Endurance));

        session.Die();
        var missRng = new FixedRoll(20);
        session.Admit(3, [new ChargeEvent.Kill(MonsterRarity.Normal, Skill: Skill)], Actor, () => default, alive: true, missRng);
        Assert.Equal(1, missRng.Calls);
        Assert.Equal(0, session.Effective(ChargeType.Frenzy));
        Assert.Equal(0, session.Effective(ChargeType.Power));
    }
}

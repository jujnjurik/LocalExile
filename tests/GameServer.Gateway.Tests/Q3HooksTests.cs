using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

[Collection("Gateway")]
public sealed class Q3HooksTests
{
    [Fact]
    public void Mixed_roster_recalculates_at_boundary_death_and_expiration()
    {
        using var fixture = new Q1HooksTests.Fixture(new Q1HooksTests.TestClock());
        var p = fixture.Player;
        p.Walk.Teleport(100, 100, 10);
        var stats = new Dictionary<uint, int> { [PassiveBuffAuras.GuardianMore] = 15, [PassiveBuffAuras.GuardianThreshold] = 5 };
        Game.GuardianGrant Read(double now = 10) => Game.GuardianAt(p, (100, 100), now, stats);
        Assert.Equal(default, Read());
        var ally = new Player(p.Layout, 1, 2) { Instance = p.Instance, PlayerLife = 100, Connection = { PlayerSent = true } };
        ally.Walk.Teleport(140, 100, 10);
        p.Instance.Presence.AddPlayer(ally);
        Assert.Equal(15, Read().More);
        ally.Walk.Teleport(141, 100, 10);
        Assert.Equal(default, Read());
        ally.Walk.Teleport(120, 100, 10);
        var body = new SpawnedMonster("ally", new(120, 100, 0), 0, 0, 100) { Hostile = false, Life = 100, ObjectId = 3 };
        p.Area.Monsters[3] = body;
        p.Minions.Add(new(3, body, "RaiseZombie", "Zombie") { Until = 20 });
        for (uint i = 4; i <= 6; i++) p.Totems.Place(new(i, 1, (110, 100), 100, 15, null), 5, 10);
        Assert.Equal(5, Game.GuardianAllies(p, 10));
        Assert.True(Read().Onslaught);
        Assert.Equal(default, Game.GuardianAt(p, (141, 100), 10, stats));
        Assert.Equal(default, Game.GuardianAt(p, (100, 100), 10, new Dictionary<uint, int>()));
        body.Life = 0;
        Assert.False(Read().Onslaught);
        body.Life = 100;
        Assert.True(Read().Onslaught);
        ally.PlayerLife = 0;
        Assert.False(Read().Onslaught);
        Assert.Equal(15, Read(15).More);
        Assert.Equal(default, Read(20));
    }

    [Fact]
    public void Overlapping_grants_use_strongest_and_preserve_unrelated_stats()
    {
        var first = new Game.GuardianGrant(30, 50, 15, true, 1);
        var grant = first.Merge(first).Merge(new(0, 0, 0, false, 3));
        Assert.Equal(first with { Reduction = 3 }, grant);
        var values = new Dictionary<uint, int> { [Stat.AttackSpeedPlusPct] = 7 };
        Assert.Equal(1, DamageStats.CrusadeMore(key => values.GetValueOrDefault(key)));
        grant.Apply(values, false);
        Assert.Equal(37, values[Stat.AttackSpeedPlusPct]);
        Assert.Equal(30, values[Stat.BaseCastSpeedPlusPct]);
        Assert.Equal(30, values[Stat.BaseMovementVelocityPlusPct]);
        Assert.Equal(50, values[Stat.BaseSkillAreaOfEffectPlusPct]);
        Assert.Equal(3, values[Stat.BaseAdditionalPhysicalDamageReductionPct]);
        Assert.Equal(1.15, DamageStats.SkillDotMore(DamageType.Fire, key => values.GetValueOrDefault(key)), 6);
        Assert.Equal(1.15, DamageStats.CrusadeMore(key => values.GetValueOrDefault(key)), 6);
    }

    [Fact]
    public void Regen_window_is_one_second_every_four()
    {
        Assert.Equal(0, Game.PeriodicRegenSeconds(4));
        Assert.Equal(0.5, Game.PeriodicRegenSeconds(4.5));
        Assert.Equal(1, Game.PeriodicRegenSeconds(5));
        Assert.Equal(1, Game.PeriodicRegenSeconds(8));
        Assert.Equal(2, Game.PeriodicRegenSeconds(9));
    }
}

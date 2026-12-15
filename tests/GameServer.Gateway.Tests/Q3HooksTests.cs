using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

[Collection("Gateway")]
public sealed class Q3HooksTests
{
    sealed class NoCrit : Random
    {
        public override int Next(int maxValue) => maxValue - 1;
    }

    [Theory]
    [InlineData(41, 41, 0, 0)]
    [InlineData(41, 39, 3, 30)]
    [InlineData(39, 41, 3, 0)]
    [InlineData(39, 39, 2, 30)]
    [InlineData(41, 39, 4, 50)]
    [InlineData(39, 39, 3, 50)]
    [InlineData(39, 41, 4, 0)]
    public Task Allied_totem_cast_and_hit_follow_its_own_position(int ownerX, int proxyX, int others, int speed) =>
        CheckTotemHit(ownerX, proxyX, others, speed, brand: false);

    [Theory]
    [InlineData(41, 39)]
    [InlineData(39, 41)]
    public Task Allied_brand_hit_uses_totem_position_for_crusade(int ownerX, int proxyX) =>
        CheckTotemHit(ownerX, proxyX, 3, proxyX <= 40 ? 30 : 0, brand: true);

    static async Task CheckTotemHit(int ownerX, int proxyX, int others, int speed, bool brand)
    {
        using var fixture = new Q1HooksTests.Fixture(new(), new NoCrit());
        var p = fixture.Player;
        ushort skill = fixture.Equip((brand ? "Storm Brand" : "Ice Nova", 1)).Single();
        var guardian = new Player(p.Layout, 1, 2)
        {
            Instance = p.Instance, PlayerLife = 100, Connection = { PlayerSent = true }, LeagueModule = p.LeagueModule,
        };
        guardian.Character.Name = "Guardian" + Guid.NewGuid().ToString("N");
        guardian.Clock.Start();
        p.Instance.AddPlayer(p);
        p.Instance.AddPlayer(guardian);
        double now = Game.AreaTime(p);
        guardian.Walk.Teleport(100, 100, now);
        p.Walk.Teleport(100 + ownerX, 100, now);
        using var source = GameEvents.PlayerStatSources.Add("Game", (player, stats) =>
        {
            var copy = new Dictionary<uint, int>(stats);
            copy[Stat.SpellMinimumAddedLightningDamage] = copy[Stat.SpellMaximumAddedLightningDamage] = 10000;
            return copy;
        });
        using var installed = Game.InstallAscendancyBuffs();
        var proxy = new TotemState.Totem(10, skill, (100 + proxyX, 100), 100, now + 30, null);
        p.Totems.Place(proxy, 5, now);
        for (uint i = 0; i < others; i++)
            guardian.Totems.Place(new(20 + i, skill, (110, 100), 100, now + 30, null), 5, now);
        // Peer grants read the passive source cache before per-player stat events.
        Game.PlayerStatValues(guardian);
        var passives = guardian.StatSourcesCache!.Sources;
        passives[PassiveBuffAuras.GuardianSpeed] = 30;
        passives[PassiveBuffAuras.GuardianMore] = 15;
        passives[PassiveBuffAuras.GuardianThreshold] = 5;
        Assert.Equal(30, Game.GuardianAt(p, (139, 100), now).Speed);
        Game.StepGuardian(p, now);
        Assert.Equal(ownerX <= 40 ? 30 : 0, Game.GuardianAt(p, p.Walk.Position(now), now).Speed);
        var gem = Game.SupportedSkill(p, skill);
        var expected = SpellCastTiming.ForSkill(Program.Skills, gem.Effect, speed)!.Value.DurationMilliseconds;
        Assert.Equal(expected!.Value / 1000d, Game.TotemCastSeconds(p, skill, proxy.At)!.Value, 4);
        var target = new SpawnedMonster("target", new(140, 100, 0), 0, 0, 100000)
            { ObjectId = 99, Hostile = true, Life = 100000, NoRewards = true };
        p.Area.Monsters[99] = target;
        p.Area.Grid.Set(new(99), (140, 100));
        var session = Game.ProjectilesFor(p);
        try
        {
            if (brand)
            {
                var stats = Game.CharacterPlayerStats(p);
                Game.DealBrandSpellHitLocked(p, skill, gem, stats, Game.BrandHitMultipliers(p, stats, gem),
                    99, target, now, 1, 1, totem: proxy);
            }
            else Game.ReleaseTotemNova(p, session, proxy, 30, 1);
            var inputs = Game.SupportedHitInputsFor(p, skill, area: brand ? null : true, totem: true)!;
            int Base(uint key) => key == PassiveBuffAuras.CrusadeDamage ? 0 : inputs.Get(key);
            var range = Game.SupportedHitFrom(inputs with { Get = Base }, suppress: false).Scale(proxyX <= 40 ? 1.15 : 1);
            Assert.True(range.MinTotal > 100);
            Assert.InRange(100000 - (long)target.Life, Math.Floor(range.MinTotal), Math.Ceiling(range.MaxTotal));
        }
        finally { session.Invalidate(); await session.OutputCompleted; }
    }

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

using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

// #90 part 3a (R5-A): the fork hooks behind Determined Survivor, Hinekora, Shaper of Storms and Shaper of Winter.
// Each one keeps the stock number when its server-only stat is absent and applies the league number when it is set.
public sealed class R5aHooksTests
{
    static Func<uint, int> With(params (uint Stat, int Value)[] stats) =>
        name => stats.Where(s => s.Stat == name).Sum(s => s.Value);

    static DamagePacket Taken(DamageType type, double amount) => DamagePacket.Of(type, amount, amount);

    [Fact]
    public void Dual_wield_inherent_bonuses_are_stock_doubled_or_league_tripled()
    {
        var dual = new WeaponProfile(false, true, false, false, false);
        var claws = new WeaponProfile(false, true, false, false, true);
        var single = new WeaponProfile(false, false, false, false, false);
        Assert.Equal(1, Game.DualWieldInherentMultiplier(With()));
        Assert.Equal(2, Game.DualWieldInherentMultiplier(With((Stat.DualWieldInherentBonusesAreDoubled, 1))));
        Assert.Equal(3, Game.DualWieldInherentMultiplier(With((Stat.DualWieldInherentBonusesAreDoubled, 3))));
        // Another stock source stacking with the node still caps at triple.
        Assert.Equal(3, Game.DualWieldInherentMultiplier(With((Stat.DualWieldInherentBonusesAreDoubled, 4))));

        Assert.Equal(10, Game.InherentAttackSpeedMore(dual, With()));
        Assert.Equal(20, Game.InherentAttackSpeedMore(dual, With((Stat.DualWieldInherentBonusesAreDoubled, 1))));
        Assert.Equal(30, Game.InherentAttackSpeedMore(dual, With((Stat.DualWieldInherentBonusesAreDoubled, 3))));
        Assert.Equal(0, Game.InherentAttackSpeedMore(single, With((Stat.DualWieldInherentBonusesAreDoubled, 3))));
        // The claw doubling stays separate: 20 alone, never below the tripled value.
        var clawDouble = (Stat.DualWieldInherentAttackSpeedIsDoubledWhileDualWieldingClaws, 1);
        Assert.Equal(20, Game.InherentAttackSpeedMore(claws, With(clawDouble)));
        Assert.Equal(30, Game.InherentAttackSpeedMore(claws, With(clawDouble, (Stat.DualWieldInherentBonusesAreDoubled, 3))));
        Assert.Equal(10, Game.InherentAttackSpeedMore(dual, With(clawDouble)));

        static Dictionary<uint, int> Dict(params (uint Stat, int Value)[] stats) =>
            stats.GroupBy(s => s.Stat).ToDictionary(g => g.Key, g => g.Sum(s => s.Value));
        Assert.Equal(20, Game.PassiveBonus(Dict(), dual, default).BlockChance);
        Assert.Equal(40, Game.PassiveBonus(Dict((Stat.DualWieldInherentBonusesAreDoubled, 1)), dual, default).BlockChance);
        Assert.Equal(60, Game.PassiveBonus(Dict((Stat.DualWieldInherentBonusesAreDoubled, 3)), dual, default).BlockChance);
        Assert.Equal(0, Game.PassiveBonus(Dict((Stat.DualWieldInherentBonusesAreDoubled, 3),
            (Stat.NoInherentChanceToBlockWhileDualWielding, 1)), dual, default).BlockChance);
    }

    [Fact]
    public void Hinekora_fire_share_is_stock_500_or_the_override()
    {
        Assert.Equal(500, Game.HinekoraLifePercent(With()));
        Assert.Equal(25, Game.HinekoraLifePercent(With((Game.HinekoraExplosionLifePctOverrideStat, 25))));
    }

    [Fact]
    public async Task Hinekora_override_explodes_player_and_totem_kills_for_a_quarter_of_life()
    {
        using var fixture = new TriggeredSummonTests.Fixture();
        var player = fixture.Player;
        player.Walk.Teleport(100, 100, 1);
        using (GameEvents.PlayerStatSources.Add("Game", (owner, v) =>
        {
            if (ReferenceEquals(owner, player))
                v[Stat.ExplodeEnemiesFor500PctLifeAsFireOnKillPctChance] = 100;
            return v;
        }))
        {
            var stockCorpse = new SpawnedMonster("s-corpse", new(110, 100, 0), 1, 0, 1000) { Hostile = true, Dead = true, Life = 0 };
            var stockTarget = new SpawnedMonster("s-target", new(115, 100, 0), 1, 0, 10_000) { Hostile = true };
            player.Area.Monsters[0xD000] = stockCorpse;
            player.Area.Monsters[0xD010] = stockTarget;
            Assert.True(await Game.ExplodeOnKill(player, 0xD000, stockCorpse, (110, 100)));
            Assert.Equal(10_000u - 5_000u, stockTarget.Life);
        }
        using (GameEvents.PlayerStatSources.Add("Game", (owner, v) =>
        {
            if (ReferenceEquals(owner, player))
            {
                v[Stat.ExplodeEnemiesFor500PctLifeAsFireOnKillPctChance] = 100;
                v[Game.HinekoraExplosionLifePctOverrideStat] = 25;
            }
            return v;
        }))
        {
            var corpse = new SpawnedMonster("p-corpse", new(110, 100, 0), 1, 0, 1000) { Hostile = true, Dead = true, Life = 0 };
            var target = new SpawnedMonster("p-target", new(115, 100, 0), 1, 0, 10_000) { Hostile = true };
            player.Area.Monsters[0xD001] = corpse;
            player.Area.Monsters[0xD002] = target;
            Assert.True(await Game.ExplodeOnKill(player, 0xD001, corpse, (110, 100)));
            Assert.Equal(10_000u - 250u, target.Life);

            var totemCorpse = new SpawnedMonster("t-corpse", new(110, 100, 0), 1, 0, 1000) { Hostile = true, Dead = true, Life = 0 };
            var totemTarget = new SpawnedMonster("t-target", new(115, 100, 0), 1, 0, 10_000) { Hostile = true };
            player.Area.Monsters[0xD003] = totemCorpse;
            player.Area.Monsters[0xD004] = totemTarget;
            Game.TotemKillLocked(totemCorpse, 0);
            Assert.True(await Game.ExplodeOnKill(player, 0xD003, totemCorpse, (110, 100), totemOnly: true));
            Assert.Equal(10_000u - 250u, totemTarget.Life);
        }
    }

    // A monster with a threshold of 100: a hit dealing 10 of it gives floor(50 × 0.1^0.4) = 19 base effect.
    static double Magnitude(MonsterElementalAilments.Kind kind, DamagePacket damage, Func<uint, int> attacker) =>
        new MonsterElementalAilments().Inflict(damage, true, 100, 0, attacker, With(), new Random(1))
            .SingleOrDefault(e => e.Kind == kind)?.Magnitude ?? 0;

    [Fact]
    public void Lightning_ailment_more_scales_shock_with_the_increased_and_before_the_cap_and_leaves_cold_alone()
    {
        var lightning = Taken(DamageType.Lightning, 10);
        var more = (MonsterElementalAilments.LightningAilmentEffectMoreStat, 35);
        Assert.Equal(19, Magnitude(MonsterElementalAilments.Kind.Shock, lightning, With()));
        Assert.Equal(26, Magnitude(MonsterElementalAilments.Kind.Shock, lightning, With(more)));   // floor(19.905 × 1.35)
        // Alongside the increased effect (+50%): ×1.5 × 1.35 together, not 1.85.
        var increased = (Stat.Of("virtual_shock_effect_+%"), 50);
        double both = Magnitude(MonsterElementalAilments.Kind.Shock, lightning, With(increased, more));
        Assert.Equal(Math.Floor(50 * Math.Pow(.1, .4) * 1.5 * 1.35), both);
        // Before the cap: a large hit stays at the shock cap of 50.
        Assert.Equal(50, Magnitude(MonsterElementalAilments.Kind.Shock, Taken(DamageType.Lightning, 100), With(more)));
        // The lightning stat does not touch Chill.
        var cold = Taken(DamageType.Cold, 10);
        Assert.Equal(Magnitude(MonsterElementalAilments.Kind.Chill, cold, With()),
            Magnitude(MonsterElementalAilments.Kind.Chill, cold, With(more)));
        // No-hit Shock (ground, block, ShockOnKill) also receives the 35% more multiplier.
        var noHitStock = new MonsterElementalAilments();
        noHitStock.WithoutDamage(MonsterElementalAilments.Kind.Shock, 2, 0, With(), With());
        var noHitMore = new MonsterElementalAilments();
        noHitMore.WithoutDamage(MonsterElementalAilments.Kind.Shock, 2, 0, With(more), With());
        Assert.Equal(15, noHitStock.Magnitude(MonsterElementalAilments.Kind.Shock, 0));
        Assert.Equal(20, noHitMore.Magnitude(MonsterElementalAilments.Kind.Shock, 0));
    }

    [Fact]
    public void Cold_ailment_more_scales_chill_and_brittle_from_hits_but_not_freeze_or_lightning()
    {
        var cold = Taken(DamageType.Cold, 10);
        var more = (MonsterElementalAilments.ColdHitAilmentEffectMoreStat, 50);
        double stock = Magnitude(MonsterElementalAilments.Kind.Chill, cold, With());
        Assert.Equal(19, stock);
        Assert.Equal(Math.Floor(50 * Math.Pow(.1, .4) * 1.5), Magnitude(MonsterElementalAilments.Kind.Chill, cold, With(more)));
        // Freeze magnitude (fixed 100) and duration are the same with and without it.
        var freezeStock = new MonsterElementalAilments().Inflict(cold, true, 100, 0, With((Stat.AllDamageCanFreeze, 1)), With(), new Random(1))
            .Single(e => e.Kind == MonsterElementalAilments.Kind.Freeze);
        var freezeMore = new MonsterElementalAilments().Inflict(cold, true, 100, 0, With((Stat.AllDamageCanFreeze, 1), more), With(), new Random(1))
            .Single(e => e.Kind == MonsterElementalAilments.Kind.Freeze);
        Assert.Equal((freezeStock.Magnitude, freezeStock.Until), (freezeMore.Magnitude, freezeMore.Until));
        // No effect on Shock.
        var lightning = Taken(DamageType.Lightning, 10);
        Assert.Equal(Magnitude(MonsterElementalAilments.Kind.Shock, lightning, With()),
            Magnitude(MonsterElementalAilments.Kind.Shock, lightning, With(more)));
        // A chill from no hit (ground, block) ignores it.
        var plain = new MonsterElementalAilments();
        plain.WithoutDamage(MonsterElementalAilments.Kind.Chill, 2, 0, With(more), With());
        var plainStock = new MonsterElementalAilments();
        plainStock.WithoutDamage(MonsterElementalAilments.Kind.Chill, 2, 0, With(), With());
        Assert.Equal(plainStock.Magnitude(MonsterElementalAilments.Kind.Chill, 0), plain.Magnitude(MonsterElementalAilments.Kind.Chill, 0));
    }

    [Fact]
    public void Sap_follows_lightning_more_and_brittle_follows_cold_more_only_from_hits()
    {
        var m = new SpawnedMonster("m", new(105, 100, 0), 0, 0, 100);
        List<(Game.AlternateAilment A, RuleAilments.Instance Instance)> Hit(DamagePacket d, Func<uint, int> attacker)
        {
            m = new SpawnedMonster("m", new(105, 100, 0), 0, 0, 100);
            return Game.AlternateAilmentsOnHitLocked(m, d, false, 0, attacker, new Random(1));
        }
        var sapChance = (Stat.ChanceToInflictSappedPct, 100);
        var brittleChance = (Stat.ChanceToInflictFrostburnPct, 100);
        double Sap(params (uint, int)[] s) => Hit(Taken(DamageType.Lightning, 10), With(s)).Single().Instance.Magnitude;
        double Brittle(params (uint, int)[] s) => Hit(Taken(DamageType.Cold, 10), With(s)).Single().Instance.Magnitude;
        Assert.Equal(13, Sap(sapChance));
        Assert.Equal(Math.Floor(100d / 3 * Math.Pow(.1, .4) * 1.35), Sap(sapChance, (MonsterElementalAilments.LightningAilmentEffectMoreStat, 35)));
        Assert.Equal(13, Sap(sapChance, (MonsterElementalAilments.ColdHitAilmentEffectMoreStat, 50)));
        double brittle = Brittle(brittleChance);
        Assert.Equal(398, brittle);
        Assert.Equal(Math.Floor(1000 * Math.Pow(.1, .4) * 1.5), Brittle(brittleChance, (MonsterElementalAilments.ColdHitAilmentEffectMoreStat, 50)));
        Assert.True(Brittle(brittleChance, (MonsterElementalAilments.ColdHitAilmentEffectMoreStat, 50)) > brittle);
        Assert.Equal(brittle, Brittle(brittleChance, (MonsterElementalAilments.LightningAilmentEffectMoreStat, 35)));
        // From no hit (block): Sap is lightning more, Brittle is untouched.
        var store = new RuleAilments();
        Assert.Equal(6, Game.AlternateAilmentWithoutHit(store, Game.AlternateKind.Sap, 0, With(), With())!.Magnitude);
        Assert.Equal(8, Game.AlternateAilmentWithoutHit(new RuleAilments(), Game.AlternateKind.Sap, 0,
            With((MonsterElementalAilments.LightningAilmentEffectMoreStat, 35)), With())!.Magnitude);   // floor(6 × 1.35)
        Assert.Equal(Game.AlternateAilmentWithoutHit(new RuleAilments(), Game.AlternateKind.Brittle, 0, With(), With())!.Magnitude,
            Game.AlternateAilmentWithoutHit(new RuleAilments(), Game.AlternateKind.Brittle, 0,
                With((MonsterElementalAilments.ColdHitAilmentEffectMoreStat, 50)), With())!.Magnitude);
    }
}

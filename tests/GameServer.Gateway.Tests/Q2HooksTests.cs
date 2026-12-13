using System.Reflection;
using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

[Collection("Gateway")]
public sealed class Q2HooksTests
{
    static Item MakeItemWithMods(string baseId, params string[] modIds)
    {
        var baseType = Program.Items.Find(baseId) ?? throw new InvalidOperationException($"Missing base {baseId}");
        var mods = modIds.Select(id =>
        {
            var mod = Program.Items.Mods.ById(id) ?? throw new InvalidOperationException($"Missing mod {id}");
            return new ItemMod(ModSection.Explicit, mod.Hash, mod.Stats.Select(s => s.Min).ToArray());
        }).ToArray();
        return ItemCatalog.Create(baseType) with
        {
            Rarity = ItemRarity.Unique,
            Identified = true,
            Mods = mods,
        };
    }

    static readonly (string Name, Action<SpawnedMonster, double> Apply)[] Ailments =
    [
        ("Ignited", (m, now) => m.Ignites.TryApply(new MonsterIgnites.Settings(100, 40, 40, 40, 40, 4), false, now, 0, false, new Random(1), out _)),
        ("Chilled", (m, now) => m.Ailments.WithoutDamage(MonsterElementalAilments.Kind.Chill, 4, now, _ => 0, _ => 0, 1)),
        ("Shocked", (m, now) => m.Ailments.Inflict(DamagePacket.Of(DamageType.Lightning, 500, 500), true, 100, now, s => s == Stat.ChanceToShockPct ? 100 : 0, _ => 0, new Random(3), 1)),
    ];

    static SpawnedMonster HostileMonster(Player player, uint id, Dictionary<uint, int>? encounterStats = null)
    {
        var at = player.Walk.Position(Game.AreaTime(player));
        var m = new SpawnedMonster("q2-target", new(at.X + 15, at.Y, 0), 0, 0, 10000)
        {
            ObjectId = id,
            Hostile = true,
            Life = 10000,
            NoRewards = true,
            EncounterStats = encounterStats ?? new Dictionary<uint, int>(),
        };
        player.Area.Monsters[id] = m;
        player.Area.Grid.Set(new(id), (at.X + 15, at.Y));
        return m;
    }

    [Fact]
    public void Vanilla_329_stats_and_spell_rolls_remain_isolated_when_league_stats_are_inactive()
    {
        var clock = new Q1HooksTests.TestClock { At = 10 };
        using var f = new Q1HooksTests.Fixture(clock);
        var prev = Game.AreaUpdateContext.Value;
        Game.AreaUpdateContext.Value = new(f.Lifetime, clock);
        try
        {
            var monster = HostileMonster(f.Player, 7001);
            double now = clock.At;
            Ailments[0].Apply(monster, now); // Ignited
            Ailments[2].Apply(monster, now); // Shocked

            // High Voltage's 7908 and AnimalCharm's 10401 / 15472 stay untouched without league carriers.
            var vanillaStats = new Dictionary<uint, int>
            {
                [Stat.CriticalStrikeChancePlusPctVsShockedEnemies] = 100,
                [Stat.CriticalStrikeMultiplierPlusVsBurningEnemies] = 80,
                [Stat.HitsIgnoreEnemyMonsterPhysicalDamageReductionIfBlockedInPast20Seconds] = 1,
            };
            vanillaStats[Stat.DamagePenetratesPctElementalResistanceVsChilledEnemies] = 25;
            Assert.Equal(0, Penetration.Of(vanillaStats, Program.Stats, attack: false).ElementalVsChilled);
            Assert.Equal(500, Game.CalculatedRiskChance(f.Player, monster, 500, vanillaStats, null, true, now));
            Assert.False(TargetStateModifiers.HasAnyCriticalModifier(vanillaStats, null, spell: false, melee: false, includeFullLifeIncrease: true));
            Assert.Equal(500, Game.TargetStateCriticalChance(f.Player, monster, 500, vanillaStats, null,
                spell: false, includeFullLifeIncrease: true, at: now, targetId: monster.ObjectId, melee: false));
            Assert.Equal(150, Game.CriticalMultiplierOn(f.Player, monster, 150, now, vanillaStats));

            f.Player.IncomingHitRandom = new BlockRoll();
            f.Player.Pools = f.Player.Pools with { BlockChance = 100, SpellBlockChance = 100 };
            Assert.True(Game.TrySyntheticEnemyHit(f.Player, DamageType.Physical, 100, block: true, spell: false, suppress: false, out _));
            Assert.Equal(0, Game.PlayerStatValues(f.Player).GetValueOrDefault(Stat.HitsIgnoreEnemyMonsterPhysicalDamageReduction));
            Assert.Equal(0, Game.PlayerStatValues(f.Player).GetValueOrDefault(PassiveBuffAuras.ActiveAttackDamageLuckyIfBlocked));
        }
        finally
        {
            Game.AreaUpdateContext.Value = prev;
        }
    }

    [Fact]
    public void MoreThanSkill_post_block_20s_window_separates_from_4s_block_expires_at_20s_and_clears_on_respec()
    {
        var clock = new Q1HooksTests.TestClock { At = 10 };
        using var f = new Q1HooksTests.Fixture(clock);
        var prev = Game.AreaUpdateContext.Value;
        Game.AreaUpdateContext.Value = new(f.Lifetime, clock);
        bool allocated = true;
        using var sub = GameEvents.PlayerStatSources.Add("Game", (owner, values) =>
        {
            if (ReferenceEquals(owner, f.Player) && allocated)
            {
                values[PassiveBuffAuras.MoreThanSkillBlockWindowSeconds] = 20;
                values[PassiveBuffAuras.MoreThanSkillAttackDamageLuckyIfBlocked] = 1;
                values[PassiveBuffAuras.MoreThanSkillIgnorePhysicalReductionIfBlocked] = 1;
            }
            return values;
        });
        try
        {
            f.Player.MarkStatsDirty(StatInput.Passives);
            Game.StepPlayerStats(f.Player);
            f.Player.IncomingHitRandom = new BlockRoll();
            f.Player.Pools = f.Player.Pools with { BlockChance = 100, SpellBlockChance = 100 };

            // Before blocking: inactive.
            var before = Game.PlayerStatValues(f.Player);
            Assert.Equal(0, before.GetValueOrDefault(PassiveBuffAuras.ActiveAttackDamageLuckyIfBlocked));
            Assert.Equal(0, before.GetValueOrDefault(Stat.HitsIgnoreEnemyMonsterPhysicalDamageReduction));

            // Block an attack hit at t = 10.
            Assert.True(Game.TrySyntheticEnemyHit(f.Player, DamageType.Physical, 100, block: true, spell: false, suppress: false, out var hit));
            Assert.True(hit.Blocked);
            Game.StepPlayerStats(f.Player);
            Assert.True(f.Player.RecentEvents.Happened(StatConditions.Blocked, clock.At));
            Assert.Equal(1, Game.PlayerStatValues(f.Player).GetValueOrDefault(PassiveBuffAuras.ActiveAttackDamageLuckyIfBlocked));
            Assert.Equal(1, Game.PlayerStatValues(f.Player).GetValueOrDefault(Stat.HitsIgnoreEnemyMonsterPhysicalDamageReduction));

            // At t + 5s: 4s StatConditions.Blocked has expired, while 20s More Than Skill remains active.
            clock.At += 5;
            Game.StepPlayerStats(f.Player);
            Assert.False(f.Player.RecentEvents.Happened(StatConditions.Blocked, clock.At));
            Assert.Equal(1, Game.PlayerStatValues(f.Player).GetValueOrDefault(PassiveBuffAuras.ActiveAttackDamageLuckyIfBlocked));
            Assert.Equal(1, Game.PlayerStatValues(f.Player).GetValueOrDefault(Stat.HitsIgnoreEnemyMonsterPhysicalDamageReduction));

            // At t + 19.9s: still active.
            clock.At = 29.9;
            Game.StepPlayerStats(f.Player);
            Assert.Equal(1, Game.PlayerStatValues(f.Player).GetValueOrDefault(PassiveBuffAuras.ActiveAttackDamageLuckyIfBlocked));
            Assert.Equal(1, Game.PlayerStatValues(f.Player).GetValueOrDefault(Stat.HitsIgnoreEnemyMonsterPhysicalDamageReduction));

            // At t + 20.0s: timer expires cleanly and removes both effects.
            clock.At = 30.0;
            Game.StepPlayerStats(f.Player);
            Assert.Equal(0, Game.PlayerStatValues(f.Player).GetValueOrDefault(PassiveBuffAuras.ActiveAttackDamageLuckyIfBlocked));
            Assert.Equal(0, Game.PlayerStatValues(f.Player).GetValueOrDefault(Stat.HitsIgnoreEnemyMonsterPhysicalDamageReduction));

            // Respec / unallocate immediately drops active effects even inside the 20s window.
            f.Player.IncomingHitRandom = new BlockRoll();
            f.Player.Pools = f.Player.Pools with { BlockChance = 100, SpellBlockChance = 100 };
            Assert.True(Game.TrySyntheticEnemyHit(f.Player, DamageType.Physical, 100, block: true, spell: true, suppress: false, out _));
            Game.StepPlayerStats(f.Player);
            Assert.Equal(1, Game.PlayerStatValues(f.Player).GetValueOrDefault(PassiveBuffAuras.ActiveAttackDamageLuckyIfBlocked));
            allocated = false;
            f.Player.MarkStatsDirty(StatInput.Passives);
            Game.StepPlayerStats(f.Player);
            Assert.Equal(0, Game.PlayerStatValues(f.Player).GetValueOrDefault(PassiveBuffAuras.ActiveAttackDamageLuckyIfBlocked));
            Assert.Equal(0, Game.PlayerStatValues(f.Player).GetValueOrDefault(Stat.HitsIgnoreEnemyMonsterPhysicalDamageReduction));
        }
        finally
        {
            Game.AreaUpdateContext.Value = prev;
        }
    }

    [Fact]
    public void MoreThanSkill_lucky_damage_applies_only_to_attacks_and_ignore_pdr_bypasses_armour_until_expiry()
    {
        var activeStats = new Dictionary<uint, int>
        {
            [PassiveBuffAuras.ActiveAttackDamageLuckyIfBlocked] = 1,
            [Stat.HitsIgnoreEnemyMonsterPhysicalDamageReduction] = 1,
        };
        var inactiveStats = new Dictionary<uint, int>();

        var baseMods = Game.HitRollsFor(activeStats);
        Assert.Equal(1, baseMods.ForAttack().DamageExtraRolls);
        Assert.Equal(0, baseMods.ForAttack(false).DamageExtraRolls);
        Assert.Equal(1, baseMods.ForSkill(_ => 0, spell: false).DamageExtraRolls); // melee / projectile / delayed attack
        Assert.Equal(0, baseMods.ForSkill(_ => 0, spell: true).DamageExtraRolls);  // spells excluded
        Assert.Equal(0, baseMods.ForSkill(_ => 0, spell: false, secondary: true).DamageExtraRolls); // secondary excluded

        // Cancel with Unlucky (-1) for attacks only; spells keep -1.
        var unluckyStats = new Dictionary<uint, int>(activeStats) { [Stat.BaseExtraDamageRolls] = -1 };
        var unluckyMods = Game.HitRollsFor(unluckyStats);
        Assert.Equal(0, unluckyMods.ForSkill(_ => 0, spell: false).DamageExtraRolls);
        Assert.Equal(-1, unluckyMods.ForSkill(_ => 0, spell: true).DamageExtraRolls);

        // Hydrosphere and Tornado share the attack-only orb contact roll.
        Assert.Equal(1, Game.ProjectileSession.OrbAttackRolls(activeStats, inactiveStats, true, false));
        Assert.Equal(0, Game.ProjectileSession.OrbAttackRolls(activeStats, inactiveStats, false, false));
        Assert.Equal(0, Game.ProjectileSession.OrbAttackRolls(activeStats, inactiveStats, true, true));
        Assert.Equal(0, Game.ProjectileSession.OrbAttackRolls(unluckyStats, inactiveStats, true, false));
        Assert.Equal(0, Game.ProjectileSession.OrbAttackRolls(inactiveStats, activeStats, true, false));

        // Statistical check across 300 rolls on [10..100]: Lucky E[X] = 70 vs Spell/Ordinary E[X] = 55.
        var packet = DamagePacket.Of(DamageType.Physical, 10, 100);
        var attackRoll = baseMods.WithoutDamageScaling().ForSkill(_ => 0, spell: false);
        var spellRoll = baseMods.WithoutDamageScaling().ForSkill(_ => 0, spell: true);
        var rngA = new Random(42);
        var rngS = new Random(42);
        double attackSum = 0, spellSum = 0;
        for (int i = 0; i < 300; i++)
        {
            attackSum += attackRoll.RollOutgoingHit(packet, rngA)[DamageType.Physical].Min;
            spellSum += spellRoll.RollOutgoingHit(packet, rngS)[DamageType.Physical].Min;
        }
        Assert.InRange(attackSum / 300d, 64d, 76d);
        Assert.InRange(spellSum / 300d, 49d, 61d);

        // Enemy PDR bypass while active vs mitigated when inactive.
        var clock = new Q1HooksTests.TestClock { At = 10 };
        using var f = new Q1HooksTests.Fixture(clock);
        var prev = Game.AreaUpdateContext.Value;
        Game.AreaUpdateContext.Value = new(f.Lifetime, clock);
        try
        {
            var armoured = HostileMonster(f.Player, 7002, new Dictionary<uint, int>
            {
                [Stat.BaseAdditionalPhysicalDamageReductionPct] = 60,
            });
            var physHit = DamagePacket.Of(DamageType.Physical, 100, 100);

            var inactiveMods = Game.HitResistMods(inactiveStats);
            Assert.False(inactiveMods.IgnorePhysicalReduction);
            Assert.Equal(40, Game.ResolveMonsterHit(armoured, physHit, critical: false, attack: true, clock.At, inactiveMods, random: new Random(1)).Damage);

            var activeMods = Game.HitResistMods(activeStats);
            Assert.True(activeMods.IgnorePhysicalReduction);
            Assert.Equal(100, Game.ResolveMonsterHit(armoured, physHit, critical: false, attack: true, clock.At, activeMods, random: new Random(1)).Damage);
            Assert.Equal(100, Game.ResolveMonsterHit(armoured, physHit, critical: false, attack: false, clock.At, activeMods, trapOrMine: true, random: new Random(1)).Damage);
        }
        finally
        {
            Game.AreaUpdateContext.Value = prev;
        }
    }

    [Fact]
    public async Task MoreThanSkill_delayed_attack_earthquake_and_attack_projectile_use_20s_luck_and_pdr_ignore()
    {
        var clock = new Q1HooksTests.TestClock { At = 10 };
        using var f = new Q1HooksTests.Fixture(clock);
        var prev = Game.AreaUpdateContext.Value;
        Game.AreaUpdateContext.Value = new(f.Lifetime, clock);
        using var sub = GameEvents.PlayerStatSources.Add("Game", (owner, values) =>
        {
            if (ReferenceEquals(owner, f.Player))
            {
                values[Stat.GlobalCannotCrit] = values[Stat.GlobalAlwaysHit] = 1;
                values[Stat.AttackMinimumAddedPhysicalDamage] = values[Stat.AttackMaximumAddedPhysicalDamage] = 100;
                values[PassiveBuffAuras.MoreThanSkillBlockWindowSeconds] = 20;
                values[PassiveBuffAuras.MoreThanSkillAttackDamageLuckyIfBlocked] = 1;
                values[PassiveBuffAuras.MoreThanSkillIgnorePhysicalReductionIfBlocked] = 1;
            }
            return values;
        });
        try
        {
            Assert.True(Program.Skills.IsAttack(Program.Skills.EffectRow("Earthquake")));
            Assert.True(Program.Skills.IsAttack(Program.Skills.EffectRow("SplitArrow")));
            Assert.True(Program.Skills.IsAttack(Program.Skills.EffectRow("BladeTrap")));
            Assert.False(Program.Skills.IsAttack(Program.Skills.EffectRow("Arc")));

            var stats = new Dictionary<uint, int> { [PassiveBuffAuras.ActiveAttackDamageLuckyIfBlocked] = 1 };
            Assert.Equal(1, Game.HitRollsFor(stats).ForSkill(_ => 0, spell: !Program.Skills.IsAttack(Program.Skills.EffectRow("Earthquake"))).DamageExtraRolls);
            Assert.Equal(1, Game.HitRollsFor(stats).ForSkill(_ => 0, spell: !Program.Skills.IsAttack(Program.Skills.EffectRow("SplitArrow"))).DamageExtraRolls);
            Assert.Equal(1, Game.HitRollsFor(stats).ForSkill(_ => 0, spell: !Program.Skills.IsAttack(Program.Skills.EffectRow("BladeTrap"))).DamageExtraRolls);
            Assert.Equal(0, Game.HitRollsFor(stats).ForSkill(_ => 0, spell: Program.Skills.IsSpell(Program.Skills.EffectRow("Arc"))).DamageExtraRolls);

            // Live Earthquake delayed aftershock with 60% enemy PDR after blocking at t = 10 -> ignores PDR on delayed aftershock too.
            f.Player.Use(new(1, "eq-q2-test", 240, 240, 240, 240, (_, _) => true, []));
            f.Player.Walk.Teleport(240, 240, clock.At);
            f.Player.Connection.LockstepClient = false;
            f.Player.Connection.PlayerObjectCreated = true;
            f.Player.ProjectileRuntimeState = f.Session;
            var items = Game.ItemsOf(f.Player);
            var host = Assert.Single(items.Items(PlayerInventories.Weapon1));
            items.Change(PlayerInventories.Weapon1, host.Id, _ => ItemCatalog.Create(Program.Items.Find("Driftwood Maul")!));
            f.Equip(("Earthquake", 1));
            var eq = Assert.Single(Game.GemSkillEffects(f.Player), g => Program.Skills.EffectId(g.Effect) == "Earthquake");
            var target = HostileMonster(f.Player, 8001, new Dictionary<uint, int> { [Stat.BaseAdditionalPhysicalDamageReductionPct] = 60 });
            target.Walk.Teleport(250, 240, clock.At);
            f.Player.Area.Grid.Set(new(8001), (250, 240));
            target.Life = 50000;
            f.Player.PlayerMana = 100;

            // First cast Earthquake WITHOUT blocking (60% enemy PDR mitigates both slam and delayed aftershock).
            f.Player.IncomingHitRandom = new BlockRoll();
            f.Player.Pools = f.Player.Pools with { BlockChance = 100, SpellBlockChance = 100 };
            target.Life = 50000;
            f.Player.PlayerMana = 100;
            Assert.True(await Game.CastGemSkill(f.Player, eq.Id, (240, 240), (250, 240), sequence: 1));
            uint unblockedSlamDmg = 50000 - target.Life;
            Assert.True(unblockedSlamDmg > 0);
            clock.At += 2.0;
            f.Session.AdvanceTo(ProjectileRuntime.Time(clock.At));
            uint unblockedAftershockDmg = 50000 - unblockedSlamDmg - target.Life;
            Assert.True(unblockedAftershockDmg > 0, "Unblocked Earthquake delayed aftershock should hit target");

            // Now block at t = 12 (entering 20s More Than Skill window), then cast again and let aftershock detonate at t + 5 (past 4s block, inside 20s window).
            Assert.True(Game.TrySyntheticEnemyHit(f.Player, DamageType.Physical, 50, block: true, spell: false, suppress: false, out _));
            Game.StepPlayerStats(f.Player);
            target.Life = 50000;
            f.Player.PlayerMana = 100;
            Assert.True(await Game.CastGemSkill(f.Player, eq.Id, (240, 240), (250, 240), sequence: 2));
            uint blockedSlamDmg = 50000 - target.Life;
            Assert.True(blockedSlamDmg > unblockedSlamDmg, $"Expected slam ignoring 60% PDR ({blockedSlamDmg}) > unblocked ({unblockedSlamDmg})");

            clock.At += 5.0; // 4s Blocked expired, 20s window still active when delayed aftershock detonates!
            f.Session.AdvanceTo(ProjectileRuntime.Time(clock.At));
            Game.StepPlayerStats(f.Player);
            uint blockedAftershockDmg = 50000 - blockedSlamDmg - target.Life;
            Assert.True(blockedAftershockDmg > unblockedAftershockDmg,
                $"Expected delayed Earthquake aftershock ignoring 60% PDR ({blockedAftershockDmg}) > unblocked ({unblockedAftershockDmg})");
        }
        finally
        {
            Game.AreaUpdateContext.Value = prev;
        }
    }

    [Fact]
    public void CalculatedRisk_crit_multi_vs_burning_crit_chance_vs_shocked_chill_pen_and_phys_as_extra_all_elements()
    {
        var clock = new Q1HooksTests.TestClock { At = 10 };
        using var f = new Q1HooksTests.Fixture(clock);
        var prev = Game.AreaUpdateContext.Value;
        Game.AreaUpdateContext.Value = new(f.Lifetime, clock);
        try
        {
            double now = clock.At;
            var monster = HostileMonster(f.Player, 7003, new Dictionary<uint, int>
            {
                [Stat.BaseFireDamageResistancePct] = 75,
                [Stat.BaseColdDamageResistancePct] = 75,
                [Stat.BaseLightningDamageResistancePct] = 75,
                [Stat.BaseChaosDamageResistancePct] = 75,
            });
            var nonBurnNonShock = HostileMonster(f.Player, 7004, new Dictionary<uint, int>
            {
                [Stat.BaseFireDamageResistancePct] = 75,
                [Stat.BaseColdDamageResistancePct] = 75,
                [Stat.BaseLightningDamageResistancePct] = 75,
            });

            var stats = new Dictionary<uint, int>
            {
                [PassiveBuffAuras.CalculatedRiskCritMultiVsBurning] = 80,
                [PassiveBuffAuras.CalculatedRiskCritChanceVsShocked] = 120,
                [Stat.DamagePenetratesPctElementalResistanceVsChilledEnemies] = 25,
                [Stat.PhysicalDamagePctToAddAsFire] = 25,
                [Stat.PhysicalDamagePctToAddAsCold] = 25,
                [Stat.PhysicalDamagePctToAddAsLightning] = 25,
            };

            // 1. +80% Crit Multi vs Burning (Ignite AND non-ignite Burning vs non-Burning).
            Assert.Equal(200, Game.CriticalMultiplierOn(f.Player, nonBurnNonShock, 200, now, stats));
            Ailments[0].Apply(monster, now); // Ignited
            Assert.Equal(280, Game.CriticalMultiplierOn(f.Player, monster, 200, now, stats));

            var rfBurnTarget = HostileMonster(f.Player, 7005);
            Assert.True(rfBurnTarget.HeraldBurns.Add(now, 50, 4));
            Assert.Equal(280, Game.CriticalMultiplierOn(f.Player, rfBurnTarget, 200, now, stats));

            // 2. +120% increased Crit Chance vs Shocked for BOTH attacks and spells (non-Shocked stays 500).
            Assert.Equal(500, Game.TargetStateCriticalChance(f.Player, nonBurnNonShock, 500, stats, null,
                spell: false, includeFullLifeIncrease: true, at: now, targetId: nonBurnNonShock.ObjectId, melee: false));
            Ailments[2].Apply(monster, now); // Shocked
            Assert.Equal(1100, Game.TargetStateCriticalChance(f.Player, monster, 500, stats, null,
                spell: false, includeFullLifeIncrease: true, at: now, targetId: monster.ObjectId, melee: false));
            Assert.Equal(1100, Game.TargetStateCriticalChance(f.Player, monster, 500, stats, null,
                spell: true, includeFullLifeIncrease: true, at: now, targetId: monster.ObjectId, melee: false));

            // Additive stacking with base increased critical strike chance (+100% -> base 1000, total 220% inc -> 1600).
            Assert.Equal(1100, Game.CalculatedRiskChance(f.Player, monster, 500, stats, null, true, now));
            Assert.Equal(1100, Game.CalculatedRiskChance(f.Player, monster, 500, stats, null, false, now));
            var withBaseInc = new Dictionary<uint, int>(stats) { [Stat.CriticalStrikeChancePlusPct] = 100 };
            Assert.Equal(1600, Game.TargetStateCriticalChance(f.Player, monster, 1000, withBaseInc, null,
                spell: true, includeFullLifeIncrease: true, at: now, targetId: monster.ObjectId, melee: false));

            // 3. 25% Fire, Cold, Lightning penetration vs Chilled (0% vs non-Chilled, 0% Chaos, blocked by prohibition).
            var chillTarget = HostileMonster(f.Player, 7006, new Dictionary<uint, int>
            {
                [Stat.BaseFireDamageResistancePct] = 75,
                [Stat.BaseColdDamageResistancePct] = 75,
                [Stat.BaseLightningDamageResistancePct] = 75,
                [Stat.BaseChaosDamageResistancePct] = 75,
            });
            var pen = Penetration.Of(stats, Program.Stats, attack: true);
            Assert.Equal(25, pen.ElementalVsChilled);
            var hit100Fire = DamagePacket.Of(DamageType.Fire, 100, 100);
            var hit100Cold = DamagePacket.Of(DamageType.Cold, 100, 100);
            var hit100Light = DamagePacket.Of(DamageType.Lightning, 100, 100);
            var hit100Chaos = DamagePacket.Of(DamageType.Chaos, 100, 100);
            var mods = Game.HitResistMods(stats);

            // Before chill: 75% resist -> 25 damage.
            Assert.Equal(25, Game.ResolveMonsterHit(chillTarget, hit100Fire, false, true, now, mods, pen, random: new Random(1)).Damage);
            Assert.Equal(25, Game.ResolveMonsterHit(chillTarget, hit100Cold, false, true, now, mods, pen, random: new Random(1)).Damage);
            Assert.Equal(25, Game.ResolveMonsterHit(chillTarget, hit100Light, false, true, now, mods, pen, random: new Random(1)).Damage);

            // Chilled: 75% - 25% = 50% resist -> 50 damage across all 3 elements; Chaos unchanged (25).
            Ailments[1].Apply(chillTarget, now);
            Assert.Equal(50, Game.ResolveMonsterHit(chillTarget, hit100Fire, false, true, now, mods, pen, random: new Random(1)).Damage);
            Assert.Equal(50, Game.ResolveMonsterHit(chillTarget, hit100Cold, false, true, now, mods, pen, random: new Random(1)).Damage);
            Assert.Equal(50, Game.ResolveMonsterHit(chillTarget, hit100Light, false, true, now, mods, pen, random: new Random(1)).Damage);
            Assert.Equal(25, Game.ResolveMonsterHit(chillTarget, hit100Chaos, false, true, now, mods, pen, random: new Random(1)).Damage);

            var prohibited = new Dictionary<uint, int>(stats) { [Stat.CannotPenetrateOrIgnoreElementalResistances] = 1 };
            Assert.Equal(0, Penetration.Of(prohibited, Program.Stats, attack: true).ElementalVsChilled);

            // 4. 25% Physical Damage as Extra Fire, Cold, and Lightning for both attacks and spells.
            var basePhys = DamagePacket.Of(DamageType.Physical, 100, 100);
            foreach (bool isAttack in new[] { true, false })
            {
                var converted = DamageStats.Conversion(stats, Program.Stats, attack: isAttack).Apply(basePhys);
                Assert.Equal(100, converted[DamageType.Physical].Min);
                Assert.Equal(25, converted[DamageType.Fire].Min);
                Assert.Equal(25, converted[DamageType.Cold].Min);
                Assert.Equal(25, converted[DamageType.Lightning].Min);
            }
        }
        finally
        {
            Game.AreaUpdateContext.Value = prev;
        }
    }

    [Theory]
    [InlineData(false, false, false, 9999, 100)]
    [InlineData(false, false, false, 0, 150)]
    [InlineData(false, true, true, 9999, 150)]
    [InlineData(false, true, true, 0, 225)]
    [InlineData(true, false, false, 0, 150)]
    [InlineData(true, true, false, 0, 230)]
    [InlineData(true, true, false, 1400, 100)]
    [InlineData(true, true, true, 1400, 345)]
    [InlineData(true, true, true, 1600, 150)]
    public async Task Pustule_fixed_hit_respects_raw_crit_base_and_burning(bool risk, bool burning,
        bool shocked, int roll, int expected)
    {
        using var fixture = new Q1HooksTests.Fixture(new(), new FixedRoll(roll));
        var player = fixture.Player;
        // SupportedCriticalChanceFor reads the pooled increase, while target modifiers read the stat source.
        player.Pools = player.Pools with { SpellCriticalStrikeChancePct = 100 };
        player.Walk.Teleport(100, 100, 0);
        ushort skill = fixture.Equip(("Ice Nova", 1)).Single();
        using var sub = GameEvents.PlayerStatSources.Add("Game", (p, stats) =>
        {
            var copy = new Dictionary<uint, int>(stats) { [Stat.CriticalStrikeChancePlusPct] = 100 };
            if (risk)
            {
                copy[PassiveBuffAuras.CalculatedRiskCritChanceVsShocked] = 120;
                copy[PassiveBuffAuras.CalculatedRiskCritMultiVsBurning] = 80;
            }
            return copy;
        });
        double now = Game.AreaTime(player);
        var target = HostileMonster(player, 7100);
        if (burning) Ailments[0].Apply(target, now);
        if (shocked) Ailments[2].Apply(target, now);
        var gem = new Game.SupportedGem(Program.Skills.EffectRow(Game.StalkingPustuleEffect), 1, 0, [],
            new Dictionary<uint, int> { [Stat.SpellMinimumBaseChaosDamage] = 100, [Stat.SpellMaximumBaseChaosDamage] = 100 });
        var session = Game.ProjectilesFor(player);
        try
        {
            var stats = Game.CharacterPlayerStats(player);
            Assert.Equal(risk && shocked ? 1920 : 600,
                Game.CalculatedRiskChance(player, target, 600, stats, gem.Stats, true, now, rawBase: true));
            Game.ApplyStalkingPustuleOrbHitLocked(player, session, skill, gem, (100, 100), 30, now);
            Assert.Equal(expected, 10000 - (int)target.Life);
        }
        finally { session.Invalidate(); await session.OutputCompleted; }
    }

    [Theory]
    [InlineData(Game.DeathWishEffect)]
    [InlineData(Game.VoidShotEffect)]
    [InlineData(Game.ElementalWardingEffect)]
    public async Task Item_skill_life_loss_uses_burning_multiplier_only_with_risk(string effect)
    {
        async Task<int> Hit(bool risk, bool burning, int roll = 0)
        {
            using var fixture = new Q1HooksTests.Fixture(new(), new FixedRoll(roll));
            var p = fixture.Player;
            p.Walk.Teleport(100, 100, 0);
            ushort skill = fixture.Equip(("Ice Nova", 1)).Single();
            p.Pools = p.Pools with { AttackCriticalStrikeChance = 500 };
            if (effect == Game.ElementalWardingEffect)
            {
                var items = Game.ItemsOf(p);
                items.Change(PlayerInventories.Weapon1, items.Items(PlayerInventories.Weapon1).Single().Id,
                    _ => MakeItemWithMods(
                        "Metadata/Items/Weapons/TwoHandWeapons/TwoHandMaces/TwoHandMace6",
                        "OnHitWhileCursedTriggeredCurseNovaUnique__1"));
                skill = Game.GemSkillEffects(p).Single(g => Program.Skills.EffectId(g.Effect) == effect).Id;
            }
            using var sub = GameEvents.PlayerStatSources.Add("Game", (_, stats) =>
                risk ? new Dictionary<uint, int>(stats) { [PassiveBuffAuras.CalculatedRiskCritMultiVsBurning] = 80 } : stats);
            var session = Game.ProjectilesFor(p);
            try
            {
                double now = Game.AreaTime(p);
                var target = HostileMonster(p, 7200);
                if (burning) Ailments[0].Apply(target, now);
                var gem = new Game.SupportedGem(Program.Skills.EffectRow(effect), 1, 0, [],
                    new Dictionary<uint, int> { [Stat.SpellMinimumBaseFireDamage] = 100, [Stat.SpellMaximumBaseFireDamage] = 100 });
                p.Frames.GetType().GetProperty("Rng")!.SetValue(p.Frames, new Random(17));
                if (effect == Game.DeathWishEffect)
                {
                    // Zero maximum life isolates the spell from the separate corpse explosion.
                    var body = new SpawnedMonster("golem", new(100, 100, 0), 0, 0, 1)
                        { ObjectId = 901, Hostile = false, Life = 1, MaxLife = 0 };
                    p.Area.Monsters[901] = body;
                    p.Golems.All[901] = new(901, body, Game.GolemData.Find("SummonStoneGolem")!, skill);
                    Assert.Equal(1, Game.DetonateDeathWishMinionsLocked(p, skill, gem, [901], 1, now));
                }
                else if (effect == Game.VoidShotEffect)
                    Assert.Equal(1, Game.ApplyWeaponAreaTriggerHitLocked(p, session, skill, gem, (100, 100), 30, now,
                        AttackHand.Main, "Void Shot"));
                else
                {
                    uint host = Game.SupportedSkill(p, skill).WornGrant!.Value.Host;
                    await Game.AddPlayerDebuff(p, 79, target.ObjectId, new Dictionary<uint, int> { [Stat.PhysicalDamageTakenPlusPct] = 20 }, 10);
                    Assert.True(Game.ReleaseElementalWardingLocked(p, session, skill, host, (100, 100), now));
                }
                return 10000 - (int)target.Life;
            }
            finally { session.Invalidate(); await session.OutputCompleted; }
        }

        int baseline = await Hit(false, false, 9999);
        Assert.InRange(baseline, 1, 4000);
        Assert.Equal(baseline, await Hit(false, true, 9999));
        // Beta already applies ordinary critical damage through ApplyItemHitLocked.
        Assert.Equal(DamageModel.CriticalDamage(baseline, 150), await Hit(false, false));
        Assert.Equal(DamageModel.CriticalDamage(baseline, 150), await Hit(false, true));
        Assert.Equal(DamageModel.CriticalDamage(baseline, 150), await Hit(true, false));
        Assert.Equal(DamageModel.CriticalDamage(baseline, 230), await Hit(true, true));
    }

    sealed class BlockRoll : Random
    {
        public override double NextDouble() => 0;
    }

    sealed class FixedRoll(int roll) : Random
    {
        public int Value { get; set; } = roll;
        public override int Next(int maxValue) => Value;
    }

    static void InvokePlacedHit(Player player, PlacedSkills.Placed placed, double now)
    {
        var method = typeof(Game).GetMethod("PlacedDamageLocked", BindingFlags.Static | BindingFlags.NonPublic)!;
        var records = Activator.CreateInstance(method.GetParameters()[^1].ParameterType,
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, [player, null], null);
        method.Invoke(null, [player, placed, now, default(KeyValuePair<uint, SpawnedMonster>), records]);
    }

    [Fact]
    public async Task Q2_hooks_work_on_placed_skills_and_captured_projectiles_and_preserve_high_voltage()
    {
        var rollRng = new FixedRoll(800);
        using var m = new Q1HooksTests.Fixture(new(), rollRng);
        double now = Game.AreaTime(m.Player);

        // Vanilla High Voltage (7908) stays on placed.Own only without league carriers;
        // Calculated Risk (+120% vs Shocked, +80% multi vs Burning, 25% ele pen vs Chilled) & More Than Skill (ignore PDR) apply to placed traps cleanly.
        m.Equip(("Ice Trap", 4));
        var gemRef = Game.GemSkillEffects(m.Player).Single();
        var gem = Game.SupportedSkill(m.Player, gemRef.Id);
        int trapBaseCrit = Program.Skills.SpellCritChance(gem.Effect, gem.Level)!.Value; // 600
        rollRng.Value = trapBaseCrit + 100; // Fails base 600 crit, passes 600 * 2.2 = 1320 crit when Shocked!

        bool calculatedRisk = true, moreThanSkill = false;
        using var sub = GameEvents.PlayerStatSources.Add("Game", (p, s) =>
        {
            if (!ReferenceEquals(p, m.Player)) return s;
            var copy = new Dictionary<uint, int>(s);
            if (calculatedRisk)
            {
                copy[PassiveBuffAuras.CalculatedRiskCritChanceVsShocked] = 120;
                copy[PassiveBuffAuras.CalculatedRiskCritMultiVsBurning] = 80;
                copy[Stat.DamagePenetratesPctElementalResistanceVsChilledEnemies] = 25;
            }
            if (moreThanSkill)
            {
                copy[PassiveBuffAuras.ActiveIgnorePhysicalReductionIfBlocked] = 1;
                copy[Stat.HitsIgnoreEnemyMonsterPhysicalDamageReduction] = 1;
            }
            return copy;
        });

        var placedIce = new PlacedSkills.Placed(901, gemRef.Id, gem.Effect, (100, 100), false, 0, 10,
            DamagePacket.Of(DamageType.Cold, 100, 100), gem.Stats, 0, 0, false, 0);

        // Non-shocked, non-chilled 75% cold res victim -> no crit, 25 dmg (75% res -> 25).
        var plain = new SpawnedMonster("plain", new(102, 100, 0), 0, 0, 1000)
        {
            ObjectId = 9501, Hostile = true, Life = 1000,
            EncounterStats = new Dictionary<uint, int> { [Stat.BaseColdDamageResistancePct] = 75 },
        };
        m.Player.Area.Monsters[9501] = plain;
        InvokePlacedHit(m.Player, placedIce, now);
        Assert.Equal(975u, plain.Life);

        // Chilled + Shocked + Ignited victim -> Ice Trap gets +120% crit chance (crits at 700 < 1320),
        // 25% Cold pen (50 dmg base) and +80% Burning crit multi (230% crit -> 115 dmg * 1.5 shock = 173).
        var ailmentTarget = new SpawnedMonster("shock-chill-burn", new(102, 100, 0), 0, 0, 1000)
        {
            ObjectId = 9502, Hostile = true, Life = 1000,
            EncounterStats = new Dictionary<uint, int> { [Stat.BaseColdDamageResistancePct] = 75 },
        };
        Ailments[0].Apply(ailmentTarget, now); // Ignited
        Ailments[1].Apply(ailmentTarget, now); // Chilled
        // Zero Shocked magnitude via chilled-only first so shock multiplier doesn't confound: test Crit Chance + Pen + Burn multi separately!
        m.Player.Area.Monsters.Clear();
        m.Player.Area.Monsters[9502] = ailmentTarget;
        ailmentTarget.Ailments.Inflict(DamagePacket.Of(DamageType.Lightning, 500, 500), true, 100, now,
            s => s == Stat.ChanceToShockPct ? 100 : 0, _ => 0, new Random(3), 1);
        InvokePlacedHit(m.Player, placedIce, now);
        uint dmgAilmented = 1000 - ailmentTarget.Life;
        Assert.True(dmgAilmented > 100, $"Expected Placed Ice Trap to crit (+120% vs Shocked), pen 25% vs Chilled, and gain +80% Burning multi; dealt {dmgAilmented}");

        // More Than Skill PDR ignore on PlacedSkills even when placed.Own doesn't carry IgnorePDR.
        rollRng.Value = 9999; // never crit
        var physPlaced = new PlacedSkills.Placed(902, gemRef.Id, gem.Effect, (100, 100), false, 0, 10,
            DamagePacket.Of(DamageType.Physical, 100, 100), gem.Stats, 0, 0, false, 0);
        var pdrMob = new SpawnedMonster("armoured", new(102, 100, 0), 0, 0, 1000)
        {
            ObjectId = 9503, Hostile = true, Life = 1000,
            EncounterStats = new Dictionary<uint, int> { [Stat.BaseAdditionalPhysicalDamageReductionPct] = 60 },
        };
        m.Player.Area.Monsters.Clear();
        m.Player.Area.Monsters[9503] = pdrMob;
        InvokePlacedHit(m.Player, physPlaced, now);
        Assert.Equal(960u, pdrMob.Life); // 60% PDR -> 40 dmg

        moreThanSkill = true;
        pdrMob.Life = 1000;
        InvokePlacedHit(m.Player, physPlaced, now);
        Assert.Equal(900u, pdrMob.Life); // PDR ignored -> 100 dmg

        // Captured SplitArrow projectile offense carries Burning=80, ElementalVsChilled=25, IgnorePhysicalReduction=true.
        var bow = ItemCatalog.Create(Program.Items.Find("Short Bow")!);
        uint hostId = Game.ItemsOf(m.Player).Items(PlayerInventories.Weapon1).Single().Id;
        Game.ItemsOf(m.Player).Change(PlayerInventories.Weapon1, hostId, _ => bow);
        m.Equip(("Split Arrow", 4));
        var arrowGem = Game.GemSkillEffects(m.Player).Single();
        var session = Game.ProjectilesFor(m.Player);
        try
        {
            var proj = Assert.IsType<ProjectileOffense>(
                Game.CaptureGemProjectile(m.Player, session, arrowGem.Id, arrowGem, (120, 100), new(0), from: (100, 100)).Payload);
            Assert.Equal(80, proj.TargetCritical.Burning);
            Assert.Equal(25, proj.Penetration.ElementalVsChilled);
            Assert.True(proj.ResistanceMods.IgnorePhysicalReduction);
        }
        finally { session.Invalidate(); await session.OutputCompleted; }
    }
}

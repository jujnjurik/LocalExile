using System.Reflection;
using GameServer.Core;
using GameServer.Core.Accounts;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Modding;

namespace GameServer.Gateway.Tests;

// Clean unit tests for R6-B fork hooks (Infused Toxins + One Step Ahead) without league SQL edits.
public sealed class R6bHooksTests : IDisposable
{
    readonly IGameLogic? previousLogic = Program.GameLogicOrNull;
    readonly IModuleLifetime? previousLifetime = Game.CombatLifetime;
    readonly ModuleLifetime lifetime = new("Game");
    readonly List<Player> players = [];

    public R6bHooksTests()
    {
        Game.CombatLifetime = lifetime;
        Program.SetGameLogic(new GameServer.Modules.Game.GameLogic());
    }

    Player CreatePlayer(InstanceState instance, CaptureWire wire, ushort id = 1, string prefix = "r6b", bool stopClock = false)
    {
        string name = $"{prefix}-{Guid.NewGuid():N}";
        var player = new Player(new(id, name, 300, 300, 100, 100, null, []), id, 1)
        {
            Instance = instance,
            Character = { Name = name, Experience = CharacterStats.ExperienceFor(90) },
            LeagueModule = new(new GameServer.Core.Accounts.League("test", "Standard", false, false), new HashSet<string>(["Game"])),
            Connection = { Session = new(prefix, wire.Stream, wire.ServerCiphers), Driven = new(), PlayerSent = true, LockstepClient = false },
            PlayerLife = 1000,
        };
        if (stopClock) player.Clock.Stop();
        players.Add(player);
        Program.InGame.TryAdd(player, 0);
        return player;
    }

    public void Dispose()
    {
        foreach (var player in players)
        {
            player.Closed = true;
            Program.InGame.TryRemove(player, out _);
            if (player.Character.Name is { Length: > 0 } name)
                PlayerInventories.Forget(name);
        }
        lifetime.Stop(ex => throw ex);
        Game.CombatLifetime = previousLifetime;
        Program.SetGameLogic(previousLogic!);
    }
    static DamagePacket Hit(DamageType type, double amount) => DamagePacket.Of(type, amount, amount);

    static readonly MethodInfo ScaleRfMethod = typeof(Game).GetMethod("ScaleRighteousFireDps", BindingFlags.NonPublic | BindingFlags.Static)!;
    static readonly MethodInfo DeathAuraDpsMethod = typeof(Game).GetMethod("DeathAuraDps", BindingFlags.NonPublic | BindingFlags.Static)!;
    static readonly MethodInfo MitigateMonsterHitMethod = typeof(Game).GetMethod("MitigateMonsterHit", BindingFlags.NonPublic | BindingFlags.Static)!;

    static SpawnedMonster NewMonster(double now, int poisonStacks = 0, int chaosResistPct = 0)
    {
        var monster = new SpawnedMonster("r6b-target", new(110, 100, 0), 0, 0, 10_000)
        {
            ObjectId = 9001,
            Hostile = true,
            Life = 10_000,
            Level = 70,
            Variety = (Game.Monsters ??= new MonsterCatalog()).Find("Metadata/Monsters/Zombies/Zombie")!,
            Mods = new([], [], new(chaosResistPct == 0
                ? new Dictionary<uint, int>()
                : new Dictionary<uint, int> { [Stat.BaseChaosDamageResistancePct] = chaosResistPct })),
        };
        for (int i = 0; i < poisonStacks; i++)
            monster.Poisons.TryApply(new MonsterPoisons.Settings(100, 10, 10, 10, 10, 5), false, now, 0, false, new Random(1 + i));
        return monster;
    }

    static double PanelAilmentMax(string ailment, DamagePacket raw, Dictionary<uint, int> stats, DamageConversion? conversion = null)
    {
        var context = new AilmentPanelStats.Context("main_hand", Spell: false, Melee: true);
        var rows = AilmentPanelStats.Compute(context, raw, conversion ?? new DamageConversion(), key => stats.GetValueOrDefault(key));
        uint stat = ailment switch
        {
            "bleeding" => Stat.MinimumBleedingDamageToDealPerMinuteFromNonCriticalMainHandDamage,
            "ignite" => Stat.MinimumIgniteDamageToDealPerMinuteFromNonCriticalMainHandDamage,
            "poison" => Stat.MinimumPoisonDamageToDealPerMinuteFromNonCriticalMainHandDamage,
            _ => throw new ArgumentOutOfRangeException(nameof(ailment), ailment, null),
        };
        return rows.First(r => r.Stat == stat).Value / 60.0;
    }

    static DamagePacket Mitigate(SpawnedMonster target, DamagePacket packet, double now) =>
        (DamagePacket)MitigateMonsterHitMethod.Invoke(null, [target, packet, now, default(Penetration.PerType), 0, false, null, false])!;

    static double ScaleRf(double basis, Dictionary<uint, int> playerStats) =>
        (double)ScaleRfMethod.Invoke(null, [basis, playerStats, new Dictionary<uint, int>()])!;

    static double DeathAura(Dictionary<uint, int> playerStats, double basePerMin = 600) =>
        (double)DeathAuraDpsMethod.Invoke(null, [playerStats, new Dictionary<uint, int> { [Stat.BaseChaosDamageToDealPerMinute] = (int)basePerMin }, false])!;

    [Fact]
    public void Vanilla_controls_keep_90pct_action_floor_and_2pct_poison_crit_cap_when_overrides_inactive()
    {
        // Vanilla 16787 = 1 keeps 0.90 floor and freezes at 0.90; collisions preserve 1.00.
        Assert.Equal(0, PlayerElementalAilments.ActionSpeedMinimumFactor(_ => 0), 6);
        Assert.Equal(0.9, PlayerElementalAilments.ActionSpeedMinimumFactor(k => k == Stat.ActionSpeedIsAtLeast90Pct ? 1 : 0), 6);
        Assert.Equal(1.0, PlayerElementalAilments.ActionSpeedMinimumFactor(k =>
            k == Stat.ActionSpeedCannotBeReducedBelowBase ? 1 : k == Stat.ActionSpeedIsAtLeast90Pct ? 1 : 0), 6);
        Assert.Equal(1.0, PlayerElementalAilments.ActionSpeedMinimumFactor(k =>
            k == Stat.NotAffectedByActionSpeedModifiers ? 1 : k == Stat.ActionSpeedIsAtLeast90Pct ? 112 : 0), 6);

        var ailments = new PlayerElementalAilments();
        int VanillaFloorStat(uint k) => k == Stat.ActionSpeedIsAtLeast90Pct ? 1 : 0;
        ailments.Reconcile(VanillaFloorStat);
        ailments.Inflict(PlayerElementalAilments.Kind.Freeze, 100, 4, 1.0, VanillaFloorStat, new Random(1));
        Assert.Equal(0.9, ailments.TotalActionFactor(1.5, 25), 6);

        // Vanilla 7643 (additional_critical_strike_chance_permyriad_per_poison_on_enemy_up_to_2%) stops at +200 permyriad (+2.0%) without override stat.
        var vanillaCritStats = new Dictionary<uint, int>
        {
            [Stat.AdditionalCriticalStrikeChancePermyriadPerPoisonOnEnemyUpTo2Pct] = 50,
        };
        Assert.True(TargetStateModifiers.HasAnyCriticalModifier(vanillaCritStats, null, spell: false, melee: true, includeFullLifeIncrease: false));
        foreach (var (stacks, expectedBaseCrit) in new[] { (0, 0L), (1, 50L), (4, 200L), (5, 200L), (10, 200L) })
        {
            var snap = new TargetStateSnapshot { PoisonStacks = stacks };
            var fx = TargetStateModifiers.Evaluate(in snap, new TargetStateContext(Spell: false, Melee: true), vanillaCritStats);
            Assert.Equal(expectedBaseCrit, fx.BaseCritPermyriad);
        }

        // Inactive outgoing more DoT leaves all calculations at 1.0x.
        Assert.Equal(1.0, DamageStats.DamageOverTimeMore(_ => 0), 6);
        Assert.Equal(1.0, DamageStats.SkillDotMore(DamageType.Fire, _ => 0), 6);
    }

    [Fact]
    public async Task Infused_toxins_hooks_handle_additive_dot_taken_phys_extra_chaos_poison_base_crit_cap_and_30_more_dot()
    {
        using var wire = new CaptureWire();
        const double now = 100.0;
        var player = CreatePlayer(new(), wire);

        // 1. Additive 15% reduced DoT taken (degen_effect_+% = -15) across TakenOverTime, incoming Bleed, shifted Bleed (BaseOverTimeFactor), and ground DoT.
        double carry = 0;
        Assert.Equal(850, IncomingResourceDefences.TakenOverTime(1000, k => k == Stat.DegenEffectPlusPct ? -15 : 0, ref carry));
        carry = 0;
        Assert.Equal(1050, IncomingResourceDefences.TakenOverTime(1000,
            k => k == Stat.DegenEffectPlusPct ? -15 : k == Stat.BaseDamageTakenPlusPct ? 20 : 0, ref carry));
        carry = 0;
        Assert.Equal(1150, IncomingResourceDefences.TakenOverTime(1000,
            k => k == Stat.DegenEffectPlusPct ? -15 : 0, ref carry, typedIncreasedPct: 30));
        carry = 0;
        Assert.Equal(425, IncomingResourceDefences.TakenOverTime(1000,
            k => k == Stat.DegenEffectPlusPct ? -15 : 0, ref carry, lessPct: 50));

        // Live incoming Bleed via PlayerAilments.AdvancePlayerAilmentsLocked (normal & shifted BaseOverTimeFactor).
        uint RunBleed(Dictionary<uint, int> dotStats)
        {
            var p = new Player(new(10, "r6b-bleed", 300, 300, 100, 100, null, []), 10, 1)
            {
                Pools = new(1, 10_000, 100, 0, 0),
                PlayerLife = 10_000,
            };
            p.Clock.Stop();
            double t = p.Clock.Elapsed.TotalSeconds;
            p.IncomingAilments.ApplyBleed(t, 1000, 5);
            Game.AdvancePlayerAilmentsLocked(p, t, t + 1, dotStats);
            p.Closed = true;
            return 10_000u - p.PlayerLife;
        }
        Assert.Equal(850u, RunBleed(new Dictionary<uint, int> { [Stat.DegenEffectPlusPct] = -15 }));
        Assert.Equal(1050u, RunBleed(new Dictionary<uint, int>
        {
            [Stat.DegenEffectPlusPct] = -15,
            [Stat.BaseDamageTakenPlusPct] = 20,
        }));
        // Shifted Bleed (100% physical dot taken as fire -> exercises PlayerAilments.BaseOverTimeFactor directly).
        Assert.Equal(1050u, RunBleed(new Dictionary<uint, int>
        {
            [Stat.DegenEffectPlusPct] = -15,
            [Stat.BaseDamageTakenPlusPct] = 20,
            [Stat.PhysicalDamageOverTimePctTakenAsFire] = 100,
        }));

        // Live ground DoT via ArenaHazards.Ground (additive BaseDamageTakenPlusPct + DegenEffectPlusPct; 0.5s max step -> two 0.5s ticks = 1.0s).
        var groundStats = new Dictionary<uint, int>();
        using (var hook = GameEvents.PlayerStatSources.Add("Game", (p, s) =>
        {
            if (!ReferenceEquals(p, player)) return s;
            var merged = new Dictionary<uint, int>(s);
            foreach (var (k, v) in groundStats) merged[k] = merged.GetValueOrDefault(k) + v;
            return merged;
        }))
        {
            async Task<uint> RunGroundAsync(params (uint Stat, int Value)[] entries)
            {
                groundStats.Clear();
                foreach (var (k, v) in entries) groundStats[k] = v;
                Game.MarkPlayerStats(player, PlayerStatStep.Sources);
                player.Pools = player.Pools with { Life = 10_000, FireResistance = 0 };
                player.EnergyShield.SetMaximum(0, refill: false);
                player.PlayerLife = 10_000;
                player.Walk.Teleport(100, 100, now);
                await Game.EndGracePeriod(player, action: true);
                var exp = new ArenaHazards.Exposure { Last = now };
                await ArenaHazards.Ground(player, exp, now + 0.5, (_, isMinion) =>
                    isMinion ? DamagePacket.Empty : Hit(DamageType.Fire, 1000), () => true);
                await ArenaHazards.Ground(player, exp, now + 1.0, (_, isMinion) =>
                    isMinion ? DamagePacket.Empty : Hit(DamageType.Fire, 1000), () => true);
                return 10_000u - player.PlayerLife;
            }
            Assert.Equal(850u, await RunGroundAsync((Stat.DegenEffectPlusPct, -15)));
            Assert.Equal(1050u, await RunGroundAsync((Stat.DegenEffectPlusPct, -15), (Stat.BaseDamageTakenPlusPct, 20)));
        }

        // 2. 40% Physical as Extra Chaos vs Poisoned enemies (before resistances & ailments).
        var chaosGainStats = new Dictionary<uint, int>
        {
            [Stat.PhysicalDamagePctToAddAsChaosVsPoisonedEnemies] = 40,
            [Stat.AllDamageCanPoison] = 1,
            [Stat.BaseChanceToPoisonOnHitPct] = 100,
        };
        Assert.True(TargetStateModifiers.HasAnyHitModifier(k => chaosGainStats.GetValueOrDefault(k)));
        var cleanTarget = NewMonster(now, poisonStacks: 0);
        var poisonedTarget = NewMonster(now, poisonStacks: 1, chaosResistPct: 50);
        player.Area.Monsters[cleanTarget.ObjectId] = cleanTarget;

        var hitSource = new SpiderDamageSource(
            Hit(DamageType.Physical, 100), new DamageConversion(),
            chaosGainStats, new Dictionary<uint, int>(),
            Attack: true, Melee: false, Area: false, Projectile: true,
            [], new HashSet<int>(), Effectiveness: 1.0, WieldingWand: false);

        var snapClean = TargetStateSnapshot.From(cleanTarget, now, player.Id);
        var fxClean = TargetStateModifiers.Evaluate(in snapClean, new TargetStateContext(Spell: false, Melee: false, Projectile: true), chaosGainStats);
        Assert.False(fxClean.HasConversionGain);
        Assert.Equal(0, fxClean.PhysicalAsExtraChaosPct);
        var cleanProfile = Game.SpiderDamageProfile(hitSource, 0, false, false, false, false, false, evaluatedEffects: fxClean);
        Assert.Equal(100, cleanProfile.Hit[DamageType.Physical].Min, 6);
        Assert.Equal(0, cleanProfile.Hit[DamageType.Chaos].Min, 6);
        Assert.False(Game.ProjectileTargetChangesDamage(hitSource, false, 0, false, false, false, false, default, fxClean));

        var snapPoisoned = TargetStateSnapshot.From(poisonedTarget, now, player.Id);
        var fxPoisoned = TargetStateModifiers.Evaluate(in snapPoisoned, new TargetStateContext(Spell: false, Melee: false, Projectile: true), chaosGainStats);
        Assert.True(fxPoisoned.HasConversionGain);
        Assert.True(fxPoisoned.HasDamageModifiers);
        Assert.Equal(40, fxPoisoned.PhysicalAsExtraChaosPct);
        Assert.True(Game.ProjectileTargetChangesDamage(hitSource, false, 0, false, false, false, false, default, fxPoisoned));

        var poisonedProfile = Game.SpiderDamageProfile(hitSource, 0, false, false, false, false, false, evaluatedEffects: fxPoisoned);
        Assert.Equal(100, poisonedProfile.Hit[DamageType.Physical].Min, 6);
        Assert.Equal(40, poisonedProfile.Hit[DamageType.Chaos].Min, 6);
        // Verify chaos portion undergoes enemy chaos resistance (50% res -> 40 chaos becomes 20; 100 phys stays 100 -> 120 total).
        var mitigated = Mitigate(poisonedTarget, poisonedProfile.Hit, now);
        Assert.Equal(100, mitigated[DamageType.Physical].Min, 6);
        Assert.Equal(20, mitigated[DamageType.Chaos].Min, 6);
        // Ailment base also picks up the extra 40 chaos when AllDamageCanPoison = 1 (140 vs 100 baseline).
        Assert.Equal(cleanProfile.Poison.Min * 1.4, poisonedProfile.Poison.Min, 4);

        // 3. +0.5% (+50 permyriad) base crit per Poison up to +4% (+400 permyriad), scaling with normal crit multipliers.
        var poisonCritStats = new Dictionary<uint, int>
        {
            [Stat.AdditionalCriticalStrikeChancePermyriadPerPoisonOnEnemyUpTo2Pct] = 50,
            [PassiveBuffAuras.PoisonBaseCritCapPermyriadStat] = 400,
            [Stat.CriticalStrikeChancePlusPct] = 100, // +100% increased crit -> doubles base crit
        };
        foreach (var (stacks, expectedBase, expectedFinal) in new[]
        {
            (0, 0L, 1000),   // 500 * 2.0 = 1000
            (1, 50L, 1100),  // (500 + 50) * 2.0 = 1100
            (5, 250L, 1500), // (500 + 250) * 2.0 = 1500 (exceeds vanilla +200 cap)
            (8, 400L, 1800), // (500 + 400) * 2.0 = 1800
            (12, 400L, 1800),
        })
        {
            var mob = NewMonster(now, poisonStacks: stacks);
            var snap = TargetStateSnapshot.From(mob, now, player.Id);
            var fx = TargetStateModifiers.Evaluate(in snap, new TargetStateContext(Spell: true), poisonCritStats);
            Assert.Equal(expectedBase, fx.BaseCritPermyriad);
            // chance = 1000 reflects 500 base scaled by +100% inc; TargetStateModifiers adds BaseCritPermyriad * (1 + 100/100).
            int total = Game.TargetStateCriticalChance(player, mob, 1000, poisonCritStats, null, spell: true, includeFullLifeIncrease: false, at: now);
            Assert.Equal(expectedFinal, total);
        }
        // Critical prohibition blocks poison base crit too.
        var noCritStats = new Dictionary<uint, int>(poisonCritStats) { [Stat.GlobalCannotCrit] = 1 };
        Assert.Equal(0, Game.TargetStateCriticalChance(player, NewMonster(now, poisonStacks: 8), 0, noCritStats, null, spell: true, includeFullLifeIncrease: false, at: now));

        // 4. 30% more DoT across Bleed, Poison, Ignite, Righteous Fire, Death's Oath, and Caustic Ground without double-counting.
        var dotBaseStats = new Dictionary<uint, int>
        {
            [Stat.GlobalBleedOnHit] = 1,
            [Stat.GlobalPoisonOnHit] = 1,
            [Stat.BaseChanceToIgnitePct] = 100,
            [Stat.BaseChaosDamageToDealPerMinute] = 600,
        };
        var dot30Stats = new Dictionary<uint, int>(dotBaseStats)
        {
            [Stat.CombinedAllDamageOverTimePlusPctFinal] = 30,
        };
        var physRaw = Hit(DamageType.Physical, 100);
        var fireRaw = Hit(DamageType.Fire, 100);
        Assert.Equal(PanelAilmentMax("bleeding", physRaw, dotBaseStats) * 1.30, PanelAilmentMax("bleeding", physRaw, dot30Stats), 4);
        Assert.Equal(PanelAilmentMax("poison", physRaw, dotBaseStats) * 1.30, PanelAilmentMax("poison", physRaw, dot30Stats), 4);
        Assert.Equal(PanelAilmentMax("ignite", fireRaw, dotBaseStats) * 1.30, PanelAilmentMax("ignite", fireRaw, dot30Stats), 4);
        Assert.Equal(ScaleRf(100, dotBaseStats) * 1.30, ScaleRf(100, dot30Stats), 6);
        Assert.Equal(DeathAura(dotBaseStats) * 1.30, DeathAura(dot30Stats), 6);
        Assert.Equal(
            Game.CausticGroundDps(k => dotBaseStats.GetValueOrDefault(k), _ => 0) * 1.30,
            Game.CausticGroundDps(k => dot30Stats.GetValueOrDefault(k), _ => 0),
            6);
    }

    [Fact]
    public void One_step_ahead_hooks_enforce_112_action_floor_preserve_faster_speed_and_multiply_25_with_30_more_dot()
    {
        using var wire = new CaptureWire();
        var player = CreatePlayer(new(), wire, stopClock: true);
        double now = Game.AreaTime(player);

        int StatWith(Dictionary<uint, int> map, uint key) => map.GetValueOrDefault(key);

        // 1. 112% action speed minimum under slow, chill, Temporal Chains, and Freeze; >112% preserved; boolean 16787 stays 90%.
        var floor112 = new Dictionary<uint, int>
        {
            [Stat.ActionSpeedIsAtLeast90Pct] = 1,
            [PassiveBuffAuras.ActionSpeedMinimumPct] = 112,
            [Stat.ActionSpeedMinusPct] = 25,
            [Stat.TemporalChainsActionSpeedPlusPctFinal] = -20,
        };
        player.ElementalAilments.Reconcile(k => StatWith(floor112, k));
        player.ElementalAilments.Inflict(PlayerElementalAilments.Kind.Chill, 30, 4, now, k => StatWith(floor112, k), new Random(1));
        Assert.Equal(1.12, Game.PlayerActionFactorFrom(player, k => StatWith(floor112, k)), 6);

        player.ElementalAilments.Inflict(PlayerElementalAilments.Kind.Freeze, 100, 4, now, k => StatWith(floor112, k), new Random(2));
        Assert.Equal(1.12, player.ElementalAilments.TotalActionFactor(now + 0.5, 25), 6);
        Assert.Equal(1.12, Game.PlayerActionFactorFrom(player, k => StatWith(floor112, k)), 6);

        // Collision with Unstoppable (ActionSpeedCannotBeReducedBelowBase = 1): higher 1.12 floor wins.
        var withUnstoppable = new Dictionary<uint, int>(floor112) { [Stat.ActionSpeedCannotBeReducedBelowBase] = 1 };
        player.ElementalAilments.Reconcile(k => StatWith(withUnstoppable, k));
        Assert.Equal(1.12, Game.PlayerActionFactorFrom(player, k => StatWith(withUnstoppable, k)), 6);

        // Collision with NotAffectedByActionSpeedModifiers = 1: action speed stays pinned at 1.00.
        var locked = new Dictionary<uint, int>(floor112) { [Stat.NotAffectedByActionSpeedModifiers] = 1 };
        player.ElementalAilments.Reconcile(k => StatWith(locked, k));
        Assert.Equal(1.0, player.ElementalAilments.TotalActionFactor(now + 0.5, 25), 6);

        // Action speed > 112% is preserved (Tailwind base 8% via ActionSpeedMinusPct = -8 + Haste 15% = 1.23).
        var faster = new Dictionary<uint, int>
        {
            [Stat.ActionSpeedIsAtLeast90Pct] = 1,
            [PassiveBuffAuras.ActionSpeedMinimumPct] = 112,
            [Stat.HasTailwind] = 1,
            [Stat.ActionSpeedMinusPct] = -8,
            [Stat.ActionSpeedPlusPctWhileAffectedByHaste] = 15,
        };
        var freshPlayer = new Player(new(2, "fast", 300, 300, 100, 100, null, []), 2, 1);
        freshPlayer.ElementalAilments.Reconcile(k => StatWith(faster, k));
        Assert.Equal(1.23, Game.PlayerActionFactorFrom(freshPlayer, k => StatWith(faster, k)), 6);

        // 2. 25% more DoT multiplies independently with Infused Toxins' 30% more DoT (1.30 * 1.25 = 1.625).
        var baseStats = new Dictionary<uint, int>
        {
            [Stat.GlobalBleedOnHit] = 1,
            [Stat.GlobalPoisonOnHit] = 1,
            [Stat.BaseChanceToIgnitePct] = 100,
            [Stat.BaseChaosDamageToDealPerMinute] = 600,
        };
        var tricksterStats = new Dictionary<uint, int>(baseStats) { [PassiveBuffAuras.LeagueDamageOverTimeMorePct] = 25 };
        var bothStats = new Dictionary<uint, int>(tricksterStats) { [Stat.CombinedAllDamageOverTimePlusPctFinal] = 30 };

        var physRaw = Hit(DamageType.Physical, 100);
        var fireRaw = Hit(DamageType.Fire, 100);

        Assert.Equal(PanelAilmentMax("bleeding", physRaw, baseStats) * 1.25, PanelAilmentMax("bleeding", physRaw, tricksterStats), 4);
        Assert.Equal(PanelAilmentMax("bleeding", physRaw, baseStats) * 1.625, PanelAilmentMax("bleeding", physRaw, bothStats), 4);

        Assert.Equal(PanelAilmentMax("poison", physRaw, baseStats) * 1.25, PanelAilmentMax("poison", physRaw, tricksterStats), 4);
        Assert.Equal(PanelAilmentMax("poison", physRaw, baseStats) * 1.625, PanelAilmentMax("poison", physRaw, bothStats), 4);

        Assert.Equal(PanelAilmentMax("ignite", fireRaw, baseStats) * 1.25, PanelAilmentMax("ignite", fireRaw, tricksterStats), 4);
        Assert.Equal(PanelAilmentMax("ignite", fireRaw, baseStats) * 1.625, PanelAilmentMax("ignite", fireRaw, bothStats), 4);

        Assert.Equal(ScaleRf(100, baseStats) * 1.25, ScaleRf(100, tricksterStats), 6);
        Assert.Equal(ScaleRf(100, baseStats) * 1.625, ScaleRf(100, bothStats), 6);

        Assert.Equal(DeathAura(baseStats) * 1.25, DeathAura(tricksterStats), 6);
        Assert.Equal(DeathAura(baseStats) * 1.625, DeathAura(bothStats), 6);

        Assert.Equal(
            Game.CausticGroundDps(k => baseStats.GetValueOrDefault(k), _ => 0) * 1.25,
            Game.CausticGroundDps(k => tricksterStats.GetValueOrDefault(k), _ => 0),
            6);
        Assert.Equal(
            Game.CausticGroundDps(k => baseStats.GetValueOrDefault(k), _ => 0) * 1.625,
            Game.CausticGroundDps(k => bothStats.GetValueOrDefault(k), _ => 0),
            6);
    }
}

using System.Reflection;
using GameServer.Core;
using GameServer.Core.Accounts;
using GameServer.Modding;
using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

// Unit tests for #90 Q1 fork hooks (R6-B P3 review fixes + Perfect Crime live trap/mine count + Measured Retaliation).
public sealed class Q1HooksTests
{
    internal sealed class Fixture : IDisposable
    {
        readonly CaptureWire wire = new();
        readonly IGameLogic? previousLogic = Program.GameLogicOrNull;
        readonly IModuleLifetime? previousLifetime = Game.CombatLifetime;
        readonly IDisposable requirements;
        internal readonly ModuleLifetime Lifetime = new("Game");
        internal readonly Player Player;
        internal readonly Game.ProjectileSession Session;

        static Player CreatePlayer(CaptureWire wire, Random? criticalRandom) => new(new(1, "q1", 1000, 1000, 100, 100, null, []), 1, 1)
        {
            CriticalRandom = criticalRandom ?? Random.Shared,
            Character = { Name = $"q1-{Guid.NewGuid():N}", Experience = CharacterStats.ExperienceFor(100) },
            Instance = new(),
            PlayerLife = 10000,
            PlayerMana = 10000,
            Connection = { Session = new("q1", wire.Stream, wire.ServerCiphers), Driven = new(), PlayerSent = true },
            Pools = new(100, 10000, 10000, 2, 0, Strength: 1000, Dexterity: 1000, Intelligence: 1000),
            LeagueModule = new(new GameServer.Core.Accounts.League("q1", "Standard", false, false), new HashSet<string>(["Game"]))
        };

        internal Fixture(TestClock clock, Random? criticalRandom = null)
        {
            Game.CombatLifetime = Lifetime;
            Program.SetGameLogic(new GameServer.Modules.Game.GameLogic(Lifetime));
            Player = CreatePlayer(wire, criticalRandom);
            Player.Clock.Start();
            Player.Summons.Restored = Player.Golems.Restored = true;
            requirements = GameEvents.RequirementExemptions.Add("Game",
                c => ReferenceEquals(c, Player) ? [.. Game.ItemsOf(c).EquipmentSnapshot().Select(e => e.Item.Id)] : []);
            var host = ItemCatalog.Create(Program.Items.Find("Gnarled Branch")!);
            Game.ItemsOf(Player).Put(PlayerInventories.Weapon1, new(1, 0, 0, host));
            var previousUpdates = Game.AreaUpdateContext.Value;
            Game.AreaUpdateContext.Value = new(Lifetime, clock);
            try { Session = new(Player); }
            finally { Game.AreaUpdateContext.Value = previousUpdates; }
        }

        internal ushort[] Equip(params (string Name, int Level)[] gems)
        {
            Item Gem((string Name, int Level) gem)
            {
                var type = Program.Items.FindGem(gem.Name)!.Value;
                return ItemCatalog.Create(type.Type) with { GemVariant = type.Variant.Index,
                    GemExperience = Program.Items.Gem(type.Type)!.ExperienceFor(gem.Level) };
            }
            uint id = Game.ItemsOf(Player).Items(PlayerInventories.Weapon1).Single().Id;
            Game.ItemsOf(Player).Change(PlayerInventories.Weapon1, id, item => item with
            { Sockets = gems.Select(g => new ItemSocket(SocketColour.White, Gem(g))).ToArray(),
                Links = [(byte)gems.Length] });
            return Game.GemSkillEffects(Player).Select(g => g.Id).ToArray();
        }

        public void Dispose()
        {
            Session.Invalidate();
            Session.OutputCompleted.GetAwaiter().GetResult();
            Player.Closed = true;
            requirements.Dispose();
            PlayerInventories.Forget(Player.Character.Name!);
            Lifetime.Stop(ex => throw ex);
            Game.CombatLifetime = previousLifetime;
            Program.SetGameLogic(previousLogic!);
            wire.Dispose();
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Expired_mine_never_counts_and_item_keeps_vanilla_count(bool expiredFirst)
    {
        var clock = new TestClock { At = 10 };
        using var fixture = new Fixture(clock);
        var player = fixture.Player;
        var placed = player.Placed;
        var expired = new PlacedSkills.Placed(1, 0, 0, default, true, 0, 10, DamagePacket.Empty, new Dictionary<uint, int>(), 0, 0, false, 0);
        var live = expired with { Id = 2, Mine = false, Until = 11, Triggering = true };
        foreach (var mine in expiredFirst ? new[] { expired, live } : new[] { live, expired })
            placed.All.Add(mine.Id, mine);
        Assert.Equal(0, placed.ActiveTrapMineCount(10));
        live.Triggering = false;
        Assert.Equal(1, placed.ActiveTrapMineCount(10));
        placed.All.Remove(1);
        live.TrapRearmAt = 10;
        foreach (int league in new[] { 0, 15 })
        foreach (double now in new[] { 9d, 10d })
        {
            var counts = new Dictionary<string, long>();
            OwnedCountItemStats.Capture(player, now, now, counts);
            var stats = new Dictionary<uint, int> { [Stat.DamagePlusPctForEachTrapAndMineActive] = 5, [PassiveBuffAuras.PerfectCrimeDamage] = league };
            OwnedCountItemStats.Apply(stats, Program.Stats, counts);
            Assert.Equal(5 + (now == 10 ? league : 0), stats[Stat.DamagePlusPct]);
        }
    }

    static DamagePacket Hit(DamageType type, double amount) => DamagePacket.Of(type, amount, amount);

    static readonly MethodInfo ScaleRfMethod = typeof(Game).GetMethod("ScaleRighteousFireDps", BindingFlags.NonPublic | BindingFlags.Static)!;
    static readonly MethodInfo DeathAuraDpsMethod = typeof(Game).GetMethod("DeathAuraDps", BindingFlags.NonPublic | BindingFlags.Static)!;
    static readonly MethodInfo CaptureBloodSpellMethod = typeof(Game).GetMethod("CaptureBloodSpell", BindingFlags.NonPublic | BindingFlags.Static)!;
    static readonly MethodInfo MitigateMonsterHitMethod = typeof(Game).GetMethod("MitigateMonsterHit", BindingFlags.NonPublic | BindingFlags.Static)!;
    static readonly MethodInfo PlacedSkillsTickMethod = typeof(Game).GetMethod("PlacedSkillsTick", BindingFlags.NonPublic | BindingFlags.Static)!;

    internal sealed class TestClock : IPlayerUpdateSchedule
    {
        public double At = 20;
        public double Now(Player player) => At;
        public Task Wait(int milliseconds, CancellationToken stopping)
        {
            stopping.ThrowIfCancellationRequested();
            At += milliseconds / 1000d;
            return Task.CompletedTask;
        }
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

    static double ScaleRf(double basis, Dictionary<uint, int> playerStats) =>
        (double)ScaleRfMethod.Invoke(null, [basis, playerStats, new Dictionary<uint, int>()])!;

    static double DeathAura(Dictionary<uint, int> playerStats, double basePerMin = 600) =>
        (double)DeathAuraDpsMethod.Invoke(null, [playerStats, new Dictionary<uint, int> { [Stat.BaseChaosDamageToDealPerMinute] = (int)basePerMin }, false])!;

    static double ExsanguinateDps(Player player, ushort skill, IReadOnlyDictionary<uint, int> caster, IReadOnlyDictionary<uint, int> own, double now)
    {
        var cast = CaptureBloodSpellMethod.Invoke(null, [player, skill, false, caster, own, 1.0, now, false, null, SkillDurationModifiers.Kinds.None]);
        Assert.NotNull(cast);
        return (double)cast!.GetType().GetProperty("Dps")!.GetValue(cast)!;
    }

    static DamagePacket Mitigate(SpawnedMonster target, DamagePacket packet, double now) =>
        (DamagePacket)MitigateMonsterHitMethod.Invoke(null, [target, packet, now, default(Penetration.PerType), 0, false, null, false])!;

    static Task TickPlaced(Player player, double now) => (Task)PlacedSkillsTickMethod.Invoke(null, [player, now])!;

    static SpawnedMonster NewMonster(uint id, (int X, int Y) at, double maxLife = 100_000, int evasion = 0) =>
        new("q1-target", new(at.X, at.Y, 0), 0, 0, (uint)maxLife)
        {
            ObjectId = id,
            Hostile = true,
            Life = (uint)maxLife,
            Level = 70,
            Variety = (Game.Monsters ??= new MonsterCatalog()).Find("Metadata/Monsters/Zombies/Zombie")!,
            Mods = new([], [], new(evasion == 0
                ? new Dictionary<uint, int> { [Stat.GlobalCannotCrit] = 1 }
                : new Dictionary<uint, int> { [Stat.GlobalCannotCrit] = 1, [Stat.BaseEvasionRating] = evasion })),
        };

    static void EquipActionFloor90Gloves(Player player, uint id = 9101)
    {
        var mod = Program.Items.Mods.ById("MutatedUniqueGlovesDex2ActionSpeedMinimum90")!;
        var gloves = ItemCatalog.Create(Program.Items.Find("Goathide Gloves")!) with
        {
            Mods = [new ItemMod(ModSection.Explicit, mod.Hash, [.. mod.Stats.Select(s => s.Min)])],
        };
        Game.ItemsOf(player).Put(PlayerInventories.Gloves, new(id, 0, 0, gloves));
        player.MarkStatsDirty(StatInput.Items);
        Game.MarkPlayerStats(player, PlayerStatStep.Sources);
    }

    [Fact]
    public void Vanilla_controls_keep_boolean_16787_and_isolate_pandemic_7672_from_league_dot_more()
    {
        var clock = new TestClock();
        using var fixture = new Fixture(clock);
        var player = fixture.Player;
        var previousAreaContext = Game.AreaUpdateContext.Value;
        Game.AreaUpdateContext.Value = new(fixture.Lifetime, clock);
        try
        {

        // 1. Two stock sources of 16787 (One Step Ahead 23225 + MutatedUniqueGlovesDex2ActionSpeedMinimum90) sum to 2,
        // yet vanilla 16787 stays strictly boolean (floor 0.90, not 0.02 and not 1.12).
        const ushort oneStepAhead = 23225;
        player.Character.ClassRow = 5;
        player.Character.MainAscendancy = new(new(AscendancyFamily.Normal, "Trickster", AscendancyCatalog.Revision), [oneStepAhead]);
        EquipActionFloor90Gloves(player);
        var vanillaGlovesAndNode = Game.CharacterPlayerStats(player);
        Assert.Equal(2, vanillaGlovesAndNode.GetValueOrDefault(Stat.ActionSpeedIsAtLeast90Pct));
        Assert.Equal(0, vanillaGlovesAndNode.GetValueOrDefault(PassiveBuffAuras.ActionSpeedMinimumPct));
        Assert.Equal(0.90, PlayerElementalAilments.ActionSpeedMinimumFactor(vanillaGlovesAndNode.GetValueOrDefault), 6);

        player.ElementalAilments.Reconcile(vanillaGlovesAndNode.GetValueOrDefault);
        player.ElementalAilments.Inflict(PlayerElementalAilments.Kind.Chill, 30, 4, clock.At, vanillaGlovesAndNode.GetValueOrDefault, new Random(1));
        Assert.Equal(0.90, Game.PlayerActionFactorFrom(player, vanillaGlovesAndNode.GetValueOrDefault), 6);
        player.ElementalAilments.Inflict(PlayerElementalAilments.Kind.Freeze, 100, 4, clock.At, vanillaGlovesAndNode.GetValueOrDefault, new Random(2));
        Assert.Equal(0.90, Game.PlayerActionFactorFrom(player, vanillaGlovesAndNode.GetValueOrDefault), 6);

        // Speed above 90% floor and NotAffectedByActionSpeedModifiers remain intact.
        var faster = new Dictionary<uint, int>(vanillaGlovesAndNode)
        {
            [Stat.HasTailwind] = 1,
            [Stat.ActionSpeedMinusPct] = -8,
            [Stat.ActionSpeedPlusPctWhileAffectedByHaste] = 15,
        };
        var fastPlayer = new Player(new(2, "fast-ctrl", 300, 300, 100, 100, null, []), 2, 1);
        fastPlayer.ElementalAilments.Reconcile(faster.GetValueOrDefault);
        Assert.Equal(1.23, Game.PlayerActionFactorFrom(fastPlayer, faster.GetValueOrDefault), 6);

        // Unallocated & unequipped control freezes to 0.
        var bare = new Dictionary<uint, int>();
        fastPlayer.ElementalAilments.Reconcile(bare.GetValueOrDefault);
        fastPlayer.ElementalAilments.Inflict(PlayerElementalAilments.Kind.Freeze, 100, 4, clock.At, bare.GetValueOrDefault, new Random(3));
        Assert.Equal(0, Game.PlayerActionFactorFrom(fastPlayer, bare.GetValueOrDefault), 6);

        // 2. Pandemic applies unless the league supplies its own bonus.
        const ushort pandemicNode = 12126;
        player.Character.Passives.Add(pandemicNode);
        player.MarkStatsDirty(StatInput.Passives);
        var withPandemic = Game.CharacterPlayerStats(player);
        Assert.Equal(40, withPandemic.GetValueOrDefault(Stat.TricksterDamageOverTimePlusPctFinal));
        Assert.Equal(0, withPandemic.GetValueOrDefault(PassiveBuffAuras.LeagueDamageOverTimeMorePct));
        Assert.Equal(1.4, DamageStats.DamageOverTimeMore(withPandemic.GetValueOrDefault), 6);
        Assert.Equal(1.4, DamageStats.SkillDotMore(DamageType.Chaos, withPandemic.GetValueOrDefault), 6);

        var dotBase = new Dictionary<uint, int>
        {
            [Stat.GlobalBleedOnHit] = 1,
            [Stat.GlobalPoisonOnHit] = 1,
            [Stat.BaseChanceToIgnitePct] = 100,
            [Stat.BaseChaosDamageToDealPerMinute] = 600,
        };
        var pandemicCombat = new Dictionary<uint, int>(dotBase) { [Stat.TricksterDamageOverTimePlusPctFinal] = 40 };
        var leagueCombat = new Dictionary<uint, int>(dotBase) { [PassiveBuffAuras.LeagueDamageOverTimeMorePct] = 25 };
        var both = new Dictionary<uint, int>(leagueCombat) { [Stat.TricksterDamageOverTimePlusPctFinal] = 40 };

        var phys = Hit(DamageType.Physical, 100);
        var fire = Hit(DamageType.Fire, 100);
        foreach (var (stats, factor) in new[] { (pandemicCombat, 1.4), (leagueCombat, 1.25), (both, 1.25) })
        {
            Assert.Equal(PanelAilmentMax("bleeding", phys, dotBase) * factor, PanelAilmentMax("bleeding", phys, stats), 6);
            Assert.Equal(PanelAilmentMax("poison", phys, dotBase) * factor, PanelAilmentMax("poison", phys, stats), 6);
            Assert.Equal(PanelAilmentMax("ignite", fire, dotBase) * factor, PanelAilmentMax("ignite", fire, stats), 6);
            Assert.Equal(100 * factor, ScaleRf(100, stats), 6);
            Assert.Equal(DeathAura(dotBase) * factor, DeathAura(stats), 6);
            Assert.Equal(Game.CausticGroundDps(dotBase.GetValueOrDefault, _ => 0) * factor,
                Game.CausticGroundDps(stats.GetValueOrDefault, _ => 0), 6);
        }
        both[Stat.CombinedAllDamageOverTimePlusPctFinal] = 20;
        Assert.Equal(150, ScaleRf(100, both), 6);

        // 3. League ActionSpeedMinimumPct = 112 overrides boolean 16787 = 2 under Freeze and Chill, preserves >112%.
        var floor112WithGloves = new Dictionary<uint, int>(vanillaGlovesAndNode)
        {
            [PassiveBuffAuras.ActionSpeedMinimumPct] = 112,
            [Stat.ActionSpeedMinusPct] = 30,
        };
        Assert.Equal(1.12, PlayerElementalAilments.ActionSpeedMinimumFactor(floor112WithGloves.GetValueOrDefault), 6);
        player.ElementalAilments.Reconcile(floor112WithGloves.GetValueOrDefault);
        player.ElementalAilments.Inflict(PlayerElementalAilments.Kind.Freeze, 100, 4, clock.At, floor112WithGloves.GetValueOrDefault, new Random(4));
        Assert.Equal(1.12, Game.PlayerActionFactorFrom(player, floor112WithGloves.GetValueOrDefault), 6);

        // Clear freeze from previous check cleanly on a fresh player before testing >112% speed.
        var freshFast112 = new Player(new(3, "fast-112", 300, 300, 100, 100, null, []), 3, 1);
        var faster112 = new Dictionary<uint, int>(floor112WithGloves)
        {
            [Stat.HasTailwind] = 1,
            [Stat.ActionSpeedMinusPct] = -8,
            [Stat.ActionSpeedPlusPctWhileAffectedByHaste] = 15,
        };
        freshFast112.ElementalAilments.Reconcile(faster112.GetValueOrDefault);
        Assert.Equal(1.23, Game.PlayerActionFactorFrom(freshFast112, faster112.GetValueOrDefault), 6);

        var unaffected = new Dictionary<uint, int>(floor112WithGloves) { [Stat.NotAffectedByActionSpeedModifiers] = 1 };
        Assert.Equal(1.0, PlayerElementalAilments.ActionSpeedMinimumFactor(unaffected.GetValueOrDefault), 6);
        }
        finally
        {
            Game.AreaUpdateContext.Value = previousAreaContext;
        }
    }

    [Fact]
    public async Task Perfect_crime_hooks_accelerate_trap_cooldown_rearm_and_exclude_triggering_trap_from_active_bonus()
    {
        var clock = new TestClock();
        using var fixture = new Fixture(clock);
        var player = fixture.Player;
        var previousAreaContext = Game.AreaUpdateContext.Value;
        Game.AreaUpdateContext.Value = new(fixture.Lifetime, clock);
        player.ProjectileRuntimeState = fixture.Session;
        player.Walk.Teleport(100, 100, clock.At);

        int cdr = 0, repeat = 0;
        using var statHook = GameEvents.PlayerStatSources.Add("Game", (p, s) =>
        {
            if (!ReferenceEquals(p, player)) return s;
            var next = new Dictionary<uint, int>(s) { [Stat.GlobalCannotCrit] = 1 };
            if (cdr != 0)
            {
                next[PassiveBuffAuras.PerfectCrimeDamage] = 15;
                next[Stat.DamagePlusPct] = next.GetValueOrDefault(Stat.DamagePlusPct) + 15 * player.Placed.ActiveTrapMineCount(clock.At);
            }
            if (cdr != 0) next[Stat.PlacingTrapsCooldownRecoveryPlusPct] = cdr;
            if (repeat != 0) next[Stat.TrapPctChanceToTriggerTwice] = repeat;
            return next;
        });

        try
        {
            ushort seismicTrap = Assert.Single(fixture.Equip(("Seismic Trap", 1)));
            var baseCooldown = Game.CooldownForSkill(player, seismicTrap);
            Assert.NotNull(baseCooldown);

            cdr = 50;
            player.MarkStatsDirty(StatInput.Items);
            Game.MarkPlayerStats(player, PlayerStatStep.Sources);
            var accelerated = Game.CooldownForSkill(player, seismicTrap);
            Assert.NotNull(accelerated);
            Assert.Equal((baseCooldown!.Value.BaseMilliseconds / 1000.0) / 1.5,
                (accelerated!.Value.BaseMilliseconds / 1000.0) / accelerated.Value.RecoveryRate, 6);

            ushort fireTrap = Assert.Single(fixture.Equip(("Fire Trap", 1)));
            int baseDamagePct = Game.CharacterPlayerStats(player).GetValueOrDefault(Stat.DamagePlusPct);

            // Throw 3 Fire Traps sequentially at disjoint coordinates so they can be triggered independently:
            // trap #1 is thrown when 0 are active, #2 when 1 is active, #3 when 2 are active.
            fixture.Session.AdvanceTo(ProjectileRuntime.Time(clock.At));
            Assert.True(await Game.CastGemSkill(player, fireTrap, (100, 100), (70, 100)));
            Assert.True(await Game.CastGemSkill(player, fireTrap, (100, 100), (100, 100)));
            Assert.True(await Game.CastGemSkill(player, fireTrap, (100, 100), (130, 100)));
            Assert.Equal(3, player.Placed.All.Count);
            Assert.Equal(3, player.Placed.ActiveTrapMineCount(clock.At));
            var ordered = player.Placed.All.Values.OrderBy(p => p.At.X).ToArray();
            var trap1 = ordered[0];
            var trap2 = ordered[1];
            var trap3 = ordered[2];

            // Active character stats see all 3 armed traps (+45%).
            int statsWithThree = Game.CharacterPlayerStats(player).GetValueOrDefault(Stat.DamagePlusPct);
            Assert.Equal(baseDamagePct + 45, statsWithThree);

            // Advance until all 3 traps arm; spawn a monster ONLY at trap1 so trap1 explodes while #2 and #3 remain active.
            // Trap1 must exclude itself -> sees 2 active traps (+30%, not throw-time 0% and not 3 traps +45%).
            clock.At = ordered.Max(t => t.Armed) + 0.05;
            fixture.Session.AdvanceTo(ProjectileRuntime.Time(clock.At));
            var target1 = NewMonster(8101, trap1.At);
            player.Area.Monsters[target1.ObjectId] = target1;
            await TickPlaced(player, clock.At);
            Assert.Equal(2, player.Placed.All.Count);
            Assert.Equal(baseDamagePct + 30, Game.CharacterPlayerStats(player).GetValueOrDefault(Stat.DamagePlusPct));
            var ground1 = Assert.Single(player.Placed.Grounds);

            // Remove trap2 via expiry or cleanup so only trap3 remains, then trigger trap3 alone:
            // Trap3 was thrown when 2 traps were active, yet now sees 0 active traps (+0%).
            player.Placed.Grounds.Clear();
            player.Placed.All.Remove(trap2.Id);
            player.Area.Monsters.Clear();
            var target3 = NewMonster(8103, trap3.At);
            player.Area.Monsters[target3.ObjectId] = target3;
            await TickPlaced(player, clock.At);
            Assert.Empty(player.Placed.All);
            var ground3 = Assert.Single(player.Placed.Grounds);
            Assert.Equal(1.30, ground1.DamagePerSecond / ground3.DamagePerSecond, 4);
            Assert.Equal(statsWithThree - 45, Game.CharacterPlayerStats(player).GetValueOrDefault(Stat.DamagePlusPct));

            // Repeating trap (35% chance, forced 100% in hook): a single trap triggers, rearms without counting itself
            // during its trigger or re-arm window, then becomes active once re-armed, and excludes itself on the 2nd trigger.
            player.Placed.Grounds.Clear();
            player.Area.Monsters.Clear();
            repeat = 100;
            Game.MarkPlayerStats(player, PlayerStatStep.Sources);
            Assert.True(await Game.CastGemSkill(player, fireTrap, (100, 100), (100, 100)));
            var repeating = Assert.Single(player.Placed.All.Values);
            clock.At = repeating.Armed + 0.05;
            fixture.Session.AdvanceTo(ProjectileRuntime.Time(clock.At));
            var repeatTarget = NewMonster(8104, repeating.At);
            player.Area.Monsters[repeatTarget.ObjectId] = repeatTarget;
            await TickPlaced(player, clock.At);
            Assert.Single(player.Placed.All);
            Assert.True(repeating.TrapRearmAt > clock.At);
            Assert.Equal(0, player.Placed.ActiveTrapMineCount(clock.At));
            var groundFirst = Assert.Single(player.Placed.Grounds);
            Assert.Equal(ground3.DamagePerSecond, groundFirst.DamagePerSecond, 6);

            clock.At = repeating.TrapRearmAt + 0.05;
            Assert.Equal(1, player.Placed.ActiveTrapMineCount(clock.At));
            player.Placed.Grounds.Clear();
            await TickPlaced(player, clock.At);
            Assert.Empty(player.Placed.All);
            var groundSecond = Assert.Single(player.Placed.Grounds);
            Assert.Equal(ground3.DamagePerSecond, groundSecond.DamagePerSecond, 6);

            // Projectile trap (Fireball + Trap Support): throw #1 (0 active) and #2 (1 active), trigger #1 -> sees #2 (+15%),
            // whereas triggering #2 alone sees 0 active (+0%).
            repeat = 0;
            player.Placed.Grounds.Clear();
            player.Area.Monsters.Clear();
            ushort fireballTrap = Assert.Single(fixture.Equip(("Fireball", 1), ("Trap Support", 1)));
            Assert.True(await Game.CastGemSkill(player, fireballTrap, (100, 100), (75, 100)));
            Assert.True(await Game.CastGemSkill(player, fireballTrap, (100, 100), (125, 100)));
            var projTraps = player.Placed.All.Values.OrderBy(p => p.At.X).ToArray();
            clock.At = projTraps.Max(t => t.Armed) + 0.05;
            fixture.Session.AdvanceTo(ProjectileRuntime.Time(clock.At));

            var projTarget1 = NewMonster(8201, projTraps[0].At, 10_000);
            player.Area.Monsters[projTarget1.ObjectId] = projTarget1;
            await TickPlaced(player, clock.At);
            fixture.Session.AdvanceTo(ProjectileRuntime.Time(clock.At + 0.02));
            uint dmgWithOneOtherTrap = projTarget1.MaxLife - projTarget1.Life;

            player.Area.Monsters.Clear();
            var projTarget2 = NewMonster(8202, projTraps[1].At, 10_000);
            player.Area.Monsters[projTarget2.ObjectId] = projTarget2;
            await TickPlaced(player, clock.At);
            fixture.Session.AdvanceTo(ProjectileRuntime.Time(clock.At + 0.02));
            uint dmgWhenAlone = projTarget2.MaxLife - projTarget2.Life;
            Assert.True(dmgWithOneOtherTrap > dmgWhenAlone);
        }
        finally
        {
            Game.AreaUpdateContext.Value = previousAreaContext;
        }
    }

    [Fact]
    public async Task Measured_retaliation_hooks_scale_physical_dot_maim_bleeding_and_apply_hidden_outgoing_weakening()
    {
        var clock = new TestClock();
        using var fixture = new Fixture(clock);
        var player = fixture.Player;
        var previousAreaContext = Game.AreaUpdateContext.Value;
        Game.AreaUpdateContext.Value = new(fixture.Lifetime, clock);
        player.Walk.Teleport(100, 100, clock.At);
        try
        {

        // 1. 25% more Physical DoT scales Bleed and Exsanguinate / Physical DoT, leaving Poison, Ignite, RF, Caustic unchanged.
        var physBase = new Dictionary<uint, int>
        {
            [Stat.GlobalBleedOnHit] = 1,
            [Stat.GlobalPoisonOnHit] = 1,
            [Stat.BaseChanceToIgnitePct] = 100,
            [Stat.BaseChaosDamageToDealPerMinute] = 600,
        };
        var physMore25 = new Dictionary<uint, int>(physBase) { [Stat.CombinedPhysicalDamageOverTimePlusPctFinal] = 25 };
        var physPacket = Hit(DamageType.Physical, 100);
        var firePacket = Hit(DamageType.Fire, 100);
        Assert.Equal(PanelAilmentMax("bleeding", physPacket, physBase) * 1.25, PanelAilmentMax("bleeding", physPacket, physMore25), 4);
        Assert.Equal(PanelAilmentMax("poison", physPacket, physBase), PanelAilmentMax("poison", physPacket, physMore25), 6);
        Assert.Equal(PanelAilmentMax("ignite", firePacket, physBase), PanelAilmentMax("ignite", firePacket, physMore25), 6);
        Assert.Equal(ScaleRf(100, physBase), ScaleRf(100, physMore25), 6);
        Assert.Equal(Game.CausticGroundDps(physBase.GetValueOrDefault, _ => 0),
            Game.CausticGroundDps(physMore25.GetValueOrDefault, _ => 0), 6);

        ushort exsang = Assert.Single(fixture.Equip(("Exsanguinate", 1)));
        var exsangOwn = Game.SupportedSkill(player, exsang).Stats;
        Assert.Equal(ExsanguinateDps(player, exsang, physBase, exsangOwn, clock.At) * 1.25,
            ExsanguinateDps(player, exsang, physMore25, exsangOwn, clock.At), 6);

        // 2. Attacks Maim Bleeding enemies (+10% phys taken), spells do not, non-bleeding enemies are not Maimed,
        // and +55% inc hit/ailment vs bleeding applies on bleeding targets only.
        const uint cleanId = 9301, bleedId = 9302;
        var cleanMob = NewMonster(cleanId, (104, 100));
        var bleedingMob = NewMonster(bleedId, (106, 100));
        player.Area.Monsters[cleanId] = cleanMob;
        player.Area.Monsters[bleedId] = bleedingMob;

        Assert.NotNull(Game.BleedOnHitLocked(player, bleedId, bleedingMob,
            new MonsterIgnites.Settings(100, 20, 20, 20, 20, 5), false, clock.At, reflect: false));

        var maimStats = new Dictionary<uint, int>
        {
            [Stat.MaimBleedingEnemiesOnHitPct] = 100,
            [Stat.SupportMaimedEnemiesPhysicalDamageTakenPlusPct] = 10,
            [Stat.HitAndAilmentDamagePlusPctVsBleedingEnemies] = 55,
        };
        // Non-bleeding enemy is NOT Maimed by 3628.
        Game.HitDebuffsOnHitLocked(cleanMob, maimStats.GetValueOrDefault, spell: false, critical: false, clock.At, new Random(1));
        Assert.False(cleanMob.MaimedUntil > clock.At);
        // Spell hit on bleeding enemy does NOT Maim either.
        Game.HitDebuffsOnHitLocked(bleedingMob, maimStats.GetValueOrDefault, spell: true, critical: false, clock.At, new Random(1));
        Assert.False(bleedingMob.MaimedUntil > clock.At);
        // Attack hit on bleeding enemy Maims and applies +10% physical damage taken.
        Game.HitDebuffsOnHitLocked(bleedingMob, maimStats.GetValueOrDefault, spell: false, critical: false, clock.At, new Random(1));
        Assert.True(bleedingMob.MaimedUntil > clock.At);
        Assert.Equal(10, Game.MaimedPhysicalTaken(bleedingMob, clock.At));
        Assert.Equal(110, Game.MonsterTakesRolled(bleedingMob, Hit(DamageType.Physical, 100), spell: false, now: clock.At));
        Assert.Equal(55L, Game.ContactDamage(player, bleedingMob, clock.At, maimStats).HitIncrease);
        Assert.Equal(0L, Game.ContactDamage(player, cleanMob, clock.At, maimStats).HitIncrease);

        // 3. Hidden -12% outgoing damage debuff (×0.88 on all outgoing damage while bleeding from owner).
        player.Pools = new(100, 10_000, 10_000, 2, 0);
        player.PlayerLife = 10_000;
        var golemDef = Game.GolemData.Find("SummonStoneGolem")!;
        var golemBody = new SpawnedMonster("golem", new(103, 100, 0), 1, 0, 10_000)
        {
            ObjectId = 9390,
            Variety = Game.Monsters.Find(golemDef.Variety),
        };
        var golem = new GolemState.Golem(9390, golemBody, golemDef, 0);
        player.Area.Monsters[9390] = golemBody;
        player.Golems.All[9390] = golem;

        var decoyGem = ItemCatalog.Create(Program.Items.Find("Decoy Totem")!);
        var wand = ItemCatalog.Create(Program.Items.Find("Driftwood Wand")!, [new(SocketColour.White, decoyGem)], [1]);
        var items = Game.ItemsOf(player);
        foreach (var e in items.EquipmentSnapshot().ToList()) items.Remove(e.Row, e.Item.Id);
        items.Put(PlayerInventories.Weapon1, new(1, 0, 0, wand));
        var decoySource = Game.GemSkillEffects(player).Single(g => g.Name == "Decoy Totem");
        Assert.NotNull(await Game.CreateTotem(player, decoySource.Id, decoySource.Effect, decoySource.Level,
            Game.TotemVariety(player, decoySource.Effect)!, (104, 100)));
        var decoy = Assert.Single(player.Totems.All);

        int weakenPct = 0;
        using var statHook = GameEvents.PlayerStatSources.Add("Game", (p, s) =>
        {
            var next = new Dictionary<uint, int>(s) { [Stat.CannotEvade] = 1 };
            if (ReferenceEquals(p, player) && weakenPct != 0)
                next[PassiveBuffAuras.BleedAppliedEnemyDamageFinalPct] = weakenPct;
            return next;
        });

        // Baseline: bleedingMob deals 1.0x when passive stat is inactive.
        const uint debuffEnemyId = 9350;
        var debuffEnemy = NewMonster(debuffEnemyId, (102, 100));
        player.Area.Monsters[debuffEnemyId] = debuffEnemy;
        var exposure = new Game.PlayerAuraExposure();
        double? baseline = null;
        void CheckDots(double factor, double at)
        {
            Assert.Equal(100 * factor, MapEssences.HysteriaDot(player, debuffEnemy, Hit(DamageType.Fire, 100), at)[DamageType.Fire].Min, 6);
            var mana = player.PlayerMana;
            exposure.SiphonManaCarry = 0;
            Game.StepManaSiphonLocked(player, debuffEnemy, exposure, 1, at);
            Assert.Equal(Math.Max(0, (int)mana - (int)(player.Pools.Mana * 0.1)), (int)player.PlayerMana);
            player.PlayerMana = mana;
            baseline ??= exposure.SiphonDps;
            Assert.True(baseline > 0);
            Assert.Equal(baseline.Value * factor, exposure.SiphonDps, 6);
        }
        var enemyAttack = new MonsterAttack(1, 1.0, 20, DamagePacket.Of(DamageType.Fire, 1000, 1000)
            .Add(DamageType.Physical, new(200, 200)))
        {
            Spell = true,
            AlwaysBleedsOnHit = true,
            Ailments = new(100, 0, 0, 0, 0, 0),
        };
        var enemyPhysAttack = new MonsterAttack(2, 1.0, 20, DamagePacket.Of(DamageType.Physical, 50, 50));

        Assert.NotNull(Game.BleedOnHitLocked(player, debuffEnemyId, debuffEnemy,
            new MonsterIgnites.Settings(100, 10, 10, 10, 10, 5), false, clock.At, reflect: false));
        Assert.Equal(1.0, Game.BleedWeakenedDamageFactor(player, debuffEnemy, clock.At), 6);
        CheckDots(1.0, clock.At);

        var stockHit = Game.CommitMonsterHitLocked(player, debuffEnemyId, debuffEnemy, enemyAttack, clock.At, (100, 100), (102, 100), false)!;
        double stockIgnite = player.ElementalAilments.Magnitude(PlayerElementalAilments.Kind.Ignite, clock.At);
        double stockMonsterBleed = player.IncomingAilments.BleedPerSecond(clock.At);

        // Allocate/enable -12% weakening and inflict a 5s bleed -> outgoing damage drops to 0.88x across all targets.
        weakenPct = -12;
        Game.MarkPlayerStats(player, PlayerStatStep.Sources);
        Assert.NotNull(Game.BleedOnHitLocked(player, debuffEnemyId, debuffEnemy,
            new MonsterIgnites.Settings(100, 10, 10, 10, 10, 5), false, clock.At, reflect: false));
        Assert.Equal(0.88, Game.BleedWeakenedDamageFactor(player, debuffEnemy, clock.At), 6);
        CheckDots(0.88, clock.At);

        player.PlayerLife = 10_000;
        player.ElementalAilments.Clear();
        player.IncomingAilments.Clear();
        var weakHit = Game.CommitMonsterHitLocked(player, debuffEnemyId, debuffEnemy, enemyAttack, clock.At, (100, 100), (102, 100), false)!;
        double weakIgnite = player.ElementalAilments.Magnitude(PlayerElementalAilments.Kind.Ignite, clock.At);
        double weakMonsterBleed = player.IncomingAilments.BleedPerSecond(clock.At);
        Assert.Equal(Math.Round(stockHit.Damage * 0.88), weakHit.Damage);
        Assert.Equal(0.88, weakIgnite / stockIgnite, 6);
        Assert.Equal(0.88, weakMonsterBleed / stockMonsterBleed, 6);

        // Golem outgoing hit reduction (0.88x vs 1.00x).
        var golemAttack = new MonsterAttack(3, 1.0, 20, DamagePacket.Of(DamageType.Fire, 100, 100)) { Spell = true };
        Assert.True(Game.GolemTakeHitLocked(player, golem, debuffEnemyId, debuffEnemy, golemAttack, clock.At));
        uint golemWeak = golemBody.MaxLife - golemBody.Life;

        // Decoy Totem outgoing hit reduction (0.88x vs 1.00x).
        uint decoyBeforeWeak = decoy.Life;
        Assert.True(Game.DecoyTakeHitLocked(player, decoy, debuffEnemy, enemyPhysAttack, clock.At, 1));
        uint decoyWeak = decoyBeforeWeak - decoy.Life;
        Assert.True(decoyWeak > 0);

        // Refresh bleed at +3s (extends expiry to +8s): stays active past initial +5s expiry.
        Assert.NotNull(Game.BleedOnHitLocked(player, debuffEnemyId, debuffEnemy,
            new MonsterIgnites.Settings(100, 10, 10, 10, 10, 5), false, clock.At + 3, reflect: false));
        Assert.Equal(0.88, Game.BleedWeakenedDamageFactor(player, debuffEnemy, clock.At + 6), 6);
        CheckDots(0.88, clock.At + 6);

        // Resetting the node removes the debuff immediately even while bleed is running.
        weakenPct = 0;
        Game.MarkPlayerStats(player, PlayerStatStep.Sources);
        Assert.Equal(1.0, Game.BleedWeakenedDamageFactor(player, debuffEnemy, clock.At + 6), 6);
        CheckDots(1.0, clock.At + 6);

        golemBody.Life = golemBody.MaxLife;
        Assert.True(Game.GolemTakeHitLocked(player, golem, debuffEnemyId, debuffEnemy, golemAttack, clock.At + 6));
        uint golemStock = golemBody.MaxLife - golemBody.Life;
        Assert.Equal(Math.Round(golemStock * 0.88), golemWeak);

        decoy.Life = decoy.MaxLife;
        uint decoyBeforeStock = decoy.Life;
        Assert.True(Game.DecoyTakeHitLocked(player, decoy, debuffEnemy, enemyPhysAttack, clock.At + 6, 1));
        uint decoyStock = decoyBeforeStock - decoy.Life;
        Assert.Equal(Math.Round(decoyStock * 0.88), decoyWeak);

        // Re-enable node, confirm natural bleed expiration at +8s clears the debuff.
        weakenPct = -12;
        Game.MarkPlayerStats(player, PlayerStatStep.Sources);
        Assert.Equal(0.88, Game.BleedWeakenedDamageFactor(player, debuffEnemy, clock.At + 7.5), 6);
        CheckDots(0.88, clock.At + 7.5);
        Assert.Equal(1.0, Game.BleedWeakenedDamageFactor(player, debuffEnemy, clock.At + 8.1), 6);
        CheckDots(1.0, clock.At + 8.1);
        }
        finally
        {
            Game.AreaUpdateContext.Value = previousAreaContext;
        }
    }
}

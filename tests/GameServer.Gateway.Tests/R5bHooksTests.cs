using System.Reflection;
using GameServer.Core.Accounts;
using GameServer.Modding;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

// #39 (R5-B): core hooks for Bane of Legends (ailments + skill DoTs), Worthy Foe (taunted damage vs non-taunt
// targets on top of base 0.9x), and War Bringer (crit physical attack min/max before conversion & ailments).
public sealed class R5bHooksTests : IDisposable
{
    readonly IGameLogic? previousLogic = Program.GameLogicOrNull;
    readonly IModuleLifetime? previousLifetime = Game.CombatLifetime;
    readonly ModuleLifetime lifetime = new("Game");
    readonly List<Player> players = [];

    public R5bHooksTests()
    {
        Game.CombatLifetime = lifetime;
        Program.SetGameLogic(new GameServer.Modules.Game.GameLogic());
    }

    Player CreatePlayer(InstanceState instance, CaptureWire wire)
    {
        string name = $"r5b-{Guid.NewGuid():N}";
        var player = new Player(new(1, name, 300, 300, 100, 100, null, []), 1, 1)
        {
            Instance = instance,
            Character = { Name = name, Experience = CharacterStats.ExperienceFor(90) },
            LeagueModule = new(new GameServer.Core.Accounts.League("test", "Standard", false, false), new HashSet<string>(["Game"])),
            Connection = { Session = new("r5b", wire.Stream, wire.ServerCiphers), Driven = new(), PlayerSent = true, LockstepClient = false },
            PlayerLife = 1000,
        };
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
            PlayerInventories.Forget(player.Character.Name!);
        }
        lifetime.Stop(ex => throw ex);
        Game.CombatLifetime = previousLifetime;
        Program.SetGameLogic(previousLogic!);
    }

    sealed class FixedRandom(double sample = 0) : Random
    {
        public override int Next(int maxValue) => maxValue <= 1 ? 0 : Math.Clamp((int)Math.Floor(sample * maxValue), 0, maxValue - 1);
        public override int Next(int minValue, int maxValue) => maxValue <= minValue ? minValue : Math.Clamp(minValue + Next(maxValue - minValue), minValue, maxValue - 1);
        public override double NextDouble() => sample;
    }

    static Func<uint, int> With(params (uint Stat, int Value)[] stats) =>
        stat => stats.Where(s => s.Stat == stat).Sum(s => s.Value);

    static Dictionary<uint, int> Dict(params (uint Stat, int Value)[] stats) =>
        stats.GroupBy(s => s.Stat).ToDictionary(g => g.Key, g => g.Sum(s => s.Value));

    [Fact]
    public void Bane_of_Legends_scales_skill_dots_once_on_recent_kill_and_ailments_without_double_scaling()
    {
        var scaleRf = typeof(Game).GetMethod("ScaleRighteousFireDps", BindingFlags.NonPublic | BindingFlags.Static)!;
        var deathAuraDps = typeof(Game).GetMethod("DeathAuraDps", BindingFlags.NonPublic | BindingFlags.Static)!;

        // DamageStats.KilledRecentlyMore & SkillDotMore stay 1.0 until HaveKilledRecently != 0.
        Assert.Equal(1.0, DamageStats.KilledRecentlyMore(With((Slayer.MoreIfKilledRecently, 15))), 9);
        Assert.Equal(1.0, DamageStats.SkillDotMore(DamageType.Fire, With((Slayer.MoreIfKilledRecently, 15))), 9);
        var killedStats = Dict(
            (Slayer.MoreIfKilledRecently, 15),
            (Slayer.MoreVsUnique, 35),
            (Slayer.HaveKilledRecently, 1));
        Assert.Equal(1.15, DamageStats.KilledRecentlyMore(key => killedStats.GetValueOrDefault(key)), 9);
        Assert.Equal(1.15, DamageStats.SkillDotMore(DamageType.Fire, key => killedStats.GetValueOrDefault(key)), 9);
        Assert.Equal(1.15, DamageStats.SkillDotMore(DamageType.Chaos, key => killedStats.GetValueOrDefault(key)), 9);

        // CausticGround, RighteousFire (ScaleRighteousFireDps) and DeathAuraDps each multiply by 1.15 once.
        var noKill = Dict((Stat.BaseChaosDamageToDealPerMinute, 600), (Slayer.MoreIfKilledRecently, 15), (Slayer.MoreVsUnique, 35));
        var withKill = Dict((Stat.BaseChaosDamageToDealPerMinute, 600), (Slayer.MoreIfKilledRecently, 15), (Slayer.MoreVsUnique, 35), (Slayer.HaveKilledRecently, 1));
        double baseCaustic = Game.CausticGroundDps(key => noKill.GetValueOrDefault(key), _ => 0);
        double killedCaustic = Game.CausticGroundDps(key => withKill.GetValueOrDefault(key), _ => 0);
        Assert.Equal(baseCaustic * 1.15, killedCaustic, 6);

        double baseRf = (double)scaleRf.Invoke(null, [100d, noKill, new Dictionary<uint, int>()])!;
        double killedRf = (double)scaleRf.Invoke(null, [100d, withKill, new Dictionary<uint, int>()])!;
        Assert.Equal(100d, baseRf, 6);
        Assert.Equal(115d, killedRf, 6);

        double baseDeath = (double)deathAuraDps.Invoke(null, [noKill, new Dictionary<uint, int> { [Stat.BaseChaosDamageToDealPerMinute] = 600 }, false])!;
        double killedDeath = (double)deathAuraDps.Invoke(null, [withKill, new Dictionary<uint, int> { [Stat.BaseChaosDamageToDealPerMinute] = 600 }, false])!;
        Assert.Equal(10d, baseDeath, 6);
        Assert.Equal(11.5, killedDeath, 6);

        // Outgoing ailments (Ignite, Bleed, Poison): scale by MoreVsUnique (unique only) * MoreIfKilledRecently (once!).
        using var wire = new CaptureWire();
        var player = CreatePlayer(new(), wire);
        const double now = 20.0;
        var cases = new (bool Unique, bool Killed, double ExpectedFactor)[]
        {
            (false, false, 1.0),
            (true, false, 1.35),
            (false, true, 1.15),
            (true, true, 1.35 * 1.15),
        };
        var igniteSettings = new MonsterIgnites.Settings(100, 100, 100, 100, 100, 4);
        var bleedSettings = new MonsterIgnites.Settings(100, 100, 100, 100, 100, 5, Stacks: 1);
        var poisonSettings = new MonsterPoisons.Settings(100, Min: 100, Max: 100, CriticalMin: 100, CriticalMax: 100, Seconds: 2, WeaponChance: 100);
        var poisonHit = DamagePacket.Of(DamageType.Physical, 100, 100);

        foreach (var (unique, killed, factor) in cases)
        {
            var stats = killed ? withKill : noKill;
            var rarity = unique ? MonsterRarity.Unique : MonsterRarity.Normal;
            var igniteTarget = new SpawnedMonster("ign", new(110, 100, 0), 1, 0, 10_000) { Rarity = rarity, Hostile = true };
            var bleedTarget = new SpawnedMonster("bld", new(111, 100, 0), 1, 0, 10_000) { Rarity = rarity, Hostile = true };
            var poisonTarget = new SpawnedMonster("psn", new(112, 100, 0), 1, 0, 10_000) { Rarity = rarity, Hostile = true };

            Assert.NotNull(Game.IgniteOnHitLocked(player, 0xA001, igniteTarget, igniteSettings, critical: false, now,
                default, out double igniteDps, playerIgnite: true, ownIgnite: true, playerStats: stats));
            Assert.Equal(100 * factor, igniteDps, 6);

            Assert.NotNull(Game.BleedOnHitLocked(player, 0xA002, bleedTarget, bleedSettings, critical: false, now,
                reflect: false, playerOwned: true, playerStats: stats));
            Assert.Equal(100 * factor, bleedTarget.Bleeds.PerSecond(now), 6);

            Assert.True(Game.TryPoisonOnHitLocked(player, poisonTarget, poisonHit, spell: false, critical: false,
                stats, null, poisonSettings, now, new FixedRandom(0), default, out double poisonDps, out _, playerOwned: true));
            Assert.Equal(100 * factor, poisonDps, 6);
        }

        // Non-player ailments (minion/Shaper apparition) must NOT get Slayer's multipliers.
        var minionTarget = new SpawnedMonster("min-ign", new(113, 100, 0), 1, 0, 10_000) { Rarity = MonsterRarity.Unique, Hostile = true };
        Assert.NotNull(Game.IgniteOnHitLocked(player, 0xA004, minionTarget, igniteSettings, critical: false, now,
            default, out double minionIgniteDps, playerIgnite: false, ownIgnite: false, playerStats: withKill));
        Assert.Equal(100.0, minionIgniteDps, 6);
        var minionBleedTarget = new SpawnedMonster("min-bld", new(114, 100, 0), 1, 0, 10_000) { Rarity = MonsterRarity.Unique, Hostile = true };
        Assert.NotNull(Game.BleedOnHitLocked(player, 0xA005, minionBleedTarget, bleedSettings, critical: false, now,
            reflect: false, playerOwned: false, playerStats: withKill));
        Assert.Equal(100.0, minionBleedTarget.Bleeds.PerSecond(now), 6);
    }

    [Fact]
    public async Task Worthy_Foe_applies_independent_multiplier_on_top_of_taunt_against_all_non_taunt_targets()
    {
        using var champWire = new CaptureWire();
        using var allyWire = new CaptureWire();
        var instance = new InstanceState();
        var champ = CreatePlayer(instance, champWire);
        var ally = CreatePlayer(instance, allyWire);
        instance.AddPlayer(champ);
        instance.AddPlayer(ally);
        champ.Pools = new(100, 10_000, 10_000, 2, 0, Strength: 1000, Dexterity: 1000, Intelligence: 1000);
        ally.Pools = new(100, 10_000, 10_000, 2, 0);
        champ.PlayerLife = 10_000;
        ally.PlayerLife = 10_000;
        using var requirements = GameEvents.RequirementExemptions.Add("Game",
            p => ReferenceEquals(p, champ) ? [.. Game.ItemsOf(p).EquipmentSnapshot().Select(e => e.Item.Id)] : []);
        champ.Walk.Teleport(100, 100, 10);
        ally.Walk.Teleport(105, 100, 10);
        champ.Instance.Presence.AddPlayer(champ);
        champ.Instance.Presence.AddPlayer(ally);

        int worthyFoePct = 0;
        using var statHook = GameEvents.PlayerStatSources.Add("Game", (p, s) =>
        {
            var next = new Dictionary<uint, int>(s) { [Stat.CannotEvade] = 1, [Stat.ChanceToEvadeAttacksPct] = -1000 };
            if (ReferenceEquals(p, champ) && worthyFoePct != 0)
                next[Stat.TauntedEnemiesDamagePlusPctFinalVsNonTauntTarget] = worthyFoePct;
            return next;
        });

        const uint enemyId = 0xE100;
        double now = Game.AreaTime(champ);
        var attack = new MonsterAttack(1, 1.0, 20, DamagePacket.Of(DamageType.Fire, 1000, 1000))
        {
            Spell = true,
            Ailments = new(100, 0, 0, 0, 0, 0),
        };
        var enemy = new SpawnedMonster("taunted", new(102, 100, 0), 1, 0, 10_000)
        {
            Hostile = true,
            ObjectId = enemyId,
            TauntingPlayerId = champ.Id,
            TauntedUntil = now + 10,
            Mods = new([], [], new(new Dictionary<uint, int> { [Stat.GlobalCannotCrit] = 1 })),
        };
        champ.Area.Monsters[enemyId] = enemy;

        // Even a Golem sharing the exact numeric Id as champ must be treated as a distinct entity (non-taunt target).
        var golemDef = Game.GolemData.Find("SummonStoneGolem")!;
        var golemBody = new SpawnedMonster("golem", new(103, 100, 0), 1, 0, 10_000)
        {
            ObjectId = champ.Id,
            Variety = Game.Monsters.Find(golemDef.Variety),
        };
        var golem = new GolemState.Golem(champ.Id, golemBody, golemDef, 0);
        champ.Area.Monsters[champ.Id] = golemBody;
        champ.Golems.All[champ.Id] = golem;

        var decoyGem = ItemCatalog.Create(Program.Items.Find("Decoy Totem")!);
        var wand = ItemCatalog.Create(Program.Items.Find("Driftwood Wand")!, [new(SocketColour.White, decoyGem)], [1]);
        var items = Game.ItemsOf(champ);
        foreach (var e in items.EquipmentSnapshot().ToList()) items.Remove(e.Row, e.Item.Id);
        items.Put(PlayerInventories.Weapon1, new(1, 0, 0, wand));
        var decoySource = Game.GemSkillEffects(champ).Single(g => g.Name == "Decoy Totem");
        var decoyVariety = Game.TotemVariety(champ, decoySource.Effect)!;
        Assert.NotNull(await Game.CreateTotem(champ, decoySource.Id, decoySource.Effect, decoySource.Level, decoyVariety, (104, 100)));
        var decoy = Assert.Single(champ.Totems.All);

        // Vanilla Taunt (worthyFoePct = 0): taunter takes 1.0x, non-taunt targets take 0.9x.
        Assert.Equal(1.0, Game.TauntedDamageAgainstFactor(champ, enemyId, enemy, champ, now), 9);
        Assert.Equal(0.9, Game.TauntedDamageAgainstFactor(ally, enemyId, enemy, ally, now), 9);
        Assert.Equal(0.9, Game.TauntedDamageAgainstFactor(champ, enemyId, enemy, golem, now), 9);
        Assert.Equal(0.9, Game.TauntedDamageAgainstFactor(champ, enemyId, enemy, decoy, now), 9);

        // Worthy Foe (-20%): independent x0.80 stacked on base x0.90 = x0.72 against ally, minion & totem!
        worthyFoePct = -20;
        Game.MarkPlayerStats(champ, PlayerStatStep.Sources);
        Assert.Equal(1.0, Game.TauntedDamageAgainstFactor(champ, enemyId, enemy, champ, now), 9);
        Assert.Equal(0.72, Game.TauntedDamageAgainstFactor(ally, enemyId, enemy, ally, now), 9);
        Assert.Equal(0.72, Game.TauntedDamageAgainstFactor(champ, enemyId, enemy, golem, now), 9);
        Assert.Equal(0.72, Game.TauntedDamageAgainstFactor(champ, enemyId, enemy, decoy, now), 9);

        // Real incoming hits: direct hit + Ignite against taunter = 1.0x; against ally = 0.72x; minion & totem = 0.72x.
        champ.PlayerLife = 10_000;
        ally.PlayerLife = 10_000;
        var champOutcome = Game.CommitMonsterHitLocked(champ, enemyId, enemy, attack, now, (100, 100), (102, 100), false);
        var allyOutcome = Game.CommitMonsterHitLocked(ally, enemyId, enemy, attack, now, (105, 100), (102, 100), false);
        Assert.NotNull(champOutcome);
        Assert.NotNull(allyOutcome);
        Assert.Equal(1000, champOutcome.Damage);
        Assert.Equal(720, allyOutcome.Damage);
        Assert.Equal(0.72, ally.ElementalAilments.Magnitude(PlayerElementalAilments.Kind.Ignite, now)
            / champ.ElementalAilments.Magnitude(PlayerElementalAilments.Kind.Ignite, now), 6);

        var smallGolemAttack = new MonsterAttack(1, 1.0, 20, DamagePacket.Of(DamageType.Fire, 100, 100)) { Spell = true };
        Assert.True(Game.GolemTakeHitLocked(champ, golem, enemyId, enemy, smallGolemAttack, now));
        uint golemWorthyDmg = golemBody.MaxLife - golemBody.Life;
        worthyFoePct = 0;
        Game.MarkPlayerStats(champ, PlayerStatStep.Sources);
        Assert.True(Game.GolemTakeHitLocked(champ, golem, enemyId, enemy, smallGolemAttack, now));
        uint golemVanillaDmg = golemBody.MaxLife - golemBody.Life - golemWorthyDmg;
        Assert.True(golemWorthyDmg > 0);
        Assert.Equal(Math.Round(golemVanillaDmg * 0.8), golemWorthyDmg);
        worthyFoePct = -20;
        Game.MarkPlayerStats(champ, PlayerStatStep.Sources);

        // Decoy Totem Lv 1 has 24 Life and inherent 80% less damage taken (0.2x): 50 * 0.2 * 0.72 = 7 vs 50 * 0.2 * 0.9 = 9.
        var decoyAttack = new MonsterAttack(1, 1.0, 20, DamagePacket.Of(DamageType.Physical, 50, 50));
        uint decoyBefore = decoy.Life;
        Assert.True(Game.DecoyTakeHitLocked(champ, decoy, enemy, decoyAttack, now, 1));
        uint decoyWorthyDamage = decoyBefore - decoy.Life;
        worthyFoePct = 0;
        Game.MarkPlayerStats(champ, PlayerStatStep.Sources);
        uint decoyBeforeStock = decoy.Life;
        Assert.True(Game.DecoyTakeHitLocked(champ, decoy, enemy, decoyAttack, now, 1));
        uint decoyStockDamage = decoyBeforeStock - decoy.Life;
        Assert.Equal(7u, decoyWorthyDamage);
        Assert.Equal(9u, decoyStockDamage);

        // When Decoy Totem itself taunts (not player), Decoy takes 1.0x (ReferenceEquals(target, decoy.Source)) and player takes 0.9x.
        enemy.TauntedUntil = double.NegativeInfinity;
        enemy.TauntingPlayerId = null;
        Game.ApplyDecoyTauntLocked(champ, decoy, now);
        Assert.Equal(1.0, Game.TauntedDamageAgainstFactor(champ, enemyId, enemy, decoy, now), 9);
        Assert.Equal(0.9, Game.TauntedDamageAgainstFactor(champ, enemyId, enemy, champ, now), 9);
    }

    [Fact]
    public void War_Bringer_scales_physical_attack_crit_range_before_conversion_and_ailments_without_rng_drift()
    {
        // 1. PlayerHitDamage + ScalePhysicalOrigin: 50% Phys->Fire, 20% Phys as Extra Cold + 100..100 flat Fire.
        var warStats = Dict(
            (Stat.BerserkerMaximumPhysicalAttackDamageOnCritPlusPctFinal, 30),
            (Stat.BerserkerMinimumPhysicalAttackDamageOnCritPlusPctFinal, -25),
            (Stat.BasePhysicalDamagePctToConvertToFire, 50),
            (Stat.PhysicalDamagePctToAddAsCold, 20));
        var conv = DamageStats.Conversion(warStats, Program.Stats, attack: true);
        var raw = DamagePacket.Of(DamageType.Physical, 100, 100).Add(DamageType.Fire, new(100, 100));

        var attackHit = PlayerHitDamage.Resolve(raw, key => warStats.GetValueOrDefault(key), conv, spell: false);
        Assert.Equal(new DamageRange(50, 50), attackHit[DamageType.Physical]);
        Assert.Equal(new DamageRange(150, 150), attackHit[DamageType.Fire]);
        Assert.Equal(new DamageRange(20, 20), attackHit[DamageType.Cold]);

        var critHit = attackHit.ScalePhysicalOrigin(PlayerHitDamage.CriticalPhysicalAttackFactors(warStats), keepPhysicalOrigin: true);
        Assert.Equal(new DamageRange(37.5, 65), critHit[DamageType.Physical]);
        Assert.Equal(new DamageRange(137.5, 165), critHit[DamageType.Fire]);
        Assert.Equal(new DamageRange(15, 26), critHit[DamageType.Cold]);

        // Spell with the same stats does not track physical origin or scale.
        var spellHit = PlayerHitDamage.Resolve(raw, key => warStats.GetValueOrDefault(key), conv, spell: true);
        var spellCrit = spellHit.ScalePhysicalOrigin(PlayerHitDamage.CriticalPhysicalAttackFactors(warStats), keepPhysicalOrigin: true);
        Assert.Equal(new DamageRange(50, 50), spellCrit[DamageType.Physical]);
        Assert.Equal(new DamageRange(150, 150), spellCrit[DamageType.Fire]);
        Assert.Equal(new DamageRange(20, 20), spellCrit[DamageType.Cold]);

        // 2. AilmentPanelStats: non_critical untouched; critical Bleed & converted/extra Poison scale [0.75, 1.30] on physical paths only.
        var baseAilments = AilmentPanelStats.Compute(new("main_hand", Spell: false, Melee: true), raw, conv, _ => 0)
            .ToDictionary(r => r.Stat, r => r.Value);
        var poisonStats = new Dictionary<uint, int>(warStats) { [Stat.AllDamageCanPoison] = 1 };
        var warAilments = AilmentPanelStats.Compute(new("main_hand", Spell: false, Melee: true), raw, conv, key => poisonStats.GetValueOrDefault(key))
            .ToDictionary(r => r.Stat, r => r.Value);

        Assert.Equal(baseAilments[Stat.MinimumBleedingDamageToDealPerMinuteFromNonCriticalMainHandDamage],
            warAilments[Stat.MinimumBleedingDamageToDealPerMinuteFromNonCriticalMainHandDamage]);
        Assert.Equal(baseAilments[Stat.MaximumBleedingDamageToDealPerMinuteFromNonCriticalMainHandDamage],
            warAilments[Stat.MaximumBleedingDamageToDealPerMinuteFromNonCriticalMainHandDamage]);
        Assert.Equal((int)Math.Round(baseAilments[Stat.MinimumBleedingDamageToDealPerMinuteFromCriticalMainHandDamage] * 0.75),
            warAilments[Stat.MinimumBleedingDamageToDealPerMinuteFromCriticalMainHandDamage]);
        Assert.Equal((int)Math.Round(baseAilments[Stat.MaximumBleedingDamageToDealPerMinuteFromCriticalMainHandDamage] * 1.30),
            warAilments[Stat.MaximumBleedingDamageToDealPerMinuteFromCriticalMainHandDamage]);

        // Poison: physical-history parts = 50 (phys) + 50 (fire conv) + 20 (cold extra) = 120 (x0.75..x1.30 -> 90..156), flat Fire = 100 (unchanged).
        var baseAllPoison = AilmentPanelStats.Compute(new("main_hand", Spell: false, Melee: true), raw, conv,
            key => key == Stat.AllDamageCanPoison ? 1 : 0).ToDictionary(r => r.Stat, r => r.Value);
        Assert.Equal((int)Math.Round(baseAllPoison[Stat.MinimumPoisonDamageToDealPerMinuteFromCriticalMainHandDamage] * (190d / 220d)),
            warAilments[Stat.MinimumPoisonDamageToDealPerMinuteFromCriticalMainHandDamage]);
        Assert.Equal((int)Math.Round(baseAllPoison[Stat.MaximumPoisonDamageToDealPerMinuteFromCriticalMainHandDamage] * (256d / 220d)),
            warAilments[Stat.MaximumPoisonDamageToDealPerMinuteFromCriticalMainHandDamage]);

        // 3. OrdinaryRangedShot min/max roll & RNG parity when inactive.
        var bow = new SkillCatalog.Unarmed(1000, 100, 100, 10) { Melee = false, Bow = true };
        var rangedChar = Dict(
            (Stat.BerserkerMaximumPhysicalAttackDamageOnCritPlusPctFinal, 30),
            (Stat.BerserkerMinimumPhysicalAttackDamageOnCritPlusPctFinal, -25));
        var shot = OrdinaryRangedShot.Capture(bow, rangedChar, [], Program.Stats, 1000, 10_000, 150);
        var (minCritDmg, isCritMin) = shot.Roll(new ImpaleState(), new FixedRandom(0), criticalRandom: new FixedRandom(0), accuracyRandom: new FixedRandom(0));
        var (maxCritDmg, isCritMax) = shot.Roll(new ImpaleState(), new FixedRandom(0.999), criticalRandom: new FixedRandom(0), accuracyRandom: new FixedRandom(0));
        Assert.True(isCritMin && isCritMax);
        Assert.Equal((int)Math.Round(100 * 0.75 * 1.5), minCritDmg);
        Assert.Equal((int)Math.Round(100 * 1.30 * 1.5), maxCritDmg);
        var (nonCritDmg, isNonCrit) = shot.Roll(new ImpaleState(), new FixedRandom(0.999), cannotCrit: true, accuracyRandom: new FixedRandom(0));
        Assert.False(isNonCrit);
        Assert.Equal(100, nonCritDmg);

        // When War Bringer stats are 0, AreaRng(random) draw sequence matches baseline (RollBeforeCritical precedes crit check).
        var zeroShot = OrdinaryRangedShot.Capture(bow, new Dictionary<uint, int>(), [], Program.Stats, 1000, 5000, 150);
        var sharedRng = new Random(12345);
        var expectedRng = new Random(12345);
        _ = zeroShot.Roll(new ImpaleState(), sharedRng);
        _ = zeroShot.Hit.Roll(expectedRng);
        _ = expectedRng.Next(10000);
        Assert.Equal(expectedRng.Next(100000), sharedRng.Next(100000));
    }
}

using GameServer.Core.Accounts;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Modding;

namespace GameServer.Gateway.Tests;

// #90 (R6-A): server hooks for Toxic Delivery recent-poison duration cap override and numeric enemy action speed caps.
public sealed class R6aHooksTests : IDisposable
{
    readonly IGameLogic? previousLogic = Program.GameLogicOrNull;
    readonly IModuleLifetime? previousLifetime = Game.CombatLifetime;
    readonly ModuleLifetime lifetime = new("Game");
    readonly List<Player> players = [];

    public R6aHooksTests()
    {
        Game.CombatLifetime = lifetime;
        Program.SetGameLogic(new GameServer.Modules.Game.GameLogic());
    }

    Player CreatePlayer(InstanceState instance, CaptureWire wire, ushort id, string prefix)
    {
        string name = $"{prefix}_{Guid.NewGuid():N}";
        var player = new Player(new(id, name, 300, 300, 100, 100, null, []), id, 1)
        {
            Instance = instance,
            Character = { Name = name, Experience = CharacterStats.ExperienceFor(90) },
            LeagueModule = new(new GameServer.Core.Accounts.League("test", "Standard", false, false), new HashSet<string>(["Game"])),
            Connection = { Session = new(prefix, wire.Stream, wire.ServerCiphers), Driven = new(), PlayerSent = true, LockstepClient = false },
            PlayerLife = 1000,
        };
        player.Clock.Stop();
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

    [Fact]
    public void Recent_poison_duration_defaults_to_100pct_cap_and_supports_override_cap_by_recent_events()
    {
        using var wire = new CaptureWire();
        var player = CreatePlayer(new(), wire, 1, "r6a");
        double now = Game.AreaTime(player);
        player.Walk.Teleport(100, 100, now);

            var vanillaStats = new Dictionary<uint, int>
            {
                [Stat.BaseChanceToPoisonOnHitPct] = 100,
                [Stat.PoisonDurationPlusPctPerPoisonAppliedRecently] = 5,
            };
            var overrideStats = new Dictionary<uint, int>
            {
                [Stat.BaseChanceToPoisonOnHitPct] = 100,
                [Stat.PoisonDurationPlusPctPerPoisonAppliedRecently] = 6,
                [Stat.AssassinPoisonDurationPlusPctUpTo100Pct] = 120,
            };
            var serverOverrideStats = new Dictionary<uint, int>
            {
                [Stat.BaseChanceToPoisonOnHitPct] = 100,
                [Stat.PoisonDurationPlusPctPerPoisonAppliedRecently] = 6,
                [Game.RecentPoisonDurationCapPctStat] = 120,
            };
            var reducedStats = new Dictionary<uint, int>
            {
                [Stat.BaseChanceToPoisonOnHitPct] = 100,
                [Stat.PoisonDurationPlusPctPerPoisonAppliedRecently] = -5,
            };

            double baseSeconds = Game.DefaultAttackPoison(player, vanillaStats).Seconds;
            Assert.Equal(2.0, baseSeconds, 6);

            // Inflict poisons on separate hostile monsters (current target for DefaultAttackPoison has 0 stacks).
            var hit = DamagePacket.Of(DamageType.Chaos, 100, 100);
            var settings = new MonsterPoisons.Settings(100, 10, 10, 10, 10, 2.0);
            var rng = new Random(1);
            void Inflict(int totalTarget)
            {
                while ((int)player.RecentEvents.Amount("poisons_inflicted", now) < totalTarget)
                {
                    var mob = new SpawnedMonster("psn", new(105, 100, 0), 1, 0, 1000) { Hostile = true };
                    Assert.True(Game.TryPoisonOnHitLocked(player, mob, hit, spell: false, critical: false,
                        vanillaStats, null, settings, now, rng, default, out _, out _));
                }
            }

            // 0 recent poisons -> 0%
            Assert.Equal(baseSeconds * 1.00, Game.DefaultAttackPoison(player, vanillaStats).Seconds, 6);
            Assert.Equal(baseSeconds * 1.00, Game.DefaultAttackPoison(player, overrideStats).Seconds, 6);

            // 10 recent poisons -> vanilla +50%, override +60%
            Inflict(10);
            Assert.Equal(baseSeconds * 1.50, Game.DefaultAttackPoison(player, vanillaStats).Seconds, 6);
            Assert.Equal(baseSeconds * 1.60, Game.DefaultAttackPoison(player, overrideStats).Seconds, 6);
            Assert.Equal(baseSeconds * 0.50, Game.DefaultAttackPoison(player, reducedStats).Seconds, 6);

            // 17 recent poisons -> vanilla +85%, override +102% (exceeds vanilla 100% cap)
            Inflict(17);
            Assert.Equal(baseSeconds * 1.85, Game.DefaultAttackPoison(player, vanillaStats).Seconds, 6);
            Assert.Equal(baseSeconds * 2.02, Game.DefaultAttackPoison(player, overrideStats).Seconds, 6);

            // 20 recent poisons -> vanilla +100% (capped), override +120%
            Inflict(20);
            Assert.Equal(baseSeconds * 2.00, Game.DefaultAttackPoison(player, vanillaStats).Seconds, 6);
            Assert.Equal(baseSeconds * 2.20, Game.DefaultAttackPoison(player, overrideStats).Seconds, 6);
            Assert.Equal(baseSeconds * 2.20, Game.DefaultAttackPoison(player, serverOverrideStats).Seconds, 6);

            // 25 recent poisons -> vanilla +100%, override +120% (capped), reduced form uncapped (max 0x -> 0s)
            Inflict(25);
            Assert.Equal(baseSeconds * 2.00, Game.DefaultAttackPoison(player, vanillaStats).Seconds, 6);
            Assert.Equal(baseSeconds * 2.20, Game.DefaultAttackPoison(player, overrideStats).Seconds, 6);
            Assert.Equal(0.0, Game.DefaultAttackPoison(player, reducedStats).Seconds, 6);
    }

    [Fact]
    public void Numeric_enemy_action_speed_cap_preserves_vanilla_90_respects_floors_and_picks_stricter_owner()
    {
        const double now = 10.0;
        static SpawnedMonster Mob(string varietyId = "Metadata/Monsters/Zombies/ZombieBite") =>
            new("mob", new(110, 100, 0), 0, 0, 1000)
            {
                Hostile = true,
                Life = 1000,
                Variety = Game.Monsters.Find(varietyId),
            };

        // 1. Vanilla flag (ActionSpeedIsAtMost90Pct = 1) still caps at 0.90; ActionSpeedCapPctStat = 87 caps at 0.87.
        var vanilla = Mob();
        vanilla.SetTemporaryStats("haste", new Dictionary<uint, int> { [Stat.ActionSpeedMinusPct] = -5 });
        Assert.Equal(1.05, Game.MonsterActionFactor(vanilla, now), 6);
        vanilla.SetTemporaryStats("cap", new Dictionary<uint, int> { [Stat.ActionSpeedIsAtMost90Pct] = 1 });
        Assert.Equal(0.90, Game.MonsterActionFactor(vanilla, now), 6);

        var capped87 = Mob();
        capped87.SetTemporaryStats("haste", new Dictionary<uint, int> { [Stat.ActionSpeedMinusPct] = -5 });
        capped87.SetTemporaryStats("cap", new Dictionary<uint, int> { [Game.ActionSpeedCapPctStat] = 87 });
        Assert.Equal(0.87, Game.MonsterActionFactor(capped87, now), 6);

        // Slower than cap (65%) stays 65%.
        capped87.SetTemporaryStats("haste", new Dictionary<uint, int> { [Stat.ActionSpeedMinusPct] = 35 });
        Assert.Equal(0.65, Game.MonsterActionFactor(capped87, now), 6);

        // Overlap between vanilla 90% flag and 87% numeric cap picks the stricter 0.87.
        capped87.SetTemporaryStats("haste", new Dictionary<uint, int> { [Stat.ActionSpeedMinusPct] = -5 });
        capped87.SetTemporaryStats("cap", new Dictionary<uint, int>
        {
            [Stat.ActionSpeedIsAtMost90Pct] = 1,
            [Game.ActionSpeedCapPctStat] = 87,
        });
        Assert.Equal(0.87, Game.MonsterActionFactor(capped87, now), 6);

        // 2. Boss floor (0.50 on Atziri) and Unstoppable override the cap cleanly.
        var boss = Mob("Metadata/Monsters/Atziri/Atziri");
        boss.SetTemporaryStats("haste", new Dictionary<uint, int> { [Stat.ActionSpeedMinusPct] = -5 });
        boss.SetTemporaryStats("cap", new Dictionary<uint, int> { [Game.ActionSpeedCapPctStat] = 87 });
        Assert.Equal(0.87, Game.MonsterActionFactor(boss, now), 6);
        boss.SetTemporaryStats("haste", new Dictionary<uint, int> { [Stat.ActionSpeedMinusPct] = 70 });
        Assert.Equal(0.50, Game.MonsterActionFactor(boss, now), 6);

        var unstoppable = Mob();
        unstoppable.SetTemporaryStats("haste", new Dictionary<uint, int>
        {
            [Stat.ActionSpeedMinusPct] = -5,
            [Stat.ActionSpeedCannotBeReducedBelowBase] = 1,
        });
        unstoppable.SetTemporaryStats("cap", new Dictionary<uint, int> { [Game.ActionSpeedCapPctStat] = 87 });
        Assert.Equal(1.0, Game.MonsterActionFactor(unstoppable, now), 6);

        var floored = Mob();
        floored.ReceivedActionFloor = true;
        floored.SetTemporaryStats("haste", new Dictionary<uint, int> { [Stat.ActionSpeedMinusPct] = -5 });
        floored.SetTemporaryStats("cap", new Dictionary<uint, int> { [Game.ActionSpeedCapPctStat] = 87 });
        Assert.Equal(1.0, Game.MonsterActionFactor(floored, now), 6);
    }

    [Fact]
    public async Task Multiple_aura_owners_apply_stricter_action_speed_cap_and_clear_on_death_or_range()
    {
        using var wireA = new CaptureWire();
        using var wireB = new CaptureWire();
        var instance = new InstanceState();
        var owner90 = CreatePlayer(instance, wireA, 1, "Cap90");
        var owner87 = CreatePlayer(instance, wireB, 2, "Cap87");
        owner90.Walk.Teleport(100, 100, 0);
        owner87.Walk.Teleport(100, 100, 0);

        // Ascendant Trickster (6778 -> BuffTemplates 517) provides 90% on owner90 in both stock and league DBs.
        owner90.Character.MainAscendancy = new(null, [6778]);

        var mob = new SpawnedMonster("hasted", new(120, 100, 0), 0, 0, 1000)
        {
            Hostile = true,
            Life = 1000,
            ObjectId = 901,
        };
        mob.SetTemporaryStats("haste", new Dictionary<uint, int> { [Stat.ActionSpeedMinusPct] = -5 });
        owner90.Area.Monsters[901] = mob;
        owner90.Area.Grid.Set(new(owner90.Id), (100, 100));
        owner90.Area.Grid.Set(new(owner87.Id), (100, 100));
        owner90.Area.Grid.Set(new(901), (120, 100));
        owner90.Area.Zones.Update(moved: true);

        await Game.EnemyDebuffsTick(owner90, 5);
        owner90.Area.Zones.Update(moved: true);
        await Game.EnemyDebuffsTick(owner90, 5);
        Assert.Equal(0.90, Game.MonsterActionFactor(mob, 5), 6);

        // Second source sets 87% via SetPassiveEnemyAuraStats (same path as Swift Killer aura): stricter 87% wins.
        var setPassive = typeof(Game).GetMethod("SetPassiveEnemyAuraStats",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        setPassive.Invoke(null, [mob, owner87.Id, new Dictionary<uint, int> { [Game.ActionSpeedCapPctStat] = 87 }]);
        Assert.Equal(0.87, Game.MonsterActionFactor(mob, 5), 6);

        // Removing the 87% source reverts cleanly to the remaining 90% owner.
        Game.ForgetSourceValues(owner87);
        Assert.Equal(0.90, Game.MonsterActionFactor(mob, 5), 6);

        // Owner90 dying clears the remaining 90% cap completely.
        owner90.PlayerLife = 0;
        await Game.EnemyDebuffsTick(owner90, 6);
        Assert.Equal(1.05, Game.MonsterActionFactor(mob, 6), 6);
    }
}

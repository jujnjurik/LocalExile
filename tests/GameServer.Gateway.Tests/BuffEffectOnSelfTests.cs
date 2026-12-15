using GameServer.Core.Accounts;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

/// <summary>buff_effect_on_self_+% ("N% increased Effect of Buffs on you") scales the numbers of the buffs on the player, through
/// one helper (<see cref="BuffEffectOnSelf"/>): the self buff skills, Onslaught from every source, Arcane Surge, Innervation, a
/// warcry's own movement speed, utility flasks. Harmful effects and boolean buffs are not touched.</summary>
public sealed class BuffEffectOnSelfTests
{
    sealed class PlayerFixture : IDisposable
    {
        readonly string save = Path.Combine(Path.GetTempPath(), $"buff-effect-self-{Guid.NewGuid():N}.db");
        readonly IGameLogic? previousLogic = Program.GameLogicOrNull;
        readonly GameServer.Modding.IModuleLifetime? previousLifetime = Game.CombatLifetime;
        readonly ModuleLifetime lifetime = new("Game");
        readonly List<Player> players = [];

        public Player Player { get; }

        public PlayerFixture()
        {
            Saves.Open(save);
            Game.CombatLifetime = lifetime;
            Program.SetGameLogic(new GameServer.Modules.Game.GameLogic());
            Player = CreatePlayer("buff-effect");
        }

        public Player CreatePlayer(string tag)
        {
            string name = $"{tag}-{Guid.NewGuid():N}"[..24];
            var player = new Player(new(1, name, 1000, 1000, 100, 100, null, []), 1, 1)
            {
                Character = { Name = name, Experience = CharacterStats.ExperienceFor(90) },
                PlayerLife = 1000,
                PlayerMana = 1000,
                Instance = new(),
                Pools = new(90, 1000, 1000, 0, 0, Strength: 1000, Dexterity: 1000, Intelligence: 1000),
                LeagueModule = new(new League("test", "Standard", false, false), new HashSet<string>(["Game"])),
            };
            player.Clock.Stop();
            players.Add(player);
            return player;
        }

        public void Dispose()
        {
            foreach (var player in players)
            {
                player.Closed = true;
                if (player.Character.Name is { Length: > 0 } name)
                    PlayerInventories.Forget(name);
            }
            var errors = new List<Exception>();
            lifetime.Stop(errors.Add);
            Game.CombatLifetime = previousLifetime;
            Program.SetGameLogic(previousLogic!);
            TestEnvironment.ReleaseSaves(save);
            Assert.Empty(errors);
        }
    }

    static Func<uint, int> Effect(int percent) => key => key == Stat.BuffEffectOnSelfPlusPct ? percent : 0;

    static IDisposable Stats(Player player, params (uint Stat, int Value)[] values) =>
        GameEvents.PlayerStatSources.Add("Game", (owner, sources) =>
        {
            if (!ReferenceEquals(owner, player)) return sources;
            var next = new Dictionary<uint, int>(sources);
            foreach (var (stat, value) in values) next[stat] = value;
            return next;
        });

    static Item Gem(string name)
    {
        var type = Program.Items.FindGem(name)!.Value;
        return ItemCatalog.Create(type.Type) with
        {
            GemVariant = type.Variant.Index,
            GemExperience = Program.Items.Gem(type.Type)!.ExperienceFor(20),
        };
    }

    [Fact]
    public void The_helper_scales_whole_values_toward_zero_and_never_below_nothing()
    {
        Assert.Equal(30, BuffEffectOnSelf.Scale(20, Effect(50)));
        Assert.Equal(36, BuffEffectOnSelf.Scale(30, Effect(20)));   // 30 * 1.2 is not 35.99999
        Assert.Equal(7, BuffEffectOnSelf.Scale(10, Effect(-30)));
        Assert.Equal(-15, BuffEffectOnSelf.Scale(-10, Effect(50)));
        Assert.Equal(0, BuffEffectOnSelf.Scale(10, Effect(-150)));
        Assert.Equal(0, BuffEffectOnSelf.Scale(0, Effect(500)));
        Assert.Equal(20, BuffEffectOnSelf.Scale(20, _ => 0));
    }

    [Fact]
    public void Onslaught_from_every_source_takes_the_increase_with_its_own_effect()
    {
        var player = new Player(new(1, "buff-effect-onslaught", 300, 300, 100, 100, null, []), 1, 1)
        {
            Pools = new(10, 1000, 200, 2, 0),
            PlayerLife = 500,
        };
        Game.KillOnslaughtOf(player).Rolls = [(100, 4.0)];
        Assert.True(Game.OnslaughtOnKill(player));
        var o = Game.KillOnslaughtOf(player);
        o.Present(o.Until - 4, alive: true, hidden: false);
        Assert.True(o.Applied);
        // 20% base at 50% increased Onslaught effect and 50% increased effect of buffs: 20 * (1 + 1.0) = 40.
        var kill = Game.KillOnslaughtSources(player,
            key => key == Stat.OnslaughtEffectPlusPct || key == Stat.BuffEffectOnSelfPlusPct ? 50 : 0).ToList();
        Assert.Equal(3, kill.Count);
        Assert.All(kill, s => Assert.Equal(40, s.Value));
        Assert.All(Game.KillOnslaughtSources(player, Effect(50)), s => Assert.Equal(30, s.Value));
        Assert.All(Game.KillOnslaughtSources(player, _ => 0), s => Assert.Equal(20, s.Value));
    }

    [Fact]
    public void Arcane_surge_and_a_utility_flask_scale_their_numbers()
    {
        var player = new Player(new(1, "buff-effect-surge", 300, 300, 100, 100, null, []), 1, 1) { PlayerLife = 100 };
        Game.GainArcaneSurgeLocked(player, Game.AreaTime(player), 100_000, Game.ArcaneSurgeCastSpeed, Game.ArcaneSurgeManaRegen);
        var stats = Game.WithSupportGemBuffs(player, new Dictionary<uint, int> { [Stat.BuffEffectOnSelfPlusPct] = 50 });
        Assert.Equal(30, stats[Stat.ArcaneSurgeCastSpeedPlusPct]);   // 20% at +50% (scaled once, not twice)
        Assert.Equal(45, stats[Stat.ManaRegenerationRatePlusPct]);    // 30% at +50% (scaled once, not twice)

        var quicksilver = Program.Items.Find("Metadata/Items/Flasks/FlaskUtility6")!;
        var utility = Program.Items.UtilityFlaskOf(quicksilver)!;
        var flask = ItemCatalog.Create(quicksilver);
        var local = ItemModStats.Local(flask, Program.Items.Mods);
        int Movement(Func<uint, int> character) => Game.ItemUtilityFlaskFor(utility, flask, local, character, playerLevel: 80)
            .Stats.Where(s => s.Stat == Stat.BaseMovementVelocityPlusPct).Sum(s => s.Value);
        int normal = Movement(_ => 0);
        Assert.True(normal > 0);
        Assert.Equal(BuffEffectOnSelf.Scale(normal, Effect(100)), Movement(Effect(100)));
        Assert.Equal(normal * 2, Movement(Effect(100)));
        // Flask effect and the effect of buffs add up (one increase, not two multipliers).
        Assert.Equal(normal * 2, Movement(key => key == Stat.FlaskEffectPlusPct || key == Stat.BuffEffectOnSelfPlusPct ? 50 : 0));

        var itemLocal = new Dictionary<uint, int>(local)
            { [Stat.LocalUniqueFlaskPhysicalDamagePctToAddAsChaosWhileHealing] = 20 };
        int PhysAsChaos(Func<uint, int> character) => Game.ItemUtilityFlaskFor(utility, flask, itemLocal, character, playerLevel: 80)
            .Stats.Where(s => s.Stat == Stat.PhysicalDamagePctToAddAsChaos).Sum(s => s.Value);
        Assert.Equal(20, PhysAsChaos(_ => 0));
        Assert.Equal(40, PhysAsChaos(Effect(100)));
        Assert.Equal(40, PhysAsChaos(key => key == Stat.FlaskEffectPlusPct || key == Stat.BuffEffectOnSelfPlusPct ? 50 : 0));
    }

    [Fact]
    public async Task Phase_run_blood_rage_and_the_cry_movement_scale_their_numbers_and_phasing_stays_on()
    {
        async Task<(int Movement, int AttackSpeed, int Leech, int CryBase, int CryPlayerStat, int CryPool)> Run(int percent)
        {
            using var f = new PlayerFixture();
            var player = f.Player;
            using var stat = Stats(player, (Stat.BuffEffectOnSelfPlusPct, percent));
            int statsMoveBefore = Game.CharacterPlayerStats(player).GetValueOrDefault(Stat.BaseMovementVelocityPlusPct);
            int poolMoveBefore = Game.PoolsFor(player, 90).MovementVelocityPct;

            int effect = Program.Items.FindGem("Intimidating Cry")!.Value.Variant.Effect;
            var own = Program.Skills.EffectStats(effect, 1, 0).ToDictionary(stat => stat.Item1, stat => stat.Item2);
            Game.ApplyIntimidatingCryLocked(player, own, new Dictionary<uint, int>
                { [Stat.WarcriesHaveInfinitePower] = 1, [Stat.BuffEffectOnSelfPlusPct] = percent }, Game.AreaTime(player));
            int cryBase = Game.IntimidatingCryMovement(player);
            int cryPlayerStat = Game.CharacterPlayerStats(player).GetValueOrDefault(Stat.BaseMovementVelocityPlusPct) - statsMoveBefore;
            int cryPool = Game.PoolsFor(player, 90).MovementVelocityPct - poolMoveBefore;

            Game.ItemsOf(player).Add(PlayerInventories.Boots, 0, 0, ItemCatalog.Create(Program.Items.Find("Iron Greaves")!) with
                { Sockets = [new(SocketColour.White, Gem("Phase Run"))], Links = [1] });
            Game.ItemsOf(player).Add(PlayerInventories.Helmet, 0, 0, ItemCatalog.Create(Program.Items.Find("Iron Hat")!) with
                { Sockets = [new(SocketColour.White, Gem("Blood Rage"))], Links = [1] });
            var phase = Game.GemSkillEffects(player).Single(g => Game.SkillsFor(player).EffectId(g.Effect) == "PhaseRun");
            var rage = Game.GemSkillEffects(player).Single(g => Game.SkillsFor(player).EffectId(g.Effect) == "BloodRage");
            Assert.True(await Game.CastSelfBuff(player, phase.Id, phase.Effect));
            Assert.True(await Game.CastSelfBuff(player, rage.Id, rage.Effect));
            var run = Game.SelfBuffState(player, "PhaseRun")!.Value.Stats;
            var bloodRage = Game.SelfBuffState(player, "BloodRage")!.Value.Stats;
            Assert.True(player.PhasingUntil > Game.AreaTime(player));   // Phasing is not a number: it is there either way

            return (run[Stat.BaseMovementVelocityPlusPct], bloodRage[Stat.AttackSpeedPlusPct],
                bloodRage.GetValueOrDefault(Stat.LifeLeechFromPhysicalAttackDamagePermyriad),
                cryBase, cryPlayerStat, cryPool);
        }
        var normal = await Run(0);
        var doubled = await Run(100);
        Assert.True(normal.Movement > 0 && normal.AttackSpeed > 0 && normal.CryBase > 0);
        Assert.Equal(normal.Movement * 2, doubled.Movement);
        Assert.Equal(normal.AttackSpeed * 2, doubled.AttackSpeed);
        Assert.Equal(normal.Leech * 2, doubled.Leech);
        // Intimidating Cry stores unscaled movement in CryGift and scales once at read time (CharacterPlayerStats and PoolsFor).
        Assert.Equal(normal.CryBase, doubled.CryBase);
        Assert.Equal(normal.CryBase, normal.CryPlayerStat);
        Assert.Equal(normal.CryBase, normal.CryPool);
        Assert.Equal(normal.CryBase * 2, doubled.CryPlayerStat);
        Assert.Equal(normal.CryBase * 2, doubled.CryPool);
    }
}

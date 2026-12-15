using GameServer.Core.Accounts;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

/// <summary>More buffs under <c>buff_effect_on_self_+%</c> and <c>buff_time_passed_+%</c>: Alchemist's Genius and Lifetap numbers,
/// Molten Shell's armour (scaled once, not twice), and the time of a guard skill's buff. Each compares 0% with the stat on.</summary>
public sealed class BuffNumbersTests
{
    sealed class PlayerFixture : IDisposable
    {
        readonly string save = Path.Combine(Path.GetTempPath(), $"buff-numbers-{Guid.NewGuid():N}.db");
        readonly IGameLogic? previousLogic = Program.GameLogicOrNull;
        readonly GameServer.Modding.IModuleLifetime? previousLifetime = Game.CombatLifetime;
        readonly ModuleLifetime lifetime = new("Game");
        readonly List<Player> players = [];

        public ModuleLifetime Lifetime => lifetime;
        public Player Player { get; }

        public PlayerFixture()
        {
            Saves.Open(save);
            Game.CombatLifetime = lifetime;
            Program.SetGameLogic(new GameServer.Modules.Game.GameLogic());
            Player = CreatePlayer("buff-numbers");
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
            player.Connection.PlayerSent = true;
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

    static IDisposable Stats(Player player, params (uint Stat, int Value)[] values) =>
        GameEvents.PlayerStatSources.Add("Game", (owner, sources) =>
        {
            if (!ReferenceEquals(owner, player)) return sources;
            var next = new Dictionary<uint, int>(sources);
            foreach (var (stat, value) in values) next[stat] = value;
            return next;
        });

    static Item Gem(string name, int level = 1)
    {
        var type = Program.Items.FindGem(name)!.Value;
        return ItemCatalog.Create(type.Type) with
        {
            GemVariant = type.Variant.Index,
            GemExperience = Program.Items.Gem(type.Type)!.ExperienceFor(level),
        };
    }

    static void Equip(Player player, string gemName, int level = 1) =>
        Game.ItemsOf(player).Add(PlayerInventories.Helmet, 0, 0, ItemCatalog.Create(Program.Items.Find("Iron Hat")!) with
            { Sockets = [new(SocketColour.White, Gem(gemName, level))], Links = [1] });

    sealed class GuardClock : IPlayerUpdateSchedule, IDisposable
    {
        readonly PlayerUpdatesState? previous = Game.AreaUpdateContext.Value;
        public GuardClock(PlayerFixture fixture) => Game.AreaUpdateContext.Value = new(fixture.Lifetime, this);
        public double Now(Player player) => 1;
        public Task Wait(int milliseconds, CancellationToken stopping) => Task.CompletedTask;
        public void Dispose() => Game.AreaUpdateContext.Value = previous;
    }

    [Fact]
    public void Alchemists_genius_numbers_take_the_increase()
    {
        (int ChargesGained, int FlaskEffect) Genius(int effect)
        {
            using var f = new PlayerFixture();
            using var stat = Stats(f.Player, (Stat.GainAlchemistsGeniusOnFlaskUsePct, 100));
            // The genius is added before the player stat sources, so the increase comes from an item.
            if (effect != 0)
            {
                var mod = Program.Items.Mods.ById("IncreasedBuffEffectivenessUniqueOneHandSword11")!;
                Game.ItemsOf(f.Player).Add(PlayerInventories.Gloves, 0, 0, ItemCatalog.Create(Program.Items.Find("Iron Gauntlets")!) with
                    { Mods = [new(ModSection.Explicit, mod.Hash, [effect])] });
            }
            var before = Game.CharacterPlayerStats(f.Player);
            int beforeCharges = before.GetValueOrDefault(Stat.ChargesGainedPlusPct);
            int beforeEffect = before.GetValueOrDefault(Stat.FlaskEffectOnSelfPlusPct);
            Game.TryGrantAlchemistsGenius(f.Player);
            Assert.True(f.Player.AlchemistsGenius.Active);
            var after = Game.CharacterPlayerStats(f.Player);
            return (after.GetValueOrDefault(Stat.ChargesGainedPlusPct) - beforeCharges,
                after.GetValueOrDefault(Stat.FlaskEffectOnSelfPlusPct) - beforeEffect);
        }
        var plain = Genius(0);
        var doubled = Genius(100);
        Assert.Equal((20, 10), plain);
        Assert.Equal((40, 20), doubled);
    }

    [Fact]
    public void Lifetaps_flask_recovery_takes_the_increase_while_it_runs_only()
    {
        using var f = new PlayerFixture();
        var player = f.Player;
        Assert.Equal(0, Lifetap.FlaskRecovery(player, _ => 100));
        player.Lifetap.Until = player.Frames.Now(player) + 10;
        Assert.Equal(20, Lifetap.FlaskRecovery(player));
        Assert.Equal(20, Lifetap.FlaskRecovery(player, _ => 0));
        Assert.Equal(40, Lifetap.FlaskRecovery(player, key => key == Stat.BuffEffectOnSelfPlusPct ? 100 : 0));
    }

    [Fact]
    public void Molten_shell_armour_takes_the_increase()
    {
        int Armour(int effect)
        {
            using var f = new PlayerFixture();
            using var clock = new GuardClock(f);
            if (effect != 0)
            {
                var mod = Program.Items.Mods.ById("IncreasedBuffEffectivenessUniqueOneHandSword11")!;
                Game.ItemsOf(f.Player).Add(PlayerInventories.Gloves, 0, 0, ItemCatalog.Create(Program.Items.Find("Iron Gauntlets")!) with
                    { Mods = [new(ModSection.Explicit, mod.Hash, [effect])] });
            }
            Equip(f.Player, "Molten Shell", 1);
            var gem = Game.GemSkillEffects(f.Player).Single(g => g.Name == "Molten Shell");
            int before = Game.CharacterPlayerStats(f.Player).GetValueOrDefault(Stat.BasePhysicalDamageReductionRating);
            Game.StartTriggeredGuard(f.Player, Game.ProjectilesFor(f.Player), gem.Id, Game.AreaTime(f.Player));
            return Game.CharacterPlayerStats(f.Player).GetValueOrDefault(Stat.BasePhysicalDamageReductionRating) - before;
        }
        int plain = Armour(0);
        Assert.True(plain > 0);
        // Scaled once in WithTriggeredGuard (TriggeredGuards.cs), never twice.
        Assert.Equal(plain * 2, Armour(100));
    }

    [Fact]
    public void A_guard_skills_buff_ends_by_the_rate()
    {
        double Length(int percent)
        {
            using var f = new PlayerFixture();
            using var clock = new GuardClock(f);
            using var stat = Stats(f.Player, (Stat.BuffTimePassedPlusPct, percent));
            Equip(f.Player, "Immortal Call", 1);
            var gem = Game.GemSkillEffects(f.Player).Single(g => Game.SkillsFor(f.Player).EffectId(g.Effect) == "ImmortalCall");
            var charges = Game.ChargesOf(f.Player);
            var limits = charges.Limits(ChargeType.Endurance);
            charges.State.Set(ChargeType.Endurance, limits.Minimum + 3, 0, limits);
            Game.StartTriggeredGuard(f.Player, Game.ProjectilesFor(f.Player), gem.Id, Game.AreaTime(f.Player));
            double castAt = Game.AreaTime(f.Player);
            for (double t = castAt; t < castAt + 8; t += 0.01)
                if (Game.TriggeredGuardHit(f.Player, 1000, 0, 0, t).Physical >= 1000) return t - castAt;
            return 8;
        }
        double normal = Length(0);
        Assert.InRange(normal, 1.2, 1.8);
        Assert.InRange(Length(100), normal / 2 - .05, normal / 2 + .05);
    }
}

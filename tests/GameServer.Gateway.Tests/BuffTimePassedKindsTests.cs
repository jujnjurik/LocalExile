using GameServer.Core.Accounts;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

/// <summary>buff_time_passed_+% reaches the player's buffs, not only the ones that already read it: the same deadline
/// moves in by the rate (+100% = 2, so a 4 s buff ends after 2 s). Each case gives the stat to the player through the
/// stat sources, as an item would.</summary>
public sealed class BuffTimePassedKindsTests
{
    const int Doubled = 100;

    sealed class PlayerFixture : IDisposable
    {
        readonly string save = Path.Combine(Path.GetTempPath(), $"buff-time-kinds-{Guid.NewGuid():N}.db");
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
            Player = CreatePlayer("buff-time");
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

    static IDisposable Passes(Player player, int percent) => GameEvents.PlayerStatSources.Add("Game", (owner, sources) =>
        !ReferenceEquals(owner, player) ? sources
        : new Dictionary<uint, int>(sources) { [Stat.BuffTimePassedPlusPct] = percent });

    static Item Gem(string name)
    {
        var type = Program.Items.FindGem(name)!.Value;
        return ItemCatalog.Create(type.Type) with
        {
            GemVariant = type.Variant.Index,
            GemExperience = Program.Items.Gem(type.Type)!.ExperienceFor(20),
        };
    }

    static (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) Equip(Player player, string gem, string effect)
    {
        Game.ItemsOf(player).Add(PlayerInventories.Boots, 0, 0, ItemCatalog.Create(Program.Items.Find("Iron Greaves")!) with
            { Sockets = [new(SocketColour.White, Gem(gem))], Links = [1] });
        return Game.GemSkillEffects(player).Single(g => Game.SkillsFor(player).EffectId(g.Effect) == effect);
    }

    [Fact]
    public void Onslaught_on_kill_and_hit_ends_by_the_rate_and_the_stat_sets_it_when_stats_are_built()
    {
        var kill = new KillOnslaught { Rolls = [(100, 4.0)], HitMs = 6000, Rate = 2 };
        Assert.True(kill.Kill(0, new Random(1)));
        Assert.Equal(2, kill.Until);
        Assert.True(kill.Hit(1));                    // 6 s of Onslaught at rate 2 is 3 s, ending at 4
        Assert.Equal(4, kill.Until);
        Assert.False(kill.Gain(3.5, 1));             // a gain never shortens it: 3.5 + 0.5 < 4
        Assert.Equal(4, kill.Until);
        Assert.False(kill.Extend(3.5, 1));
        Assert.True(kill.Extend(3.5, 2));            // 2 s at rate 2 is 1 s, ending at 4.5
        Assert.Equal(4.5, kill.Until);
        kill.Rate = 1;
        Assert.True(kill.Gain(4.0, 1));
        Assert.Equal(5.0, kill.Until);

        var player = new Player(new(1, "buff-time-onslaught", 300, 300, 100, 100, null, []), 1, 1);
        Game.ConfigureKillOnslaught(player, key => key == Stat.BuffTimePassedPlusPct ? 50 : 0);
        Assert.Equal(1.5, Game.KillOnslaughtOf(player).Rate);
        Game.ConfigureKillOnslaught(player, key => key == Stat.DebuffTimePassedPlusPct ? 50 : 0);
        Assert.Equal(1, Game.KillOnslaughtOf(player).Rate);   // a debuff stat does not run a buff
    }

    [Fact]
    public void Arcane_surge_lasts_its_time_at_the_rate()
    {
        var player = new Player(new(1, "buff-time-surge", 300, 300, 100, 100, null, []), 1, 1) { PlayerLife = 100 };
        double fast = RecipientEffectTime.Rate(13, key => key == Stat.BuffTimePassedPlusPct ? Doubled : 0);
        Assert.Equal(2, fast);
        Assert.Equal(1, RecipientEffectTime.Rate(13, key => key == Stat.DebuffTimePassedPlusPct ? Doubled : 0));

        player.SupportGems.SetArcaneSurgeExpiryRate(10, fast);
        Game.GainArcaneSurgeLocked(player, 10, 4000, 20, 30);
        Assert.Equal(12, player.SupportGems.ArcaneSurgeUntil, 6);

        // Slowing back to normal at t=11 retimes the remaining 1 s at rate 2 to 2 s, ending at 13.
        Assert.True(player.SupportGems.SetArcaneSurgeExpiryRate(11, 1));
        Assert.Equal(13, player.SupportGems.ArcaneSurgeUntil, 6);

        Game.GainArcaneSurgeLocked(player, 20, 4000, 20, 30);
        Assert.Equal(24, player.SupportGems.ArcaneSurgeUntil, 6);
    }

    [Fact]
    public void The_player_stat_reaches_phasing_arcane_surge_adrenaline_and_lifetap()
    {
        using var f = new PlayerFixture();
        var player = f.Player;
        using var stat = Passes(player, Doubled);
        _ = Game.CharacterPlayerStats(player);       // propagates buff_time_passed_+% to SupportGems.SetArcaneSurgeExpiryRate
        double now = Game.AreaTime(player);

        Game.GainArcaneSurgeLocked(player, now, 4000, 20, 30);
        Assert.Equal(now + 2, player.SupportGems.ArcaneSurgeUntil, 6);

        Game.GainPhasing(player, 4);
        Assert.Equal(now + 2, player.PhasingUntil, 6);

        Assert.True(Game.AdrenalineOnKillLocked(player, now, new Dictionary<uint, int>
            { [Stat.GainAdrenalineForXSecondsOnKill] = 10, [Stat.BuffTimePassedPlusPct] = Doubled }));
        Assert.Equal(now + 5, player.WardBreak.AdrenalineUntil, 6);

        var lifetap = new Dictionary<uint, int> { [Lifetap.CostLifeStat] = 1, [Lifetap.ThresholdStat] = 10, [Lifetap.DurationStat] = 4000 };
        Lifetap.Spend(player, lifetap, 10, now, key => Game.PlayerStat(player, key));
        Assert.Equal(now + 2, player.Lifetap.Until, 6);
    }

    [Fact]
    public async Task Phase_run_and_blood_rage_end_by_the_rate_and_a_kill_refreshes_blood_rage_at_it()
    {
        async Task<(double Phase, double PhaseDamage, double Rage, double RageUntilAfterKill)> Run(int percent)
        {
            using var f = new PlayerFixture();
            var player = f.Player;
            using var stat = Passes(player, percent);
            var phase = Equip(player, "Phase Run", "PhaseRun");
            Game.ItemsOf(player).Add(PlayerInventories.Helmet, 0, 0, ItemCatalog.Create(Program.Items.Find("Iron Hat")!) with
                { Sockets = [new(SocketColour.White, Gem("Blood Rage"))], Links = [1] });
            var rage = Game.GemSkillEffects(player).Single(g => Game.SkillsFor(player).EffectId(g.Effect) == "BloodRage");
            Assert.True(await Game.CastSelfBuff(player, phase.Id, phase.Effect));
            Assert.True(await Game.CastSelfBuff(player, rage.Id, rage.Effect));
            var (phaseSeconds, phaseUntil, _) = Game.SelfBuffState(player, "PhaseRun")!.Value;
            Assert.InRange(phaseUntil - Game.AreaTime(player), phaseSeconds - 1, phaseSeconds);
            Game.SelfBuffsOnKill(player);
            var (rageSeconds, rageUntil, _) = Game.SelfBuffState(player, "BloodRage")!.Value;
            Assert.InRange(rageUntil - Game.AreaTime(player), rageSeconds - 1, rageSeconds);
            return (phaseSeconds, 0, rageSeconds, rageUntil);
        }
        var normal = await Run(0);
        var fast = await Run(Doubled);
        Assert.True(normal.Phase > 0 && normal.Rage > 0);
        Assert.Equal(normal.Phase / 2, fast.Phase, 6);
        Assert.Equal(normal.Rage / 2, fast.Rage, 6);
    }

    [Fact]
    public void Intimidating_cry_and_the_vaal_aura_helper_end_by_the_rate()
    {
        double Cry(int percent)
        {
            using var f = new PlayerFixture();
            var player = f.Player;
            int effect = Program.Items.FindGem("Intimidating Cry")!.Value.Variant.Effect;
            var own = Program.Skills.EffectStats(effect, 1, 0).ToDictionary(stat => stat.Item1, stat => stat.Item2);
            double now = Game.AreaTime(player);
            Game.ApplyIntimidatingCryLocked(player, own, new Dictionary<uint, int> { [Stat.BuffTimePassedPlusPct] = percent }, now);
            var buff = player.Area.Buffs.Get(player.Id, Game.IntimidatingCryBuffRow, player.Id);
            return buff?.U68 is uint bits ? BitConverter.UInt32BitsToSingle(bits) : 0;
        }
        double normal = Cry(0);
        Assert.True(normal > 0);
        Assert.InRange(Cry(Doubled), normal / 2 - .1, normal / 2 + .1);

        var own2 = new Dictionary<uint, int>();
        Assert.Equal(4, Game.VaalAuraSeconds(4000, own2, own2));
        Assert.Equal(2, Game.VaalAuraSeconds(4000, new Dictionary<uint, int> { [Stat.BuffTimePassedPlusPct] = Doubled }, own2));
    }

    [Fact]
    public void A_warcry_buff_ends_by_its_recipients_rate()
    {
        double Seconds(int percent)
        {
            using var f = new PlayerFixture();
            var player = f.Player;
            using var stat = Passes(player, percent);
            int effect = Program.Items.FindGem("Seismic Cry")!.Value.Variant.Effect;
            var own = Program.Skills.EffectStats(effect, 20, 0).ToDictionary(s => s.Item1, s => s.Item2);
            double now = Game.AreaTime(player);
            Game.GrantWarcryBuffLocked(player, "SeismicCry", own, new Dictionary<uint, int> { [Stat.WarcriesHaveInfinitePower] = 1 },
                player.Walk.Position(now), 60, now, 8, 1.0);
            var buff = player.Area.Buffs.Get(player.Id, Game.WarcryBuffRow("SeismicCry")!.Value, player.Id);
            return buff?.U68 is uint bits ? BitConverter.UInt32BitsToSingle(bits) : 0;
        }
        double normal = Seconds(0);
        Assert.InRange(normal, 7.5, 8.1);
        Assert.InRange(Seconds(Doubled), normal / 2 - .1, normal / 2 + .1);
        Assert.InRange(Seconds(50), normal / 1.5 - .1, normal / 1.5 + .1);
    }

    [Fact]
    public void Elusive_wears_off_by_the_rate()
    {
        double Lasts(int percent)
        {
            using var f = new PlayerFixture();
            var player = f.Player;
            player.Clock.Start();
            Assert.True(Game.GrantWitheringStepElusiveLocked(player, new Dictionary<uint, int>(),
                new Dictionary<uint, int> { [Stat.BuffTimePassedPlusPct] = percent }));
            var state = Game.ElusiveOf(player);
            return state.Remaining(state.Started);
        }
        double normal = Lasts(0);
        Assert.True(normal > 0);
        Assert.Equal(normal / 2, Lasts(Doubled), 6);
        Assert.Equal(100, ElusiveGrant.TimePassedOf(key => key == Stat.BuffTimePassedPlusPct ? Doubled : 0));
        Assert.Equal(0, ElusiveGrant.TimePassedOf(key => key == Stat.DebuffTimePassedPlusPct ? Doubled : 0));
    }

    // buff_time_passed_+% ("Buffs on you expire N% faster"): the 4 s Alchemist's Genius ends after 2 s at +100%.
    [Fact]
    public void Alchemists_genius_ends_by_the_buff_time_passed_rate()
    {
        using var f = new PlayerFixture();
        var player = f.Player;
        using var stat = GameEvents.PlayerStatSources.Add("Game", (p, s) =>
            !ReferenceEquals(p, player) ? s
            : new Dictionary<uint, int>(s) { [Stat.GainAlchemistsGeniusOnFlaskUsePct] = 100, [Stat.BuffTimePassedPlusPct] = Doubled });
        Game.TryGrantAlchemistsGenius(player);
        Assert.True(player.AlchemistsGenius.Active);
        Assert.Equal(2, player.AlchemistsGenius.Ends - Game.AreaTime(player), 6);
    }

    // buff_time_passed_+% ("Buffs on you expire N% faster"): Momentum's 1.5 s Swiftness ends after 1 s at +50%.
    [Fact]
    public void Momentum_swiftness_ends_by_the_buff_time_passed_rate()
    {
        using var f = new PlayerFixture();
        var player = f.Player;
        using var rate = Passes(player, 50);
        Game.ItemsOf(player).Add(PlayerInventories.Helmet, 0, 0, ItemCatalog.Create(Program.Items.Find("Iron Hat")!) with
        {
            Sockets = [new(SocketColour.White, Gem("Heavy Strike")), new(SocketColour.White, Gem("Momentum Support"))],
            Links = [2],
        });
        var strike = Game.GemSkillEffects(player).Single(g => g.Name == "Heavy Strike");
        var gem = Game.SupportedSkill(player, strike.Id);
        double now = Game.AreaTime(player);

        int max = gem.Stats[Stat.SupportMomentumMaxStacks];
        for (int action = 1; action < max; action++)
            Game.GainMomentumOnUse(player, strike.Id, gem, action, generation: null, now);
        ushort instance = player.Area.Buffs.Next;
        Game.GainMomentumOnUse(player, strike.Id, gem, action: max, generation: null, now);

        var buff = player.Area.Buffs.Get(player.Id, 2221, player.Id);
        Assert.NotNull(buff);
        Assert.Equal(Buff.Seconds(1), buff!.U68);
        player.Area.Buffs.Publish();
        var swiftness = InstanceEntities.AddBuff(player.Id, instance, 2221, player.Id, u68: Buff.Seconds(1));
        Assert.Contains(player.Area.Delta.Take(), record => record.Bytes.AsSpan().SequenceEqual(swiftness));
    }
}

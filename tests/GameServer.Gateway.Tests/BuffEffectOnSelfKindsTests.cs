using GameServer.Core.Accounts;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

/// <summary>The kinds of buff that <c>buff_effect_on_self_+%</c> ("Effect of Buffs on you") reaches beyond the self buff skills of
/// <see cref="BuffEffectOnSelfTests"/>: auras and heralds on the player (never the effect an aura shares with allies), warcry
/// buffs of the recipient, Adrenaline, Fortification, Tailwind, Momentum's Swiftness, Chaotic Might and Combat Rush.</summary>
public sealed class BuffEffectOnSelfKindsTests
{
    sealed class PlayerFixture : IDisposable
    {
        readonly string save = Path.Combine(Path.GetTempPath(), $"buff-effect-kinds-{Guid.NewGuid():N}.db");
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
            Player = CreatePlayer("buff-kinds");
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

    static Item Gem(string name, int level = 20)
    {
        var type = Program.Items.FindGem(name)!.Value;
        return ItemCatalog.Create(type.Type) with
        {
            GemVariant = type.Variant.Index,
            GemExperience = Program.Items.Gem(type.Type)!.ExperienceFor(level),
        };
    }

    [Fact]
    public void An_aura_on_the_player_takes_the_increase_in_its_own_effect_only()
    {
        Assert.Equal(50, BuffEffectOnSelf.AuraEffect(30, Effect(20)));
        Assert.Equal(30, BuffEffectOnSelf.AuraEffect(30, _ => 0));
        var skills = Program.Skills;
        var haste = new AuraCatalog.Aura(1, skills.EffectRow("Haste"), "Haste", "Haste", 1, 152, 0, 5000, Level: 20);
        var plainBonus = AuraCatalog.Bonus([haste], 0, skills, Program.Stats);
        var doubledBonus = AuraCatalog.Bonus([haste], BuffEffectOnSelf.AuraEffect(0, Effect(100)), skills, Program.Stats);
        Assert.True(plainBonus.AttackSpeedPct > 0 && plainBonus.MovementVelocityPct > 0);
        Assert.Equal(plainBonus.AttackSpeedPct * 2, doubledBonus.AttackSpeedPct);
        Assert.Equal(plainBonus.MovementVelocityPct * 2, doubledBonus.MovementVelocityPct);
        // The effect an aura shares with allies is the caster's own, which the increase never joins.
        Assert.Equal(plainBonus.AttackSpeedPct, AuraCatalog.Bonus([haste with { ExternalEffectPct = 0 }],
            BuffEffectOnSelf.AuraEffect(0, Effect(100)), skills, Program.Stats).AttackSpeedPct);

        // Live player pools and stat steps scale the aura once without feeding BuffEffectOnSelf into Pools.AuraEffectPct.
        using var f = new PlayerFixture();
        var player = f.Player;
        Game.ItemsOf(player).Add(PlayerInventories.Helmet, 0, 0, ItemCatalog.Create(Program.Items.Find("Iron Hat")!) with
            { Sockets = [new(SocketColour.White, Gem("Haste", level: 1))], Links = [1] });
        var hasteGem = Game.GemSkillEffects(player).Single(g => g.Name == "Haste");
        var ownHaste = new AuraCatalog.Aura(hasteGem.Id, hasteGem.Effect, "Haste", "Haste", 1, 152, 0, 5000, Level: 1);
        var ownPlain = AuraCatalog.Bonus([ownHaste], 0, skills, Program.Stats);
        player.Auras[hasteGem.Id] = ownHaste;
        var basePools = Game.PoolsFor(player, 90);
        int baseCast = Game.CharacterPlayerStats(player).GetValueOrDefault(Stat.CastSpeedPlusPct);
        Assert.Equal(ownPlain.MovementVelocityPct, basePools.MovementVelocityPct);
        Assert.True(baseCast > 0);
        using var stat = Stats(player, (Stat.BuffEffectOnSelfPlusPct, 100));
        var boostedPools = Game.PoolsFor(player, 90);
        player.Pools = boostedPools;
        int boostedCast = Game.CharacterPlayerStats(player).GetValueOrDefault(Stat.CastSpeedPlusPct);
        Assert.Equal(0, boostedPools.AuraEffectPct);
        Assert.Equal(ownPlain.MovementVelocityPct * 2, boostedPools.MovementVelocityPct);
        Assert.Equal(baseCast * 2, boostedCast);
    }

    [Fact]
    public void A_herald_on_the_player_takes_the_increase_like_an_aura()
    {
        var herald = new AuraCatalog.Aura(1, Program.Skills.EffectRow("HeraldOfAsh"), "HeraldOfAsh", "Herald of Ash",
            1, 1, 0, 0, Level: 20, IsHerald: true);
        int Value(int heraldEffect) => AuraCatalog.RawStats([herald], 0, Program.Skills, Program.Stats, heraldEffect)
            .Where(stat => Program.Stats.Name(stat.Key) == "physical_damage_%_to_add_as_fire")
            .Select(stat => stat.Value).DefaultIfEmpty(0).First();
        int plain = Value(0);
        Assert.True(plain > 0);
        Assert.Equal(plain * 2, Value(BuffEffectOnSelf.AuraEffect(0, Effect(100))));
    }

    [Fact]
    public void Fortification_takes_less_damage_by_its_effect()
    {
        using var f = new PlayerFixture();
        var stats = new Dictionary<uint, int>
        {
            [Program.Stats.Key("you_have_your_maximum_fortification")!.Value] = 1,
            [FortificationState.MaximumStat] = 10,
        };
        Assert.Equal(700, Game.FortificationDamageTakenLocked(f.Player, 1000, 0, stats));
        stats[Stat.BuffEffectOnSelfPlusPct] = 50;
        Assert.Equal(550, Game.FortificationDamageTakenLocked(f.Player, 1000, 0, stats));
    }

    [Fact]
    public void Tailwind_takes_the_increase_like_its_own_effect()
    {
        var player = new Player(new(1, "tailwind", 300, 300, 100, 100, null, []), 1, 1);
        double Factor(params (uint Stat, int Value)[] values)
        {
            var map = values.ToDictionary(v => v.Stat, v => v.Value);
            return Game.PlayerActionFactorFrom(player, key => map.GetValueOrDefault(key));
        }
        double plain = Factor((Stat.HasTailwind, 1));
        double byBuffs = Factor((Stat.HasTailwind, 1), (Stat.BuffEffectOnSelfPlusPct, 100));
        Assert.True(byBuffs > plain);
        Assert.Equal(Factor((Stat.HasTailwind, 1), (Stat.TailwindEffectOnSelfPlusPct, 100)), byBuffs);
    }

    [Fact]
    public void Adrenaline_takes_the_increase_in_every_number()
    {
        using var f = new PlayerFixture();
        var player = f.Player;
        double now = Game.AreaTime(player);
        const uint source = Stat.GainAdrenalineForXSecondsOnKill;
        Assert.True(player.WardBreak.GrantAdrenaline(now, 5000, source, 1.0));
        var plain = Game.WithWardBreak(player, new Dictionary<uint, int> { [source] = 1 });
        var boosted = Game.WithWardBreak(player, new Dictionary<uint, int> { [source] = 1, [Stat.BuffEffectOnSelfPlusPct] = 100 });
        foreach (var (key, value) in WardBreakEffects.AdrenalineStats.Where(s => s.Key != source))
        {
            Assert.Equal(value, plain.GetValueOrDefault(key));
            Assert.Equal(value * 2, boosted.GetValueOrDefault(key));
        }
    }

    [Fact]
    public void Chaotic_might_adds_more_physical_as_chaos_with_the_increase()
    {
        using var f = new PlayerFixture();
        var player = f.Player;
        int Chaos(int percent)
        {
            using var stat = Stats(player, (Stat.ChanceToGainOldUnholyMightOnKillFor10SecondsPct, 100), (Stat.BuffEffectOnSelfPlusPct, percent));
            Game.GainChaoticMightOnKill(player, Game.AreaTime(player));
            return Game.CharacterPlayerStats(player).GetValueOrDefault(Stat.PhysicalDamagePctToAddAsChaos);
        }
        Assert.Equal(30, Chaos(0));
        Assert.Equal(60, Chaos(100));
    }

    [Fact]
    public void Combat_rush_speed_takes_the_increase()
    {
        using var f = new PlayerFixture();
        var player = f.Player;
        IReadOnlyDictionary<uint, int> Slashing() => new Dictionary<uint, int>
        {
            [Stat.SupportedBySlashing] = 1,
            [Stat.SupportSlashingBuffBaseDurationMs] = 2000,
            [Stat.SupportSlashingBuffAttackSpeedPlusPctFinalToGrant] = 20,
        };
        Game.CombatRushOnHit(player, Slashing(), now: 10);
        Assert.Equal(20, player.CombatRushAttackSpeed);
        player.CombatRushAttackSpeed = 0;
        player.CombatRushUntil = 0;
        using var stat = Stats(player, (Stat.BuffEffectOnSelfPlusPct, 50));
        Game.CombatRushOnHit(player, Slashing(), now: 10);
        Assert.Equal(30, player.CombatRushAttackSpeed);
    }

    [Fact]
    public void A_warcry_buff_on_its_recipient_takes_the_recipients_increase()
    {
        int Armour(int percent)
        {
            using var f = new PlayerFixture();
            var player = f.Player;
            using var stat = Stats(player, (Stat.BuffEffectOnSelfPlusPct, percent));
            int effect = Program.Items.FindGem("Seismic Cry")!.Value.Variant.Effect;
            var own = Program.Skills.EffectStats(effect, 20, 0).ToDictionary(s => s.Item1, s => s.Item2);
            var at = player.Walk.Position(Game.AreaTime(player));
            Game.GrantWarcryBuffLocked(player, "SeismicCry", own, new Dictionary<uint, int> { [Stat.WarcriesHaveInfinitePower] = 1 },
                at, 60, Game.AreaTime(player), 4, 1.0);
            return Game.CharacterPlayerStats(player).GetValueOrDefault(Stat.ArmourPlusPctFinalFromSeismicCryBuff);
        }
        int plain = Armour(0);
        Assert.True(plain > 0);
        Assert.Equal(plain * 2, Armour(100));
    }

    [Fact]
    public void Swiftness_takes_the_increased_effect_of_buffs_on_you()
    {
        int SwiftnessMovement(int effect)
        {
            using var f = new PlayerFixture();
            var player = f.Player;
            var helm = ItemCatalog.Create(Program.Items.Find("Iron Hat")!) with
            {
                Sockets = [new(SocketColour.White, Gem("Heavy Strike", level: 1)), new(SocketColour.White, Gem("Momentum Support", level: 1))],
                Links = [2],
            };
            if (effect != 0)
            {
                var mod = Program.Items.Mods.ById("IncreasedBuffEffectivenessUniqueOneHandSword11")!;
                helm = helm with { Mods = [new(ModSection.Explicit, mod.Hash, [effect])] };
            }
            Game.ItemsOf(player).Add(PlayerInventories.Helmet, 0, 0, helm);
            int before = Game.CharacterPlayerStats(player).GetValueOrDefault(Stat.BaseMovementVelocityPlusPct);
            var strike = Game.GemSkillEffects(player).Single(g => g.Name == "Heavy Strike");
            var gem = Game.SupportedSkill(player, strike.Id);
            double now = Game.AreaTime(player);
            int max = gem.Stats[Stat.SupportMomentumMaxStacks];
            for (int action = 1; action <= max; action++)
                Game.GainMomentumOnUse(player, strike.Id, gem, action, generation: null, now);
            return Game.CharacterPlayerStats(player).GetValueOrDefault(Stat.BaseMovementVelocityPlusPct) - before;
        }
        int plain = SwiftnessMovement(0);
        Assert.True(plain > 0);
        Assert.Equal(plain * 2, SwiftnessMovement(100));
    }

    [Fact]
    public async Task Phase_run_and_blood_rage_follow_the_effect_the_recipient_has_while_they_run()
    {
        using var f = new PlayerFixture();
        var player = f.Player;
        Game.ItemsOf(player).Add(PlayerInventories.Boots, 0, 0, ItemCatalog.Create(Program.Items.Find("Iron Greaves")!) with
            { Sockets = [new(SocketColour.White, Gem("Phase Run", level: 1))], Links = [1] });
        Game.ItemsOf(player).Add(PlayerInventories.Helmet, 0, 0, ItemCatalog.Create(Program.Items.Find("Iron Hat")!) with
            { Sockets = [new(SocketColour.White, Gem("Blood Rage", level: 1))], Links = [1] });
        var phase = Game.GemSkillEffects(player).Single(g => Game.SkillsFor(player).EffectId(g.Effect) == "PhaseRun");
        var rage = Game.GemSkillEffects(player).Single(g => Game.SkillsFor(player).EffectId(g.Effect) == "BloodRage");
        int Movement() => Game.CharacterPlayerStats(player).GetValueOrDefault(Stat.BaseMovementVelocityPlusPct);
        int AttackSpeed() => Game.CharacterPlayerStats(player).GetValueOrDefault(Stat.AttackSpeedPlusPct);
        int before = Movement(), speedBefore = AttackSpeed();

        // Cast without the increase; an item that grants it is worn afterwards (a PlayerStatSources subscriber stands for it).
        Assert.True(await Game.CastSelfBuff(player, phase.Id, phase.Effect));
        Assert.True(await Game.CastSelfBuff(player, rage.Id, rage.Effect));
        int plainMovement = Movement() - before, plainSpeed = AttackSpeed() - speedBefore;
        Assert.True(plainMovement > 0 && plainSpeed > 0);
        using (Stats(player, (Stat.BuffEffectOnSelfPlusPct, 100)))
        {
            Assert.Equal(plainMovement * 2, Movement() - before);
            Assert.Equal(plainSpeed * 2, AttackSpeed() - speedBefore);
        }
        // ... and taken off again, the numbers are the cast's.
        Assert.Equal(plainMovement, Movement() - before);
        Assert.Equal(plainSpeed, AttackSpeed() - speedBefore);

        // And cast while the increase is active, it scales once and drops back to 1x when removed.
        using (Stats(player, (Stat.BuffEffectOnSelfPlusPct, 100)))
        {
            Assert.True(await Game.CastSelfBuff(player, phase.Id, phase.Effect));
            Assert.True(await Game.CastSelfBuff(player, rage.Id, rage.Effect));
            Assert.Equal(plainMovement * 2, Movement() - before);
            Assert.Equal(plainSpeed * 2, AttackSpeed() - speedBefore);
        }
        Assert.Equal(plainMovement, Movement() - before);
        Assert.Equal(plainSpeed, AttackSpeed() - speedBefore);
    }
}

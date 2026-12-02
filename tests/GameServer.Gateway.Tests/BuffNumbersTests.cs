using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

/// <summary>More buffs under <c>buff_effect_on_self_+%</c> and <c>buff_time_passed_+%</c>: Alchemist's Genius and Lifetap numbers,
/// Molten Shell's armour, and the time of a guard skill's buff. Each compares 0% with the stat on.</summary>
public sealed class BuffNumbersTests
{
    static IDisposable Stats(Player player, params (uint Stat, int Value)[] values) =>
        GameEvents.PlayerStatSources.Add("Game", (owner, sources) =>
        {
            if (!ReferenceEquals(owner, player)) return sources;
            var next = new Dictionary<uint, int>(sources);
            foreach (var (stat, value) in values) next[stat] = value;
            return next;
        });

    sealed class GuardClock : IPlayerUpdateSchedule, IDisposable
    {
        readonly PlayerUpdatesState? previous = Game.AreaUpdateContext.Value;
        public GuardClock(MinionUtilityTests.Fixture fixture) => Game.AreaUpdateContext.Value = new(fixture.Lifetime, this);
        public double Now(Player player) => 1;
        public Task Wait(int milliseconds, CancellationToken stopping) => Task.CompletedTask;
        public void Dispose() => Game.AreaUpdateContext.Value = previous;
    }

    [Fact]
    public void Alchemists_genius_numbers_take_the_increase()
    {
        int ChargesGained(int effect)
        {
            using var f = new TriggeredSummonTests.Fixture();
            using var stat = Stats(f.Player, (Stat.GainAlchemistsGeniusOnFlaskUsePct, 100));
            // The genius is added before the player stat sources, so the increase comes from an item, as Stasis Prison has it.
            if (effect != 0)
            {
                var mod = Program.Items.Mods.ById("IncreasedBuffEffectivenessUniqueOneHandSword11")!;
                Game.ItemsOf(f.Player).Add(PlayerInventories.Gloves, 0, 0, ItemCatalog.Create(Program.Items.Find("Iron Gauntlets")!) with
                    { Mods = [new(ModSection.Explicit, mod.Hash, [effect])] });
            }
            int before = Game.CharacterPlayerStats(f.Player).GetValueOrDefault(Stat.ChargesGainedPlusPct);
            Game.TryGrantAlchemistsGenius(f.Player);
            Assert.True(f.Player.AlchemistsGenius.Active);
            return Game.CharacterPlayerStats(f.Player).GetValueOrDefault(Stat.ChargesGainedPlusPct) - before;
        }
        Assert.Equal(20, ChargesGained(0));
        Assert.Equal(40, ChargesGained(100));
    }

    [Fact]
    public void Lifetaps_flask_recovery_takes_the_increase_while_it_runs_only()
    {
        using var f = new TriggeredSummonTests.Fixture();
        var player = f.Player;
        Assert.Equal(0, Lifetap.FlaskRecovery(player, _ => 100));
        player.Lifetap.Until = player.Frames.Now(player) + 10;
        Assert.Equal(20, Lifetap.FlaskRecovery(player));
        Assert.Equal(20, Lifetap.FlaskRecovery(player, _ => 0));
        Assert.Equal(40, Lifetap.FlaskRecovery(player, key => key == Stat.BuffEffectOnSelfPlusPct ? 100 : 0));
    }

    [Fact]
    public async Task Molten_shell_armour_takes_the_increase()
    {
        async Task<int> Armour(int effect)
        {
            using var f = new MinionUtilityTests.Fixture();
            using var clock = new GuardClock(f);
            using var stat = Stats(f.Player, (Stat.BuffEffectOnSelfPlusPct, effect));
            f.Equip(("Molten Shell", 1));
            var gem = Game.GemSkillEffects(f.Player).Single(g => g.Name == "Molten Shell");
            int before = Game.CharacterPlayerStats(f.Player).GetValueOrDefault(Stat.BasePhysicalDamageReductionRating);
            await Game.UseInstantSkill(f.Player, gem.Id, 0, f.Player.Walk.Position(Game.AreaTime(f.Player)));
            return Game.CharacterPlayerStats(f.Player).GetValueOrDefault(Stat.BasePhysicalDamageReductionRating) - before;
        }
        int plain = await Armour(0);
        Assert.True(plain > 0);
        Assert.Equal(plain * 2, await Armour(100));
    }

    [Fact]
    public async Task A_guard_skills_buff_ends_by_the_rate()
    {
        async Task<double> Length(int percent)
        {
            using var f = new MinionUtilityTests.Fixture();
            using var clock = new GuardClock(f);
            using var stat = Stats(f.Player, (Stat.BuffTimePassedPlusPct, percent));
            f.Equip(("Immortal Call", 1));
            var gem = Game.GemSkillEffects(f.Player).Single(g => Game.SkillsFor(f.Player).EffectId(g.Effect) == "ImmortalCall");
            var charges = Game.ChargesOf(f.Player);
            var limits = charges.Limits(ChargeType.Endurance);
            charges.State.Set(ChargeType.Endurance, limits.Minimum + 3, 0, limits);
            await Game.UseInstantSkill(f.Player, gem.Id, 0, f.Player.Walk.Position(Game.AreaTime(f.Player)));
            double castAt = Game.AreaTime(f.Player);
            for (double t = castAt; t < castAt + 8; t += 0.01)
                if (Game.TriggeredGuardHit(f.Player, 1000, 0, 0, t).Physical >= 1000) return t - castAt;
            return 8;
        }
        double normal = await Length(0);
        Assert.InRange(normal, 1.2, 1.8);
        Assert.InRange(await Length(100), normal / 2 - .05, normal / 2 + .05);
    }
}

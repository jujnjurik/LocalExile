namespace GameServer.Gateway.Tests;

[Collection("Gateway")]
public sealed class PdfSyncHooksTests
{
    [Theory]
    [InlineData(0, 0)]
    [InlineData(20, 0)]
    [InlineData(25, 40)]
    [InlineData(30, 80)]
    public void Attack_damage_only_counts_fortification_above_twenty(int stacks, int expected)
    {
        using var fixture = new TriggeredSummonTests.Fixture(new AutomationTests.ManualClock(10));
        var player = fixture.Player;
        var stats = new Dictionary<uint, int>
        {
            [FortificationState.MaximumStat] = 10,
            [Stat.AttackDamagePlusPct] = 17,
        };
        if (stacks > 0) Assert.True(Game.FortificationOf(player).State.GrantExplicitStacks(Game.AreaTime(player), stacks));
        int Damage() => Game.FortificationAllyPlayerStats(player, stats)[Stat.AttackDamagePlusPct];
        Assert.Equal(17, Damage());
        stats[PassiveBuffAuras.AttackDamagePerFortificationAbove20] = 8;
        Assert.Equal(17 + expected, Damage());
        stats.Remove(PassiveBuffAuras.AttackDamagePerFortificationAbove20);
        Assert.Equal(17, Damage());
    }

    [Fact]
    public void Guardian_stamps_regeneration_for_peers_but_only_counts_own_self_affecting_skills_for_recovery()
    {
        using var fixture = new TriggeredSummonTests.Fixture(new AutomationTests.ManualClock(10));
        var p = fixture.Player;
        var skills = Program.Skills;
        var sources = new Dictionary<uint, int>();
        AuraCatalog.Aura Make(ushort id, string name) =>
            new(id, skills.EffectRow(name), name, name, id, 152, 0, 0);
        int Regen(IEnumerable<AuraCatalog.Aura> auras) =>
            AuraCatalog.RawStats(auras, 0, skills, Program.Stats)
                .Where(s => s.Key == Stat.LifeRegenerationRatePerMinutePct).Sum(s => s.Value);
        Assert.Equal(0, Regen([Game.WithCasterAuraStamps(p, Make(1, "Haste"), sources)]));
        sources[Stat.GuardianAurasGrantLifeRegenerationPerMinutePct] = 30;
        void Enable(ushort id, string name) => p.Auras[id] = Game.WithCasterAuraStamps(p, Make(id, name), sources);
        void Check(int n)
        {
            Assert.Equal(8L * n, Game.GuardianRecovery(p, 8));
            Assert.Equal(30 * n, Regen(p.Auras.Values.Where(a => a.AffectsSelf)));
        }
        Enable(4, "Pride");
        Enable(5, "HeraldOfAsh");
        Check(0);
        Enable(1, "Haste");
        Check(1);
        Enable(2, "Hatred");
        Check(2);
        Enable(3, "Clarity");
        Check(3);
        p.Auras.Remove(2);
        Check(2);
        Enable(2, "Hatred");
        Check(3);
        p.Auras[1] = p.Auras[1] with { AffectsSelf = false };
        Check(2);
        var ally = new Player(p.Layout, 1, 2);
        foreach (var (id, aura) in p.Auras)
            ally.ReceivedAuras[(p.Id, id)] = aura with { ExternalEffectPct = 0, AffectsSelf = true };
        Assert.Equal(90, Regen(Game.AffectingAuras(ally)));
        Assert.Equal(0L, Game.GuardianRecovery(ally, 8));
        sources.Clear();
        foreach (var (id, aura) in p.Auras)
            p.Auras[id] = Game.WithCasterAuraStamps(p, aura, sources);
        Assert.Equal(0, Regen(p.Auras.Values));
        Assert.Equal(0L, Game.GuardianRecovery(p, 0));
    }
}

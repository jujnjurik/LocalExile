namespace GameServer.Gateway.Tests;

public class EvasionMovementTests
{
    static CharacterStats.Pools Build(TriggeredSummonTests.Fixture fixture, params (uint Stat, int Value)[] extra)
    {
        var player = fixture.Player;
        using var hook = GameEvents.PlayerStatSources.Add("Game", (owner, sources) =>
        {
            if (!ReferenceEquals(owner, player)) return sources;
            var copy = new Dictionary<uint, int>(sources);
            foreach (var (stat, value) in extra) copy[stat] = value;
            return copy;
        });
        return Game.PoolsFor(player, 20);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(6_000)]
    [InlineData(100_000)]
    public void One_percent_per_X_final_evasion_up_to_the_retail_cap(int flatEvasion)
    {
        using var fixture = new TriggeredSummonTests.Fixture();
        fixture.Player.Clock.Stop();
        var plain = Build(fixture, (Stat.BaseEvasionRating, flatEvasion));
        var with = Build(fixture, (Stat.BaseEvasionRating, flatEvasion), (Stat.MovementVelocityPlus1PctPerXEvasionRating, 600));
        Assert.Equal(plain.Evasion, with.Evasion);
        Assert.Equal(Math.Min(Game.MovementPerEvasionCap, plain.Evasion / 600), with.MovementVelocityPct - plain.MovementVelocityPct);
        if (flatEvasion == 100_000) Assert.Equal(Game.MovementPerEvasionCap, with.MovementVelocityPct - plain.MovementVelocityPct);
    }

    [Fact]
    public void The_evasion_bonus_is_multiplied_by_the_final_stage_and_ignored_by_fixed_speed()
    {
        using var fixture = new TriggeredSummonTests.Fixture();
        fixture.Player.Clock.Stop();
        uint slow = BuffRows.FinalMovementKeys.First();
        (uint, int)[] evasion = [(Stat.BaseEvasionRating, 12_000), (Stat.MovementVelocityPlus1PctPerXEvasionRating, 600)];
        var plain = Build(fixture, (Stat.BaseEvasionRating, 12_000));
        int bonus = Math.Min(Game.MovementPerEvasionCap, plain.Evasion / 600);
        Assert.InRange(bonus, 1, Game.MovementPerEvasionCap);
        var halved = Build(fixture, [.. evasion, (slow, -50)]);
        Assert.Equal((int)Math.Round((100.0 + plain.MovementVelocityPct + bonus) * 0.5) - 100, halved.MovementVelocityPct);
        Assert.Equal(100, Build(fixture, [.. evasion, (Stat.MovementSpeedIsPctOfBase, 200)]).MovementVelocityPct);
        Assert.Equal(-100, Build(fixture, [.. evasion, (Stat.NoMovementSpeed, 1)]).MovementVelocityPct);
    }

    [Fact]
    public void A_module_hook_sees_the_final_evasion_and_adds_to_the_same_sum()
    {
        using var fixture = new TriggeredSummonTests.Fixture();
        var player = fixture.Player;
        player.Clock.Stop();
        var plain = Build(fixture, (Stat.BaseEvasionRating, 6_000));
        int seen = -1;
        using var hook = GameEvents.MovementSpeedIncrease.Add("Game", (p, sources, pools) =>
        {
            if (!ReferenceEquals(p, player)) return 0;
            seen = pools.Evasion;
            return 7;
        });
        var with = Build(fixture, (Stat.BaseEvasionRating, 6_000));
        Assert.Equal(plain.Evasion, seen);
        Assert.Equal(plain.MovementVelocityPct + 7, with.MovementVelocityPct);
    }
}

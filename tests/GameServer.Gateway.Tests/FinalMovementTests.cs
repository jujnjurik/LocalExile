namespace GameServer.Gateway.Tests;

public class FinalMovementTests
{
    static int Pool(TriggeredSummonTests.Fixture fixture, params (uint Stat, int Value)[] extra)
    {
        var player = fixture.Player;
        using var hook = GameEvents.PlayerStatSources.Add("Game", (owner, sources) =>
        {
            if (!ReferenceEquals(owner, player)) return sources;
            var copy = new Dictionary<uint, int>(sources);
            foreach (var (stat, value) in extra) copy[stat] = value;
            return copy;
        });
        return Game.PoolsFor(player, 20).MovementVelocityPct;
    }

    [Fact]
    public void The_final_stage_multiplies_fixes_stops_and_limits_the_increased_sum()
    {
        using var fixture = new TriggeredSummonTests.Fixture();
        fixture.Player.Clock.Stop();
        int baseline = Pool(fixture);
        uint slow = BuffRows.FinalMovementKeys.First();

        Assert.Equal((int)Math.Round((100.0 + baseline) * 0.5) - 100, Pool(fixture, (slow, -50)));
        Assert.Equal(100, Pool(fixture, (slow, -50), (Stat.MovementSpeedIsPctOfBase, 200)));
        Assert.Equal(-100, Pool(fixture, (Stat.NoMovementSpeed, 1)));
        Assert.Equal(0, Pool(fixture, (slow, -90), (Stat.MovementSpeedCannotBeReducedBelowBase, 1)));
        // A term of the increased sum (a thrown trap) is multiplied by the final stage like any other.
        double now = Game.AreaTime(fixture.Player);
        Game.RecordTrapThrow(fixture.Player, trap: true, 9000, now);
        Assert.Equal((int)Math.Round((100.0 + baseline + 40) * 0.5) - 100,
            Pool(fixture, (slow, -50), (Stat.MovementSpeedPlusPctOnThrowingTrap, 40), (Stat.MovementSpeedBonusWhenThrowingTrapMs, 9000)));
        Assert.Equal(100, Pool(fixture, (Stat.MovementSpeedIsPctOfBase, 200), (Stat.MovementSpeedPlusPctOnThrowingTrap, 40),
            (Stat.MovementSpeedBonusWhenThrowingTrapMs, 9000)));
    }
}

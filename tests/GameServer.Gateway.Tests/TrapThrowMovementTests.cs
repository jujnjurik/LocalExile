namespace GameServer.Gateway.Tests;

public class TrapThrowMovementTests
{
    // Deerstalker: movement_speed_+%_on_throwing_trap for movement_speed_bonus_when_throwing_trap_ms after a TRAP throw.
    [Fact]
    public void A_trap_throw_adds_the_items_movement_speed_to_the_pools_and_a_mine_does_not()
    {
        using var fixture = new TriggeredSummonTests.Fixture();
        var player = fixture.Player;
        player.Clock.Stop();
        using var worn = GameEvents.PlayerStatSources.Add("Game", (owner, sources) =>
        {
            if (!ReferenceEquals(owner, player)) return sources;
            var copy = new Dictionary<uint, int>(sources)
            {
                [Stat.MovementSpeedPlusPctOnThrowingTrap] = 35, [Stat.MovementSpeedBonusWhenThrowingTrapMs] = 9000,
            };
            return copy;
        });
        player.Pools = Game.PoolsFor(player, 20);
        int baseline = player.Pools.MovementVelocityPct;
        double now = Game.AreaTime(player);

        // A mine throw records nothing for this item.
        Assert.False(Game.RecordTrapThrow(player, trap: false, 9000, now));
        Assert.False(player.RecentEvents.Happened(Game.TrapThrowMovementEvent, now));
        Game.EnsureConditionalItemPools(player);
        Assert.Equal(baseline, player.Pools.MovementVelocityPct);
        // Without the item's time nothing is recorded either.
        Assert.False(Game.RecordTrapThrow(player, trap: true, 0, now));

        Assert.True(Game.RecordTrapThrow(player, trap: true, 9000, now));
        Assert.Equal(baseline + 35, player.Pools.MovementVelocityPct);
        // The event lasts the item's own nine seconds.
        Assert.True(player.RecentEvents.Happened(Game.TrapThrowMovementEvent, now + 8.9));
        Assert.False(player.RecentEvents.Happened(Game.TrapThrowMovementEvent, now + 9.1));
    }

    [Fact]
    public void The_throw_is_ignored_without_the_stat_and_an_older_roll_gives_its_own_value()
    {
        using var fixture = new TriggeredSummonTests.Fixture();
        var player = fixture.Player;
        player.Clock.Stop();
        player.Pools = Game.PoolsFor(player, 20);
        int baseline = player.Pools.MovementVelocityPct;
        double now = Game.AreaTime(player);
        Assert.True(Game.RecordTrapThrow(player, trap: true, 9000, now));
        Assert.Equal(baseline, player.Pools.MovementVelocityPct);

        using var older = GameEvents.PlayerStatSources.Add("Game", (owner, sources) =>
            ReferenceEquals(owner, player)
                ? new Dictionary<uint, int>(sources) { [Stat.MovementSpeedPlusPctOnThrowingTrap] = 15 }
                : sources);
        Game.EnsureConditionalItemPools(player);
        Game.MarkPlayerStats(player, PlayerStatStep.Sources);
        player.Pools = Game.PoolsFor(player, 20);
        Assert.Equal(baseline + 15, player.Pools.MovementVelocityPct);
    }
}

namespace GameServer.Gateway.Tests;

public class DerivedStatsRevisionTests
{
    // A mod's GameEvents.DerivedStats subscription must reach a player whose equipment and stats did not change, on
    // load and on unload (hot reload), without waiting for another input to change. StepPlayerStats now marks the offence
    // step when GameEvents.DerivedStats.Revision changes. This test checks that behaviour end to end; in the test frame it
    // also passes without the revision check (a module-owned subscription re-runs the step through another path), so the
    // production case of a mod-owned subscription is covered by the mod's own in-game load and unload check.
    [Fact]
    public async Task Subscribing_and_unsubscribing_derived_stats_recomputes_the_player()
    {
        using var f = new MinionUtilityTests.Fixture();
        var player = f.Player;
        player.Connection.LockstepClient = false;
        await player.Frames.Join("test", f.Stream, f.Ciphers, player);
        const uint marker = Stat.UniqueLionsRoarMeleePhysicalDamagePlusPctFinal;
        int calls = 0;
        await player.Frames.Run(() =>
        {
            // Let the first build and anything it schedules settle, so that only the subscription can change the player.
            for (int i = 0; i < 5; i++) Game.StepPlayerStats(player);
            Assert.Equal(0, Game.PlayerStatValues(player).GetValueOrDefault(marker));

            var subscription = GameEvents.DerivedStats.Add("Game",
                (p, stats) => { if (ReferenceEquals(p, player)) { calls++; stats[marker] = 77; } });
            try
            {
                Game.StepPlayerStats(player);
                Assert.Equal(77, Game.PlayerStatValues(player).GetValueOrDefault(marker));
                Assert.Equal(1, calls);
                Game.StepPlayerStats(player);
                Assert.Equal(1, calls);
            }
            finally { subscription.Dispose(); }
            Game.StepPlayerStats(player);
            Assert.Equal(0, Game.PlayerStatValues(player).GetValueOrDefault(marker));
            return Task.CompletedTask;
        });
        Assert.Equal(1, calls);
    }
}

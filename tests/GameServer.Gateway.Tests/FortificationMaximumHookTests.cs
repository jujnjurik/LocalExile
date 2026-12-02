namespace GameServer.Gateway.Tests;

public class FortificationMaximumHookTests
{
    // A PlayerStatSources subscriber that adds to base_max_fortification must count in the session maximum
    // the sources step reports, as an item's does.
    [Fact]
    public void A_sources_subscriber_adds_to_the_fortification_maximum()
    {
        using var fixture = new TriggeredSummonTests.Fixture();
        var player = fixture.Player;
        player.Clock.Stop();
        int Maximum() => Game.CharacterStatSources(player).Stats.GetValueOrDefault(FortificationSession.Maximum);
        int baseline = Maximum();
        using var hook = GameEvents.PlayerStatSources.Add("Game", (owner, sources) =>
            ReferenceEquals(owner, player)
                ? new Dictionary<uint, int>(sources)
                    { [FortificationState.MaximumStat] = sources.GetValueOrDefault(FortificationState.MaximumStat) + 10 }
                : sources);
        Assert.Equal(baseline + 10, Maximum());
    }
}

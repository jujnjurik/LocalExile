namespace GameServer.Gateway.Tests;

public sealed class SkillPlacementRecentEventTests
{
    [Fact]
    public void Mines_preserve_the_combined_event_without_recording_or_extending_the_trap_event()
    {
        var recent = new RecentEvents();
        recent.RecordSkillPlacement(1, mine: true);
        Assert.Null(recent.LastWindow(StatConditions.PlacedTrap));
        Assert.Equal(1d, recent.LastWindow(StatConditions.PlacedTrapOrMine)!.Value.From);

        recent.RecordSkillPlacement(2, mine: false);
        recent.RecordSkillPlacement(5, mine: true);
        Assert.Equal(2d, recent.LastWindow(StatConditions.PlacedTrap)!.Value.From);
        Assert.Equal(5d, recent.LastWindow(StatConditions.PlacedTrapOrMine)!.Value.From);

        recent.RecordSkillPlacement(7, mine: false);
        Assert.Equal(7d, recent.LastWindow(StatConditions.PlacedTrap)!.Value.From);
    }
}

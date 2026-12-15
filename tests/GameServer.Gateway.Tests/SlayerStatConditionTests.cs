namespace GameServer.Gateway.Tests;

public sealed class SlayerStatConditionTests
{
    [Fact]
    public void Slayer_area_per_recent_kill_stays_unfolded_across_kill_counts()
    {
        const string statId = "slayer_area_of_effect_+%_per_enemy_killed_recently_up_to_50%";
        uint key = Stat.SlayerAreaOfEffectPlusPctPerEnemyKilledRecentlyUpTo50Pct;

        Assert.Equal(StatConditions.State.None, StatConditions.Of(statId,
            new StatConditions.Subject { Amounts = new Dictionary<string, long> { [StatConditions.KilledEnemy] = 0 } }));
        Assert.Equal(StatConditions.State.None, StatConditions.Of(statId,
            new StatConditions.Subject { Amounts = new Dictionary<string, long> { [StatConditions.KilledEnemy] = 10 } }));

        Assert.Equal(5, Game.FoldPassiveConditions(new Dictionary<uint, int> { [key] = 5 },
            new StatConditions.Subject { Amounts = new Dictionary<string, long> { [StatConditions.KilledEnemy] = 0 } })
            .GetValueOrDefault(key));
        Assert.Equal(10, Game.FoldPassiveConditions(new Dictionary<uint, int> { [key] = 10 },
            new StatConditions.Subject { Amounts = new Dictionary<string, long> { [StatConditions.KilledEnemy] = 10 } })
            .GetValueOrDefault(key));
    }
}

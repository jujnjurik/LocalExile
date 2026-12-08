namespace GameServer.Gateway.Tests;

public class MonsterLeechFromPlayerTests
{
    [Fact]
    public void A_player_with_the_leech_immunity_stat_cannot_be_leeched_from_by_monsters()
    {
        Assert.True(Game.MonsterMayLeechFrom(new Dictionary<uint, int>()));
        Assert.True(Game.MonsterMayLeechFrom(new Dictionary<uint, int> { [Stat.CannotHaveLifeLeechedFrom] = 0 }));
        Assert.False(Game.MonsterMayLeechFrom(new Dictionary<uint, int> { [Stat.CannotHaveLifeLeechedFrom] = 1 }));
    }
}

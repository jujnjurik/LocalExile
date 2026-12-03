namespace GameServer.Gateway.Tests;

/// <summary>poison_reflected_to_self: the retail flag (1) reflects Poison while the player has fewer than 100; a value above 1
/// is the limit.</summary>
public sealed class PoisonReflectionLimitTests
{
    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 100)]
    [InlineData(100, 100)]
    [InlineData(150, 150)]
    public void LimitFollowsTheFlagValue(int flag, int limit) => Assert.Equal(limit, Game.PoisonReflectionLimit(flag));
}

using GameServer.Core.World;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Gateway.Tests;

public sealed class PoisonReflectionLimitTests
{
    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(1, 0, 100)]
    [InlineData(2, 0, 100)]
    [InlineData(150, 0, 100)]
    [InlineData(0, 150, 150)]
    [InlineData(2, 150, 150)]
    public void OnlyTheSeparateOverrideChangesTheStockThreshold(int flag, int threshold, int expected) =>
        Assert.Equal(expected, Game.PoisonReflectionLimit(flag, threshold));

    [Theory]
    [InlineData(1, 0, 100)]
    [InlineData(2, 0, 100)]
    [InlineData(0, 150, 150)]
    public void AHitReflectsPoisonUntilTheEffectiveThreshold(int flag, int threshold, int cap)
    {
        using var f = new TriggeredSummonTests.Fixture();
        var player = f.Player;
        var values = new Dictionary<uint, int>
        {
            [Stat.PoisonReflectedToSelf] = flag,
            [ServerStatIds.PoisonReflectionThresholdOverride] = threshold,
            [Stat.BaseChanceToPoisonOnHitPct] = 100,
        };
        var victim = new SpawnedMonster("poison-test", new(100, 100, 0), 0, 0, 1000) { Hostile = true, Life = 1000 };
        var random = new Random(45);
        double now = Game.AreaTime(player);
        for (int i = 0; i < cap - 1; i++)
            Assert.True(player.IncomingAilments.ApplyPoison(now, 1, 10));

        void Hit() => Game.AilmentsOnHitLocked(player, 7101u, victim, DamagePacket.Of(DamageType.Physical, 100, 100),
            spell: false, critical: false, criticalMultiplier: 150, values, null, now, random,
            poison: new(100, 10, 10, 10, 10, 2));
        Hit();
        Assert.Equal(cap, player.IncomingAilments.PoisonStacks(now));
        Hit();
        Assert.Equal(cap, player.IncomingAilments.PoisonStacks(now));
    }
}

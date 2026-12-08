namespace GameServer.Gateway.Tests;

public sealed class PredictiveMovementStatsTests
{
    [Fact]
    public void Predictive_walk_uses_published_movement_and_keeps_channel_scaling()
    {
        var player = new Player(new(1, "predictive walk", 300, 300, 100, 100, null, []), 1, 1)
        {
            Connection = { LockstepClient = false },
            Pools = new(1, 50, 50, 0, 0, MovementVelocityPct: -30),
        };
        player.ApplyMovementSpeedAt(0);
        Assert.Equal(Program.WalkSpeed * .7, player.Walk.Speed, 6);

        var stats = player.Area.Stats;
        stats.Created(player.Id, [(Stat.MovementVelocityPlusPct, 20)]);
        player.ApplyMovementSpeedAt(0);
        Assert.Equal(Program.WalkSpeed * 1.2, player.Walk.Speed, 6);

        player.ChannelSkill = 0x10c;
        player.ChannelMovement = (0x10c, -28);
        player.ApplyMovementSpeedAt(0);
        Assert.Equal(Program.WalkSpeed * 1.2 * .72, player.Walk.Speed, 6);

        stats.Created(player.Id, [(Stat.MovementVelocityPlusPct, 0)]);
        player.ApplyMovementSpeedAt(0);
        Assert.Equal(Program.WalkSpeed * .72, player.Walk.Speed, 6);
    }
}

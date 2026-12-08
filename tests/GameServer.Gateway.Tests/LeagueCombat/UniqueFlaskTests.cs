using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

public class UniqueFlaskTests
{
    [Fact]
    public void Consecrated_ground_flask_base_crit_joins_attack_increases_only_for_covered_targets()
    {
        var player = new Player(new(1, "faith", 100, 100, 100, 100, null, []), 0, 1);
        player.Pools = player.Pools with { CriticalStrikeChancePct = 100 };
        var attackStats = new Dictionary<uint, int>
        {
            [Stat.BaseMeleeCriticalStrikeChanceWhileUnarmedPct] = 500,
            [Stat.CriticalStrikeChancePlusPctVsBlindedEnemies] = 100,
        };
        player.FlaskGrounds.Add(new(FlaskGrounds.Kind.ConsecratedGround, 10, 10, 20, 100));
        player.Area.Monsters[7] = new SpawnedMonster("inside", new(10, 10, 0), 0, 0, 100) { Hostile = true };
        player.Area.Monsters[8] = new SpawnedMonster("outside", new(50, 50, 0), 0, 0, 100) { Hostile = true };
        typeof(Game).GetMethod("SyncFlaskGroundZones", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(null, [player]);
        player.Area.Grid.Set(new(7), (10, 10));
        player.Area.Grid.Set(new(8), (50, 50));
        player.Area.Zones.Update(moved: true);

        var flask = new Dictionary<uint, int>
        {
            [Stat.LocalFlaskCriticalStrikeChanceAgainstEnemiesOnConsecratedGroundPctDuringEffect] = 200,
            [Stat.LocalUniqueFlaskCriticalStrikeChancePlusPctVsEnemiesOnConsecratedGroundDuringFlaskEffect] = 20,
        };
        player.UtilityFlaskEffects.Start(new(1, 0, "test", new(0, 0, "test", [], 10, 1, 10), 1, null,
            UtilityFlasks.DuringEffectSources(flask, 1.5), 0, 10));

        var arrow = Game.CaptureArrowDistanceCritical(player, 40, 100,
            (increase, addedBase) => (int)((500 + addedBase) * (200 + increase) / 100));
        Assert.Equal(2160, arrow.On(player, 7, 70));
        Assert.Equal(1200, arrow.On(player, 8, 70));

        var captured = Game.AttackCriticalChanceVsGround(player, attackStats, release: true);
        Assert.Equal(1840, Game.CriticalChanceOn(player, 7, 1000, 1500, captured)); // 8% base, 130% increased
        Assert.Equal(1000, Game.CriticalChanceOn(player, 8, 1000, 1500, captured));
        player.FlaskGrounds.SetBlinded(7, true, () => 99);
        player.FlaskGrounds.SetProfane(7, true, true, 1, () => 100);
        Assert.Equal(3440, Game.CriticalChanceOn(player, 7, 1000, 1500, captured)); // 8% base, 330% increased

        player.UtilityFlaskEffects.End(10, all: false, out _);
        var expired = Game.AttackCriticalChanceVsGround(player, attackStats);
        Assert.Equal(2000, Game.CriticalChanceOn(player, 7, 1000, 1500, expired)); // 5% base, 300% increased
    }

}

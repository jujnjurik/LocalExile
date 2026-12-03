using GameServer.Core.Accounts;

namespace GameServer.Gateway.Tests;

/// <summary>area_of_effect_+%_per_enemy_killed_recently joins the increased area per kill, up to the retail 50%; the server
/// stat area_of_effect_per_enemy_killed_recently_cap_% sets another cap.</summary>
public sealed class AreaPerKillNativeTests
{
    static Dictionary<uint, int> With(params (uint Name, int Value)[] stats) =>
        stats.ToDictionary(s => s.Name, s => s.Value);

    [Theory]
    [InlineData(1, 0, 0)]
    [InlineData(1, 30, 30)]
    [InlineData(1, 80, 50)]
    [InlineData(2, 40, 50)]
    [InlineData(0, 40, 0)]
    public void RetailCapIsFifty(int perKill, int kills, long expected) =>
        Assert.Equal(expected, Slayer.AreaFromKillsNative(With((Stat.AreaOfEffectPlusPctPerEnemyKilledRecently, perKill),
            (Slayer.EnemiesKilledRecently, kills))));

    [Theory]
    [InlineData(80, 80)]
    [InlineData(300, 300)]
    [InlineData(2000, 1000)]
    public void GrantedCapReplacesIt(int kills, long expected) =>
        Assert.Equal(expected, Slayer.AreaFromKillsNative(With((Stat.AreaOfEffectPlusPctPerEnemyKilledRecently, 1),
            (Slayer.EnemiesKilledRecently, kills), (ServerStatIds.AreaPerKillCap, 1000))));

    [Theory]
    [InlineData(false, 50)]
    [InlineData(true, 60)]
    public async Task Area_from_equipped_shield_tracks_kills_for_non_slayer(bool grantThroughLaterSource, int areaAtSixty)
    {
        using var f = new TriggeredSummonTests.Fixture();
        var player = f.Player;
        player.LeagueModule = new(new League("area-test", "Standard", false, false), new HashSet<string>(["Game", "area-test-source"]));
        var items = Game.ItemsOf(player);
        items.Remove(PlayerInventories.Weapon1, items.Items(PlayerInventories.Weapon1).Single().Id);
        var shield = new UniqueCatalog(Program.Items).Create("Zeel's Amplifier", new Random(7))!;
        if (grantThroughLaterSource)
        {
            ushort native = Program.Items.Mods.ById("AreaOfEffectPerEnemyKilledRecentlyUnique__1")!.Hash;
            shield = shield with { Mods = shield.Mods.Where(mod => mod.Hash != native).ToArray() };
        }
        var equipped = items.Put(PlayerInventories.Offhand1, new(2, 0, 0, shield));

        // The Game module subscribes before the modifier that grants the native input and its cap.
        using var slayer = GameEvents.PlayerStatSources.Add("Game", Slayer.PlayerStats);
        using var modSource = GameEvents.PlayerStatSources.Add("area-test-source", (owner, stats) =>
        {
            if (grantThroughLaterSource && ReferenceEquals(owner, player)
                && Game.ItemsOf(owner).Items(PlayerInventories.Offhand1).Any(item => item.Id == equipped.Id))
            {
                stats[Stat.AreaOfEffectPlusPctPerEnemyKilledRecently] = 1;
                stats[ServerStatIds.AreaPerKillCap] = 1000;
            }
            return stats;
        });
        var clock = new TestClock { Time = 10 };
        var previous = Game.AreaUpdateContext.Value;
        Game.AreaUpdateContext.Value = new(f.Lifetime, clock);
        try
        {
            int Area()
            {
                Game.StepPlayerStats(player);
                return Game.CharacterPlayerStats(player).GetValueOrDefault(SkillArea.BaseIncreased);
            }
            var target = new SpawnedMonster("target", player.Walk, 0, 0, 100);
            var kill = new KillContext(player, target, "target", (100, 100));
            void RecordKill()
            {
                // A player kill reaches both the generic recent conditions and the module's kill subscriber.
                player.RecentEvents.RecordAmount(StatConditions.KilledEnemy, clock.Time);
                Slayer.Kill(kill);
            }
            int baseline = Area();
            Assert.Equal(0, Game.CharacterPlayerStats(player).GetValueOrDefault(Slayer.AreaPerEnemyKilled));
            Assert.Equal(0, Game.CharacterPlayerStats(player).GetValueOrDefault(Slayer.MoreIfKilledRecently));

            RecordKill();
            await Slayer.Tick(player);
            Assert.Equal(baseline + 1, Area());
            for (int i = 1; i < 5; i++) RecordKill();
            await Slayer.Tick(player);
            Assert.Equal(baseline + 5, Area());
            for (int i = 5; i < 60; i++) RecordKill();
            await Slayer.Tick(player);
            Assert.Equal(baseline + areaAtSixty, Area());
            Assert.Equal(60, Game.CharacterPlayerStats(player).GetValueOrDefault(Slayer.EnemiesKilledRecently));

            clock.Time = 14;
            await Slayer.Tick(player);
            Assert.Equal(baseline, Area());

            RecordKill();
            await Slayer.Tick(player);
            Assert.Equal(baseline + 1, Area());
            items.Remove(PlayerInventories.Offhand1, equipped.Id);
            await Slayer.Tick(player);
            Assert.Equal(baseline, Area());
            Assert.Equal(0, Game.CharacterPlayerStats(player).GetValueOrDefault(Slayer.EnemiesKilledRecently));
        }
        finally { Game.AreaUpdateContext.Value = previous; }
    }

    sealed class TestClock : IPlayerUpdateSchedule
    {
        public double Time;
        public double Now(Player player) => Time;
        public Task Wait(int milliseconds, CancellationToken stopping) => throw new NotSupportedException();
    }
}

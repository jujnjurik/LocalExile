using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

public class ShaperOfFlamesTests
{
    static Func<uint, int> With(params (string Stat, int Value)[] stats) =>
        name => stats.Where(s => Stat.Of(s.Stat) == name).Sum(s => s.Value);

    static SpawnedMonster At(int x) => new($"at {x}", new(x, 100, 1), 0, 0, 100)
        { Mods = new([], [], new(new Dictionary<uint, int>())) };

    // Shaper of Flames: "All Damage can Ignite" puts a physical hit's damage into the ignite's base (90% per second) and
    // lets it ignite at all; "Hits always Ignite" needs no chance roll.
    [Fact]
    public void All_damage_can_ignite_and_hits_always_ignite()
    {
        var physical = DamagePacket.Of(DamageType.Physical, 100, 100);
        var shaper = With(("all_damage_can_ignite", 1), ("always_ignite", 1));
        var rows = AilmentPanelStats.Compute(new("spell", Spell: true), physical, new DamageConversion(), shaper);
        Assert.Contains((Stat.MinimumIgniteDamageToDealPerMinuteFromNonCriticalSpellDamage, 5400), rows);
        var plain = AilmentPanelStats.Compute(new("spell", Spell: true), physical, new DamageConversion(), With());
        Assert.Contains((Stat.MinimumIgniteDamageToDealPerMinuteFromNonCriticalSpellDamage, 0), plain);

        var settings = MonsterIgnites.Settings.From(rows, "spell", shaper);
        Assert.Equal(100, settings.Chance);
        Assert.True(settings.CanIgnite(physical));
        Assert.False(MonsterIgnites.Settings.From(plain, "spell", With()).CanIgnite(physical));

        var player = new Player(new(1, "shaper", 300, 300, 100, 100, null, []), 1, 1);
        var m = At(100);
        player.Area.Monsters[1] = m;
        Assert.NotNull(Game.IgniteOnHitLocked(player, 1, m, settings, critical: false, now: .25));
        Assert.Equal(90, m.Ignites.PerSecond(.25), 3);
    }

    // "Enemies Ignited by you have 40% of Physical Damage converted to Fire Damage": only while the monster burns.
    [Fact]
    public void Ignited_enemies_convert_physical_damage_to_fire()
    {
        var player = new Player(new(1, "shaper", 300, 300, 100, 100, null, []), 1, 1) { PlayerLife = 300 };
        var m = At(100);
        player.Area.Monsters[1] = m;
        var shaper = With(("enemies_ignited_by_you_have_physical_damage_%_converted_to_fire", 40));
        Assert.Null(Game.EnemyAuraConversionLocked(player, m, (100, 100), .25, shaper));

        Assert.True(m.Ignites.Add(0, 10, 4));
        var conversion = Game.EnemyAuraConversionLocked(player, m, (100, 100), .25, shaper);
        Assert.NotNull(conversion);
        var hit = DamagePacket.Of(DamageType.Physical, 100, 100).Convert(conversion);
        Assert.Equal((60.0, 40.0), (hit[DamageType.Physical].Min, hit[DamageType.Fire].Min));
        Assert.Null(Game.EnemyAuraConversionLocked(player, m, (100, 100), .25, With()));
    }

    [Fact]
    public void Ignite_hooks_scale_own_hits_and_isolate_conversion_by_owner()
    {
        const string owner = "Game";
        var shaper = new Player(new(1, "shaper", 300, 300, 100, 100, null, []), 1, 1) { PlayerLife = 300 };
        var other = new Player(new(2, "other", 300, 300, 100, 100, null, []), 2, 2) { PlayerLife = 300 };
        using var sourcesSub = GameEvents.PlayerStatSources.Add(owner, (p, s) =>
        {
            if (ReferenceEquals(p, shaper))
                s[Stat.EnemiesIgnitedByYouHavePhysicalDamagePctConvertedToFire] = 40;
            return s;
        });
        using var appSub = Game.IgniteApplication.Add(owner, static (_, _, origin, adjustment) => adjustment with
        {
            DamageFactor = adjustment.DamageFactor * (origin == Game.IgniteOrigin.OwnHit ? 1.5 : 1),
            PhysicalConversionDelta = adjustment.PhysicalConversionDelta + (origin == Game.IgniteOrigin.ProxyHit ? -40 : 40),
        });
        using var convSub = Game.IgnitedEnemyConversion.Add(owner, static (p, monster, now, _) =>
            monster.Ignites.ActivePhysicalConversion(now, p));
        int GetStat(uint key) => key == Stat.EnemiesIgnitedByYouHavePhysicalDamagePctConvertedToFire ? 40 : 0;

        var target = At(100);
        var near = At(110);
        shaper.Area.Monsters[1] = target;
        shaper.Area.Monsters[2] = near;
        other.Area.Monsters[1] = target;

        var baseSettings = new MonsterIgnites.Settings(100, 100, 100, 100, 100, 4) { Spread = 15 };
        Assert.NotNull(Game.IgniteOnHitLocked(shaper, 1, target, baseSettings, critical: false, now: 1.0));
        Assert.Equal(150, target.Ignites.PerSecond(1.0), 5);
        Assert.Equal(80, target.Ignites.ActivePhysicalConversion(1.0, shaper));
        Assert.Equal(0, target.Ignites.ActivePhysicalConversion(1.0, other));

        var conversion = Game.EnemyAuraConversionLocked(shaper, target, (100, 100), 1.0, GetStat);
        Assert.NotNull(conversion);
        var hit = DamagePacket.Of(DamageType.Physical, 100, 100).Convert(conversion);
        Assert.Equal(20.0, hit[DamageType.Physical].Min, 6);
        Assert.Equal(80.0, hit[DamageType.Fire].Min, 6);

        // Proliferation preserves ConversionOwner on the copied ignite.
        Game.MonsterAilmentChangesLocked(shaper, now: 1.25);
        Assert.Equal(80, near.Ignites.ActivePhysicalConversion(1.25, shaper));
        Assert.Equal(0, near.Ignites.ActivePhysicalConversion(1.25, other));

        // Proxy hits (playerIgnite: true, ownIgnite: false) receive neither the own-hit multiplier nor owner conversion.
        var proxyTarget = At(130);
        shaper.Area.Monsters[3] = proxyTarget;
        Assert.NotNull(Game.IgniteOnHitLocked(shaper, 3, proxyTarget, baseSettings, critical: false, now: 1.0,
            default(Game.AttackAilmentGains), out _, playerIgnite: true, ownIgnite: false));
        Assert.Equal(100, proxyTarget.Ignites.PerSecond(1.0), 5);
        Assert.Equal(0, proxyTarget.Ignites.ActivePhysicalConversion(1.0, shaper));

        // Direct application adjusts damage via IgniteOrigin.Direct and keeps ConversionOwner.
        var directTarget = At(140);
        shaper.Area.Monsters[4] = directTarget;
        Assert.NotNull(Game.IgniteLocked(shaper, 4, directTarget, new(DamageType.Fire, 100, 4), 1.0));
        Assert.Equal(100, directTarget.Ignites.PerSecond(1.0), 5);
        Assert.Equal(80, directTarget.Ignites.ActivePhysicalConversion(1.0, shaper));
    }
}

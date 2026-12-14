using GameServer.Core.Accounts;

namespace GameServer.Gateway.Tests;

public class StrengthDamagePerTenTests
{
    static Func<uint, int> Stats(params (uint Stat, int Value)[] values)
    {
        var map = values.ToDictionary(v => v.Stat, v => v.Value);
        return key => map.GetValueOrDefault(key);
    }

    [Theory]
    [InlineData(100, 0, 20)]   // the inherent bonus: 1% per 5
    [InlineData(100, 1, 30)]   // the stock stat (a flag): 3% per complete 10
    [InlineData(100, 5, 30)]   // any value other than zero is the same flag, never a coefficient
    [InlineData(99, 1, 27)]
    [InlineData(9, 1, 0)]
    [InlineData(-20, 1, 0)]
    public void Strength_bonus_follows_the_retail_stat_when_it_is_not_zero(int strength, int flag, int expected) =>
        Assert.Equal(expected, DamageStats.StrengthDamageBonus(strength, noInherent: false, flag));

    [Theory]
    [InlineData(100, 0, 2, 20 + 20)]   // the extra applies to the inherent bonus as well
    [InlineData(100, 1, 2, 50)]        // 3% + 2% per 10 Strength
    [InlineData(99, 1, 2, 45)]
    [InlineData(9, 1, 2, 0)]
    public void The_extra_per_ten_adds_to_whichever_rule_applies(int strength, int flag, int extra, int expected) =>
        Assert.Equal(expected, DamageStats.StrengthDamageBonus(strength, noInherent: false, flag, extra));

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 0)]
    [InlineData(1, 2)]
    public void No_inherent_bonus_wins_over_the_item(int flag, int extra) =>
        Assert.Equal(0, DamageStats.StrengthDamageBonus(500, noInherent: true, flag, extra));

    [Fact]
    public void Iron_Will_Iron_Grip_and_the_melee_pool_read_the_same_bonus()
    {
        var plain = Stats((Stat.Strength, 100));
        var oldFortress = Stats((Stat.Strength, 100), (DamageStats.StrengthDamagePerTenInstead, 1));
        var newFortress = Stats((Stat.Strength, 100), (DamageStats.StrengthDamagePerTenInstead, 5), (DamageStats.StrengthDamageExtraPerTen, 2));
        var noInherent = Stats((Stat.Strength, 100), (DamageStats.StrengthDamagePerTenInstead, 5), (DamageStats.StrengthDamageExtraPerTen, 2),
            (Stat.GainNoInherentBonusFromStrength, 1));
        Assert.Equal(20, DamageStats.StrengthDamageBonus(plain));
        Assert.Equal(30, DamageStats.StrengthDamageBonus(oldFortress));
        Assert.Equal(50, DamageStats.StrengthDamageBonus(newFortress));
        Assert.Equal(0, DamageStats.StrengthDamageBonus(noInherent));

        // Iron Will adds it to spell damage, Iron Grip to projectile physical attacks.
        Assert.Equal(50, DamageStats.SpellIncrease(Stats((Stat.Strength, 100), (Stat.StrongCasting, 1),
            (DamageStats.StrengthDamagePerTenInstead, 5), (DamageStats.StrengthDamageExtraPerTen, 2))));
        Assert.Equal(20, DamageStats.SpellIncrease(Stats((Stat.Strength, 100), (Stat.StrongCasting, 1))));
        Assert.Equal(50, DamageStats.AttackStrengthBonus(Stats((Stat.Strength, 100), (Stat.KeystoneStrongBowman, 1),
            (DamageStats.StrengthDamagePerTenInstead, 5), (DamageStats.StrengthDamageExtraPerTen, 2)),
            melee: false, projectile: true, physicalHistory: true));
    }

    [Fact]
    public void The_extra_is_a_stat_of_the_servers_own()
    {
        Assert.False(StatCatalog.IsClientId(DamageStats.StrengthDamageExtraPerTen));
        Assert.Equal(DamageStats.StrengthDamageExtraPerTen, Program.Stats.Id("strength_damage_bonus_extra_percent_per_10_strength"));
    }

    [Fact]
    public void A_stat_source_reaches_the_pool_Iron_Will_and_Iron_Grip_through_the_same_player_stats()
    {
        string path = Path.Combine(Path.GetTempPath(), $"str-damage-{Guid.NewGuid():N}.db");
        var previous = Program.GameLogicOrNull;
        Saves.Open(path);
        Program.SetGameLogic(new GameServer.Modules.Game.GameLogic());
        var player = new Player(new(1, "str-damage", 100, 100, 10, 10, null, []), 1, 1)
        {
            Character = { Name = $"Str{Guid.NewGuid():N}", Experience = CharacterStats.ExperienceFor(100) },
            PlayerLife = 1000,
            Instance = new(),
            Pools = new(100, 1000, 1000, 0, 0, Strength: 1000, Dexterity: 1000, Intelligence: 1000),
            LeagueModule = new(new League("test", "Standard", false, false), new HashSet<string>(["Game"])),
        };
        player.Clock.Stop();
        try
        {
            int Pool() => Game.BuildPoolsFor(player, 100).MeleePhysicalDamagePct;
            var stats = new Dictionary<uint, int>();
            using var source = GameEvents.PlayerStatSources.Add("Game", (owner, sources) =>
            {
                if (!ReferenceEquals(owner, player)) return sources;
                var next = new Dictionary<uint, int>(sources);
                foreach (var (key, value) in stats) next[key] = value;
                return next;
            });
            int strength = Game.CharacterPlayerStats(player).GetValueOrDefault(Stat.Strength);
            Assert.True(strength >= 100);
            int Bonus(Func<uint, int> get) => (int)DamageStats.StrengthDamageBonus(get);
            Func<uint, int> Get() { var now = Game.CharacterPlayerStats(player); return key => now.GetValueOrDefault(key); }

            int inherent = Bonus(Get());
            Assert.Equal(strength / 5, inherent);
            int poolStrength = Game.BuildPoolsFor(player, 100).Strength;
            int rest = Pool() - DamageStats.StrengthDamageBonus(poolStrength, false, 0);   // what the pool has besides Strength's bonus
            stats[DamageStats.StrengthDamagePerTenInstead] = 5;
            stats[DamageStats.StrengthDamageExtraPerTen] = 2;
            stats[Stat.StrongCasting] = 1;
            int expected = 5 * (strength / 10);
            Assert.Equal(expected, Bonus(Get()));
            // Iron Will adds it to spell damage; the melee pool takes it as Strength's own bonus, once.
            Assert.Equal(expected, (int)DamageStats.SpellIncrease(Get()) - Get()(Stat.SpellDamagePlusPct));
            Assert.Equal(rest + DamageStats.StrengthDamageBonus(poolStrength, false, 5, 2), Pool());
        }
        finally
        {
            PlayerInventories.Forget(player.Character.Name!);
            Program.SetGameLogic(previous!);
            TestEnvironment.ReleaseSaves(path);
        }
    }
}

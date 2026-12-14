using GameServer.Core.Accounts;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

public sealed class GroundCriticalTests : IDisposable
{
    readonly string save = Path.Combine(Path.GetTempPath(), $"ground-crit-{Guid.NewGuid():N}.db");
    readonly IGameLogic? previous = Program.GameLogicOrNull;
    readonly List<Player> players = [];

    public GroundCriticalTests()
    {
        Saves.Open(save);
        Program.SetGameLogic(new GameServer.Modules.Game.GameLogic());
    }

    public void Dispose()
    {
        foreach (var player in players)
        {
            player.Closed = true;
            if (player.Character.Name is { Length: > 0 } name)
                PlayerInventories.Forget(name);
        }
        Program.SetGameLogic(previous!);
        TestEnvironment.ReleaseSaves(save);
    }

    Player CreatePlayer(string tag)
    {
        string name = $"{tag}-{Guid.NewGuid():N}";
        var player = new Player(new(1, name, 1000, 1000, 100, 100, null, []), 1, 1)
        {
            Character = { Name = name, Experience = CharacterStats.ExperienceFor(90) },
            PlayerLife = 1000,
            PlayerMana = 1000,
            Instance = new(),
            Pools = new(90, 1000, 1000, 0, 0, Strength: 1000, Dexterity: 1000, Intelligence: 1000),
            LeagueModule = new(new League("test", "Standard", false, false), new HashSet<string>(["Game"])),
        };
        player.Clock.Stop();
        players.Add(player);
        return player;
    }

    static void SetupGroundMonsters(Player player)
    {
        player.FlaskGrounds.Add(new(FlaskGrounds.Kind.ConsecratedGround, 10, 10, 20, 100));
        player.Area.Monsters[7] = new SpawnedMonster("inside", new(10, 10, 0), 0, 0, 100) { Hostile = true };
        player.Area.Monsters[8] = new SpawnedMonster("outside", new(50, 50, 0), 0, 0, 100) { Hostile = true };
        typeof(Game).GetMethod("SyncFlaskGroundZones", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(null, [player]);
        player.Area.Grid.Set(new(7), (10, 10));
        player.Area.Grid.Set(new(8), (50, 50));
        player.Area.Zones.Update(moved: true);
    }

    static void StartConsecratedCritFlask(Player player, int baseCritPermyriad, int increasedCritPct, double effect = 1.0)
    {
        var flask = new Dictionary<uint, int>();
        if (baseCritPermyriad != 0)
            flask[Stat.LocalFlaskCriticalStrikeChanceAgainstEnemiesOnConsecratedGroundPctDuringEffect] = baseCritPermyriad;
        if (increasedCritPct != 0)
            flask[Stat.LocalUniqueFlaskCriticalStrikeChancePlusPctVsEnemiesOnConsecratedGroundDuringFlaskEffect] = increasedCritPct;
        player.UtilityFlaskEffects.Start(new(1, 0, "test", new(0, 0, "test", [], 10, 1, 10), 1, null,
            UtilityFlasks.DuringEffectSources(flask, effect), 0, 10));
    }

    static Item MakeGem(string name)
    {
        var gem = Program.Items.FindGem(name)!.Value;
        return ItemCatalog.Create(gem.Type) with { GemVariant = gem.Variant.Index };
    }

    [Fact]
    public void Consecrated_ground_flask_base_crit_joins_attack_increases_only_for_covered_targets()
    {
        var player = CreatePlayer("faith-attack");
        player.Pools = player.Pools with { CriticalStrikeChancePct = 100 };
        var attackStats = new Dictionary<uint, int>
        {
            [Stat.BaseMeleeCriticalStrikeChanceWhileUnarmedPct] = 500,
            [Stat.CriticalStrikeChancePlusPctVsBlindedEnemies] = 100,
        };
        SetupGroundMonsters(player);
        StartConsecratedCritFlask(player, baseCritPermyriad: 200, increasedCritPct: 20, effect: 1.5);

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

    [Fact]
    public void Consecrated_ground_base_crit_alone_applies_without_flask_increased_crit()
    {
        var player = CreatePlayer("base-only");
        player.Pools = player.Pools with { CriticalStrikeChancePct = 100, SpellCriticalStrikeChancePct = 100 };
        var attackStats = new Dictionary<uint, int>
        {
            [Stat.BaseMeleeCriticalStrikeChanceWhileUnarmedPct] = 500,
        };
        SetupGroundMonsters(player);
        StartConsecratedCritFlask(player, baseCritPermyriad: 200, increasedCritPct: 0, effect: 1.0);

        var attack = Game.AttackCriticalChanceVsGround(player, attackStats, release: true);
        Assert.Equal(1400, Game.CriticalChanceOn(player, 7, 1000, null, attack)); // (5% + 2%) * 200% = 14%
        Assert.Equal(1000, Game.CriticalChanceOn(player, 8, 1000, null, attack));

        var spell = Game.SpellCriticalChanceVsGround(player,
            (increase, addedBase) => SpellCriticalStrike.Chance(600, _ => 0, null, 100 + increase, addedBase));
        Assert.Equal(1600, Game.CriticalChanceOn(player, 7, 1200, null, spell)); // (6% + 2%) * 200% = 16%
        Assert.Equal(1200, Game.CriticalChanceOn(player, 8, 1200, null, spell));
    }

    [Fact]
    public void Consecrated_ground_base_crit_applies_to_spells_and_brands_but_not_null_base_or_legacy_overload()
    {
        var player = CreatePlayer("faith-spell");
        player.Pools = player.Pools with { SpellCriticalStrikeChancePct = 100 };
        SetupGroundMonsters(player);
        StartConsecratedCritFlask(player, baseCritPermyriad: 200, increasedCritPct: 50, effect: 1.0);

        // Two-arg SpellCriticalChanceVsGround passes addedBase into SpellCriticalStrike.Chance.
        var spellGround = Game.SpellCriticalChanceVsGround(player,
            (increase, addedBase) => SpellCriticalStrike.Chance(600, _ => 0, null, 100 + increase, addedBase));
        Assert.Equal(2000, Game.CriticalChanceOn(player, 7, 1200, null, spellGround)); // (6% + 2%) * 250% = 20%
        Assert.Equal(1200, Game.CriticalChanceOn(player, 8, 1200, null, spellGround));

        // Legacy 1-arg SpellCriticalChanceVsGround opts out of addedBase (includeBase: false) while keeping increased crit.
        var legacyGround = Game.SpellCriticalChanceVsGround(player,
            increase => SpellCriticalStrike.Chance(600, _ => 0, null, 100 + increase));
        Assert.Equal(1500, Game.CriticalChanceOn(player, 7, 1200, null, legacyGround)); // 6% * 250% = 15%

        // A spell with no intrinsic base critical chance cannot gain added base crit.
        Assert.Equal(0, SpellCriticalStrike.Chance(null, _ => 0, null, 100, 200));

        // Real spell & brand gems flow through SupportedCriticalChanceVsGround and SpellCriticalChanceVsGround.
        using var exemptions = GameEvents.RequirementExemptions.Add("Game",
            p => ReferenceEquals(p, player)
                ? [.. Game.ItemsOf(p).EquipmentSnapshot().Select(e => e.Item.Id)]
                : []);
        using var spellCritSource = GameEvents.PlayerStatSources.Add("Game", (p, s) =>
        {
            if (!ReferenceEquals(p, player)) return s;
            var next = new Dictionary<uint, int>(s)
            {
                [Stat.SpellCriticalStrikeChancePlusPct] = s.GetValueOrDefault(Stat.SpellCriticalStrikeChancePlusPct) + 100,
            };
            return next;
        });
        var wand = ItemCatalog.Create(Program.Items.Find("Driftwood Wand")!) with
        {
            Sockets = [new(SocketColour.Blue, MakeGem("Fireball")), new(SocketColour.Blue, MakeGem("Storm Brand"))],
        };
        Game.ItemsOf(player).Add(PlayerInventories.Weapon1, 0, 0, wand);
        player.Pools = Game.PoolsFor(player, 90);
        long poolSpellCrit = player.Pools.SpellCriticalStrikeChancePct;
        Assert.Equal(100, poolSpellCrit);
        var skills = Game.GemSkillEffects(player).ToArray();
        var fireball = skills.Single(s => s.Name == "Fireball");
        var stormBrand = skills.Single(s => s.Name == "Storm Brand");

        int fireballBase = Game.SkillsFor(player).SpellCritChance(fireball.Effect, fireball.Level)!.Value;
        int fireballPlain = Game.SupportedCriticalChance(player, fireball.Id);
        var fireballGround = Game.SupportedCriticalChanceVsGround(player, fireball.Id, release: false);
        Assert.Equal((int)((fireballBase + 200L) * (100 + poolSpellCrit + 50) / 100),
            Game.CriticalChanceOn(player, 7, fireballPlain, null, fireballGround));
        Assert.Equal(fireballPlain, Game.CriticalChanceOn(player, 8, fireballPlain, null, fireballGround));

        int brandBase = Game.SkillsFor(player).SpellCritChance(stormBrand.Effect, stormBrand.Level)!.Value;
        int BrandChance(long increase, int addedBase) =>
            Game.SupportedCriticalChanceFor(player, stormBrand.Id, release: false, increase, weaponCritical: null, extraBaseCrit: addedBase);
        var brandGround = Game.SpellCriticalChanceVsGround(player, BrandChance);
        Assert.Equal((int)((brandBase + 200L) * (100 + poolSpellCrit + 50) / 100),
            Game.CriticalChanceOn(player, 7, BrandChance(0, 0), null, brandGround));
        Assert.Equal(BrandChance(0, 0), Game.CriticalChanceOn(player, 8, BrandChance(0, 0), null, brandGround));
    }
}

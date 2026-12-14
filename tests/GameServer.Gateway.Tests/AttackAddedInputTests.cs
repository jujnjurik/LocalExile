using GameServer.Core.Accounts;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Gateway.Tests;

public sealed class AttackAddedInputTests : IDisposable
{
    readonly string save = Path.Combine(Path.GetTempPath(), $"attack-added-{Guid.NewGuid():N}.db");
    readonly IGameLogic? previous = Program.GameLogicOrNull;
    readonly GameServer.Modding.IModuleLifetime? previousLifetime = Game.CombatLifetime;
    readonly ModuleLifetime lifetime = new("Game");
    readonly Player player;
    readonly Dictionary<uint, int> overrides = new();
    readonly IDisposable exemptionSubscription;
    readonly IDisposable statSubscription;

    public AttackAddedInputTests()
    {
        Saves.Open(save);
        Game.CombatLifetime = lifetime;
        Program.SetGameLogic(new GameServer.Modules.Game.GameLogic());
        string name = "AttackAdded" + Guid.NewGuid().ToString("N");
        player = new Player(new(1, name, 1000, 1000, 100, 100, null, []), 1, 1)
        {
            Connection = { LockstepClient = false },
            Character = { Name = name, Experience = CharacterStats.ExperienceFor(100) },
            PlayerLife = 1000,
            PlayerMana = 1000,
            Instance = new(),
            Pools = new(100, 1000, 1000, int.MaxValue, 0, Strength: 1000, Dexterity: 1000, Intelligence: 1000),
            LeagueModule = new(new League("test", "Standard", false, false), new HashSet<string>(["Game"]))
        };
        player.Clock.Stop();
        player.Walk.Teleport(100, 100, 0);
        exemptionSubscription = GameEvents.RequirementExemptions.Add("Game",
            p => ReferenceEquals(p, player)
                ? [.. Game.ItemsOf(p).EquipmentSnapshot().Where(e => true).Select(e => e.Item.Id)]
                : []);
        statSubscription = GameEvents.PlayerStatSources.Add("Game", (p, s) =>
        {
            if (!ReferenceEquals(p, player) || overrides.Count == 0) return s;
            var merged = new Dictionary<uint, int>(s);
            foreach (var (k, v) in overrides) merged[k] = v;
            return merged;
        });
        Set(Stat.GainNoInherentBonusFromStrength, 1);
    }

    public void Dispose()
    {
        statSubscription.Dispose();
        exemptionSubscription.Dispose();
        player.Closed = true;
        var cleanupErrors = new List<Exception>();
        lifetime.Stop(cleanupErrors.Add);
        Game.CombatLifetime = previousLifetime;
        Program.SetGameLogic(previous!);
        PlayerInventories.Forget(player.Character.Name!);
        TestEnvironment.ReleaseSaves(save);
        Assert.Empty(cleanupErrors);
    }

    void Set(uint key, int value) => overrides[key] = value;
    static Item Make(string name) => ItemCatalog.Create(Program.Items.Find(name)!);

    [Fact]
    public void Righteous_Providence_increases_attack_and_spell_critical_chance_from_the_lower_attribute()
    {
        player.Character.ClassRow = Program.Skills.RowOfClass(1); // Marauder starts with more Strength than Intelligence.
        var items = Game.ItemsOf(player);
        items.Add(PlayerInventories.Weapon1, 0, 0, Make("Driftwood Wand"));

        Item Ring(string modifier) => Make("Coral Ring") with
        {
            ItemLevel = 86,
            Rarity = ItemRarity.Magic,
            Mods = [new(ModSection.Explicit, Program.Items.Mods.ById(modifier)!.Hash, [50])],
        };

        CharacterStats.Pools CheckCriticalChance()
        {
            Set(Stat.IncreaseCritChanceByLowestOfStrOrInt, 0);
            var ordinary = Game.PoolsFor(player, 100);
            player.Pools = ordinary;
            int ordinaryRaw = Game.CharacterPlayerStats(player).GetValueOrDefault(Stat.CriticalStrikeChancePlusPct);
            int lower = Math.Min(ordinary.Strength, ordinary.Intelligence);
            Assert.True(lower > 0);
            foreach (int perPoint in new[] { 1, 2 })
            {
                Set(Stat.IncreaseCritChanceByLowestOfStrOrInt, perPoint);
                player.Pools = Game.PoolsFor(player, 100);
                int increase = perPoint * lower;
                Assert.Equal(ordinary.CriticalStrikeChancePct + increase, player.Pools.CriticalStrikeChancePct);
                Assert.Equal(ordinary.SpellCriticalStrikeChancePct + increase, player.Pools.SpellCriticalStrikeChancePct);
                Assert.True(player.Pools.AttackCriticalStrikeChance > ordinary.AttackCriticalStrikeChance);
                Assert.True(player.Pools.SpellCriticalStrikeChance > ordinary.SpellCriticalStrikeChance);
                Assert.Equal(ordinaryRaw + increase,
                    Game.CharacterPlayerStats(player).GetValueOrDefault(Stat.CriticalStrikeChancePlusPct));
            }
            return ordinary;
        }

        var baseline = CheckCriticalChance();
        var strengthRing = items.Add(PlayerInventories.Ring2, 0, 0, Ring("Strength8"))!;
        var higherStrength = CheckCriticalChance();
        Assert.Equal(baseline.Intelligence, higherStrength.Intelligence);
        Assert.True(higherStrength.Strength > baseline.Strength);
        items.Remove(PlayerInventories.Ring2, strengthRing.Id);
        items.Add(PlayerInventories.Ring1, 0, 0, Ring("Intelligence8"));
        var withIntelligence = CheckCriticalChance();
        items.Add(PlayerInventories.Ring2, 0, 0, Ring("Strength8"));
        var withStrength = CheckCriticalChance();
        Assert.True(baseline.Intelligence < baseline.Strength);
        Assert.True(withIntelligence.Strength < withIntelligence.Intelligence);
        Assert.True(withStrength.Intelligence < withStrength.Strength);
    }
}

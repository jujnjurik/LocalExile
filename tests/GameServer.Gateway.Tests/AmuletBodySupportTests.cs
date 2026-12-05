using GameServer.Core.Accounts;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Gateway.Tests;

// "Socketed Support Gems in the amulet also Support Skills from your Body Armour"
// (support_gems_socketed_in_amulet_also_support_body_skills): every support gem in the amulet, linked or not, supports the
// gems in the body armour; the same gems in an amulet without the mod do not, and the main hand is not affected.
public sealed class AmuletBodySupportTests
{
    static Player PlayerOf(string name) => new(new(1, name, 1000, 1000, 100, 100, null, []), 1, 1)
    {
        Character = { Name = name, Experience = CharacterStats.ExperienceFor(100) },
        PlayerLife = 2000,
        PlayerMana = 1000,
        Instance = new(),
        Pools = new(100, 2000, 1000, int.MaxValue, 0, Strength: 1000, Dexterity: 1000, Intelligence: 1000),
        LeagueModule = new(new League("test", "Standard", false, false), new HashSet<string>(["Game"]))
    };

    static Item Gem(string name)
    {
        var type = Program.Items.FindGem(name)!.Value;
        return ItemCatalog.Create(type.Type) with
        {
            GemVariant = type.Variant.Index,
            GemExperience = Program.Items.Gem(type.Type)!.ExperienceFor(20),
        };
    }

    [Fact]
    public void Amulet_supports_reach_body_armour_skills_unlinked_and_nothing_else()
    {
        string path = Path.Combine(Path.GetTempPath(), $"amulet-body-{Guid.NewGuid():N}.db");
        var previous = Program.GameLogicOrNull;
        Saves.Open(path); Program.SetGameLogic(new GameServer.Modules.Game.GameLogic());
        var player = PlayerOf("AmuletBodyAcceptance");
        TestRequirements.Waive(player);
        try
        {
            var items = Game.ItemsOf(player);
            var body = ItemCatalog.Create(Program.Items.Find("Metadata/Items/Armours/BodyArmours/BodyStr1")!);
            items.Add(PlayerInventories.BodyArmour, 0, 0, body with
            {
                Sockets = [new(SocketColour.White, Gem("Cleave"))], Links = [1],
            });
            ushort cleave = Game.GemSkillEffects(player).Single().Id;
            ItemSocket[] sockets = [new(SocketColour.White, Gem("Increased Area of Effect")),
                new(SocketColour.White, Gem("Melee Physical Damage"))];
            string[] Supports() => [.. Game.SupportedSkillAt(player, cleave, null).Supports.Select(s => s.Effect.Id).Order()];

            var vow = Assert.IsType<Item>(Game.Uniques.Create("Uul-Netol's Vow", new Random(5)));
            var amulet = items.Add(PlayerInventories.Amulet, 0, 0, vow with { Sockets = sockets, Links = [1, 1] });
            Assert.Equal(["SupportIncreasedAreaOfEffect", "SupportMeleePhysicalDamage"], Supports());
            using var quality = GameEvents.PlayerStatSources.Add("Game", (owner, stats) =>
            {
                if (ReferenceEquals(owner, player)) stats[ServerStatIds.SupportGemQuality] = 10;
                return stats;
            });
            Game.MarkPlayerStats(player, PlayerStatStep.Sources);
            Assert.All(Game.SupportedSkillAt(player, cleave, null).Supports, support => Assert.Equal(10, support.Gem.Quality));

            // The same base and gems without the mod support nothing.
            items.Remove(PlayerInventories.Amulet, amulet.Id);
            items.Add(PlayerInventories.Amulet, 0, 0, ItemCatalog.Create(Program.Items.ByHash(vow.TypeHash)!) with
            {
                Sockets = sockets, Links = [1, 1],
            });
            Assert.Empty(Supports());
        }
        finally
        {
            PlayerInventories.Forget(player.Character.Name!); Program.SetGameLogic(previous!); TestEnvironment.ReleaseSaves(path);
        }
    }

    [Fact]
    public void Amulet_support_companions_resolve_to_the_amulets_real_socket()
    {
        string path = Path.Combine(Path.GetTempPath(), $"amulet-companion-{Guid.NewGuid():N}.db");
        var previous = Program.GameLogicOrNull;
        Saves.Open(path); Program.SetGameLogic(new GameServer.Modules.Game.GameLogic());
        var player = PlayerOf($"AmuletCompanion{Guid.NewGuid():N}");
        TestRequirements.Waive(player);
        try
        {
            var items = Game.ItemsOf(player);
            var body = ItemCatalog.Create(Program.Items.Find("Metadata/Items/Armours/BodyArmours/BodyStr1")!);
            items.Add(PlayerInventories.BodyArmour, 0, 0, body with
            {
                Sockets = [new(SocketColour.White, Gem("Cleave"))], Links = [1],
            });
            var vow = Assert.IsType<Item>(Game.Uniques.Create("Uul-Netol's Vow", new Random(5)));
            var amulet = items.Add(PlayerInventories.Amulet, 0, 0, vow with
            {
                Sockets = [new(SocketColour.White, null), new(SocketColour.White, Gem("Prismatic Burst Support"))], Links = [1, 1],
            });
            ushort cleave = Game.GemSkillEffects(player).Single(source => source.Name == "Cleave").Id;
            var skill = Game.SupportedSkillAt(player, cleave, null);
            var support = Assert.Single(skill.Supports);
            var source = Assert.IsType<Game.PlayerSkillSource>(Game.SupportCompanionSourceLocked(
                player, skill, support, "PrismaticBurst", "HungryLoopSupportedByPrismaticBurst"));
            Assert.Equal(amulet.Id, source.Identity.Host);
            Assert.Equal(1, source.Identity.Socket);
        }
        finally
        {
            PlayerInventories.Forget(player.Character.Name!); Program.SetGameLogic(previous!); TestEnvironment.ReleaseSaves(path);
        }
    }
}

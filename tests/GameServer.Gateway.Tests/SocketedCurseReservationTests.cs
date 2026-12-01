using GameServer.Core.Accounts;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Gateway.Tests;

public sealed class SocketedCurseReservationTests
{
    [Theory]
    [InlineData(-30, 30)]
    [InlineData(-50, 50)]
    [InlineData(-80, 80)]
    public void Socketed_curse_uses_the_rolled_efficiency_from_its_own_host(int roll, int efficiency)
    {
        string path = Path.Combine(Path.GetTempPath(), $"curse-reservation-{Guid.NewGuid():N}.db");
        var previous = Program.GameLogicOrNull;
        Saves.Open(path);
        Program.SetGameLogic(new GameServer.Modules.Game.GameLogic());
        var player = new Player(new(1, "curse reservation", 100, 100, 10, 10, null, []), 1, 1)
        {
            Character = { Name = $"Curse{Guid.NewGuid():N}", Experience = CharacterStats.ExperienceFor(90) },
            PlayerLife = 1000,
            Instance = new(),
            Pools = new(90, 1000, 1000, 0, 0, Strength: 1000, Dexterity: 1000, Intelligence: 1000),
            LeagueModule = new(new League("test", "Standard", false, false), new HashSet<string>(["Game"])),
        };
        try
        {
            var catalog = Program.Items;
            Item Gem(string name)
            {
                var gem = catalog.FindGem(name)!.Value;
                return ItemCatalog.Create(gem.Type) with { GemVariant = gem.Variant.Index };
            }
            ItemMod Mod(string id, int value) => new(ModSection.Explicit, catalog.Mods.ById(id)!.Hash, [value]);
            var helm = ItemCatalog.Create(catalog.Find("Metadata/Items/Armours/Helmets/HelmetDexInt11")!) with
            {
                Mods = [Mod("SocketedGemsSupportedByBlasphemyUnique__1", 22),
                    Mod("ReducedReservationForSocketedCurseGemsUnique__1", roll)],
                Sockets = [new(SocketColour.White, Gem("Flammability"))],
            };
            var weapon = ItemCatalog.Create(catalog.Find("Metadata/Items/Weapons/OneHandWeapons/OneHandSwords/OneHandSword1")!) with
            {
                Sockets = [new(SocketColour.White, Gem("Frostbite")), new(SocketColour.White, Gem("Blasphemy"))],
                Links = [2],
            };
            var items = Game.ItemsOf(player);
            items.Add(PlayerInventories.Helmet, 0, 0, helm);
            items.Add(PlayerInventories.Weapon1, 0, 0, weapon);
            var skills = Game.GemSkillEffects(player).ToArray();
            Assert.Equal(efficiency, Game.ReservationContext(player, skills.Single(s => s.Name == "Flammability").Id).Efficiency);
            Assert.Equal(0, Game.ReservationContext(player, skills.Single(s => s.Name == "Frostbite").Id).Efficiency);
        }
        finally
        {
            PlayerInventories.Forget(player.Character.Name!);
            Program.SetGameLogic(previous!);
            TestEnvironment.ReleaseSaves(path);
        }
    }
}

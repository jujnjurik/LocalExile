using GameServer.Core.Protocol.Instance;

namespace GameServer.Gateway.Tests;

public sealed class SupportGemQualitySourceTests
{
    [Fact]
    public void Server_support_quality_changes_linked_gem_but_not_active_quality()
    {
        using var f = new AnimatedAdmissionTests.Fixture();
        var player = f.Player;
        var items = Game.ItemsOf(player);
        foreach (var existing in items.Items(PlayerInventories.Weapon1).ToArray())
            items.Remove(PlayerInventories.Weapon1, existing.Id);

        Item Gem(string name)
        {
            var type = Program.Items.FindGem(name)!.Value;
            return ItemCatalog.Create(type.Type) with
            {
                GemVariant = type.Variant.Index,
                GemExperience = Program.Items.Gem(type.Type)!.ExperienceFor(20),
                Quality = 0,
            };
        }
        var active = Gem("Cleave");
        var support = Gem("Melee Physical Damage Support");
        var sword = ItemCatalog.Create(Program.Items.Find("Metadata/Items/Weapons/OneHandWeapons/OneHandSwords/OneHandSword1")!);
        items.Add(PlayerInventories.Weapon1, 0, 0, sword with
        {
            Sockets = [new(SocketColour.White, active), new(SocketColour.White, support)],
            Links = [2],
        });
        int bonus = 0;
        using var hook = GameEvents.PlayerStatSources.Add("Game", (owner, values) =>
        {
            if (ReferenceEquals(owner, player)) values[ServerStatIds.SupportGemQuality] = bonus;
            return values;
        });
        ushort id = Game.GemSkillEffects(player).Single(s => s.Name == "Cleave").Id;
        var before = Game.SupportedSkillAt(player, id, null);
        int originalQuality = Assert.Single(before.Supports).Gem.Quality;
        bonus = 10;
        Game.MarkPlayerStats(player, PlayerStatStep.Sources);
        var after = Game.SupportedSkillAt(player, id, null);
        Assert.Equal(originalQuality + 10, Assert.Single(after.Supports).Gem.Quality);
        Assert.Equal(before.Quality, after.Quality);
        bonus = 0;
        Game.MarkPlayerStats(player, PlayerStatStep.Sources);
        Assert.Equal(originalQuality, Assert.Single(Game.SupportedSkillAt(player, id, null).Supports).Gem.Quality);
    }
}

using GameServer.Core.Protocol.Instance;

namespace GameServer.Gateway.Tests;

public class HereticsVeilReservationTests
{
    // "Socketed curse gems have N% reduced reservation" is carried by a pseudo-support whose per-level stat is fixed
    // (30 at level 1, 80 at level 2); the item's rolled display value must drive the efficiency instead.
    [Theory]
    [InlineData("ReducedReservationForSocketedCurseGemsUnique__1", -30, 30)]
    [InlineData("ReducedReservationForSocketedCurseGemsUnique__1", -50, 50)]
    [InlineData("ReducedReservationForSocketedCurseGemsUnique__2", -80, 80)]
    public void The_support_takes_its_efficiency_from_the_items_roll(string modId, int roll, int efficiency)
    {
        var items = Program.Items;
        var mods = items.Mods;
        var mod = Assert.IsType<ModCatalog.Mod>(mods.ById(modId));
        var helmet = items.Find("Metadata/Items/Armours/Helmets/HelmetDexInt11")!;
        var item = ItemCatalog.Create(helmet) with { Mods = [new(ModSection.Explicit, mod.Hash, [roll])] };

        var candidate = Assert.Single(new GemSupports("data").ItemCandidates(item, mods),
            c => c.StatOverrides is not null);
        Assert.Equal(efficiency, candidate.StatOverrides![Stat.CurseAuraSkillsReservationEfficiencyPlusPct]);
    }
}

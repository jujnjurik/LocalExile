using GameServer.Core.Protocol.Instance;

namespace GameServer.Gateway.Tests;

public sealed class LifeToManaJewelTests
{
    [Theory]
    [InlineData(1, 0, 7, 14)]
    [InlineData(2, 0, 7, 14)]
    [InlineData(300, 0, 7, 14)]
    [InlineData(0, 100, 7, 7)]
    [InlineData(0, 150, 7, 10)]
    [InlineData(0, 300, -7, -21)]
    [InlineData(2, 300, 7, 21)]
    public void OnlyTheSeparateOverrideChangesTheStockPercentage(int flag, int percent, int life, int mana)
    {
        var items = Program.Items;
        var jewel = Assert.IsType<Item>(new UniqueCatalog(items).Create("Healthy Mind", new Random(11)));
        var stock = items.Mods.ById("LifePassivesBecomeManaPassivesInRadiusUniqueJewel54")!;
        var roll = jewel.Mods.Single(mod => mod.Hash == stock.Hash);
        var bonus = stock.Stats[0] with { Id = ServerStatIds.RadiusLifeToManaPercentOverride };
        var replacement = stock with { Row = -1, Id = "TestRadiusLifeToManaOverride", Hash = 60199, Stats = [bonus, .. stock.Stats.Skip(1)] };
        using var registration = items.Mods.Register("Game", replacement);
        List<ItemMod> mods = [.. jewel.Mods.Where(mod => mod.Hash != stock.Hash)];
        if (flag == 2) mods.AddRange([roll, roll]);
        else if (flag != 0) mods.Add(roll with { Values = [flag, .. roll.Values.Skip(1)] });
        if (percent != 0)
            mods.Add(roll with { Hash = replacement.Hash, Values = [percent, .. roll.Values.Skip(1)] });
        var conversion = Assert.IsType<RadiusJewelCatalogue.Conversion>(RadiusJewelCatalogue.ReadConversion(jewel with { Mods = mods }, items.Mods));
        Assert.Equal(RadiusJewelCatalogue.ReadConversion(jewel, items.Mods)!.Radius, conversion.Radius);
        var moved = RadiusJewelCatalogue.Convert([(Stat.MaximumLifePlusPct, life)], conversion);
        Assert.Equal(mana, moved.Single(stat => stat.Key == Stat.MaximumManaPlusPct).Value);
        Assert.DoesNotContain(moved, stat => stat.Key == Stat.MaximumLifePlusPct);
    }
}

namespace GameServer.Gateway.Tests;

/// <summary>The "doubled" life -> mana radius flag: the retail value 1 keeps 200%; a larger value is the percentage.</summary>
public sealed class LifeToManaJewelTests
{
    static int Mana(int rolled, int life)
    {
        var moved = RadiusJewelCatalogue.Convert([(Stat.MaximumLifePlusPct, life)],
            new([RadiusJewelCatalogue.LifeToManaMove(rolled)], null, 1500));
        return moved.Single(s => s.Key == Stat.MaximumManaPlusPct).Value;
    }

    [Theory]
    [InlineData(1, 7, 14)]
    [InlineData(100, 7, 7)]
    [InlineData(150, 7, 10)]
    [InlineData(300, 7, 21)]
    [InlineData(300, -7, -21)]
    public void AppliesAtThePercentage(int rolled, int life, int mana) => Assert.Equal(mana, Mana(rolled, life));

    [Fact]
    public void LifeIsNotLeftBehind() =>
        Assert.DoesNotContain(RadiusJewelCatalogue.Convert([(Stat.MaximumLifePlusPct, 5)],
            new([RadiusJewelCatalogue.LifeToManaMove(200)], null, 1500)), s => s.Key == Stat.MaximumLifePlusPct);
}

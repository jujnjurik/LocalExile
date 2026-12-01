namespace GameServer.Gateway.Tests;

public class FacebreakerTests
{
    static int Get(uint id) => id == Stat.UniqueFacebreakerUnarmedMeleePhysicalDamagePlusPctFinal ? 900 : 0;

    [Fact]
    public void Unarmed_melee_physical_more_applies_only_to_attacks_without_a_weapon()
    {
        Assert.Equal(900, WeaponTypeDamage.Of(SkillCatalog.Unarmed.Witch, Get).UnarmedMeleePhysicalMorePct);
        var sword = SkillCatalog.Unarmed.Witch with { ItemClass = "One Hand Sword" };
        Assert.Equal(0, WeaponTypeDamage.Of(sword, Get).UnarmedMeleePhysicalMorePct);
        var bare = SkillCatalog.Unarmed.Witch with { Melee = false };
        Assert.Equal(0, WeaponTypeDamage.Of(bare, Get).UnarmedMeleePhysicalMorePct);
    }
}

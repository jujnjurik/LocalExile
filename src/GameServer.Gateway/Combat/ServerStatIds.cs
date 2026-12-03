/// <summary>Stats of the server's own (no client id), created by name on first use. A mod that wants a number the retail
/// game fixes in code grants it through <c>GameEvents.PlayerStatSources</c>; the consumers read it here.</summary>
public static class ServerStatIds
{
    /// <summary>The Action Speed reduction, in percent, of the chill a player's gear puts on the enemy that hits them
    /// (chill_enemy_when_hit_duration_ms). 0 or absent keeps the retail 30%.</summary>
    public static uint ChillEnemyWhenHitMagnitude => Id(ref _chillWhenHit, "chill_enemy_when_hit_magnitude_%");

    /// <summary>The most increased Area of Effect, in percent, that area_of_effect_+%_per_enemy_killed_recently gives (retail
    /// text: up to 50%). 0 or absent keeps 50.</summary>
    public static uint AreaPerKillCap => Id(ref _areaCap, "area_of_effect_per_enemy_killed_recently_cap_%");

    sealed record Named(StatCatalog Catalog, uint Id);
    static Named? _chillWhenHit, _areaCap;

    static uint Id(ref Named? cache, string name)
    {
        var catalog = Program.Stats;
        var held = cache;
        if (held is null || !ReferenceEquals(held.Catalog, catalog)) cache = held = new(catalog, catalog.Id(name));
        return held.Id;
    }
}

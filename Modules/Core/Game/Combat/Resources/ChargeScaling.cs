using GameServer.Core;

/// <summary>
/// Per-charge stats of passives and items beyond <see cref="ChargeEffects.PerCharge"/>, each into the stat the server
/// already calculates with (stat descriptions for the wording; the targets are the plain stats of the same wording):
/// the "reduced Extra Damage from Critical Strikes per Endurance Charge" implicit;
/// Assassin's Deathmarked "per maximum Power Charge" Mark effect and instant leech. The "while at maximum … Charges"
/// item stats are StatConditions' (ItemConditionFlags), not here.
/// </summary>
public static class ChargeScaling
{
    static ChargeEffects.Rule E(uint stat, params uint[] targets) => new(stat, ChargeType.Endurance, targets);
    static ChargeEffects.Rule F(uint stat, params uint[] targets) => new(stat, ChargeType.Frenzy, targets);
    static ChargeEffects.Rule P(uint stat, params uint[] targets) => new(stat, ChargeType.Power, targets);

    static readonly ChargeEffects.Rule[] BuiltIn =
    [
        E(Stat.SelfCriticalStrikeMultiplierMinusPctPerEnduranceCharge, Stat.BaseSelfCriticalStrikeMultiplierMinusPct),
        new(Stat.MarkSkillsCurseEffectPlusPctPerMaximumPowerCharge, ChargeType.Power, [Stat.MarkSkillsCurseEffectPlusPct], PerMaximum: true),
        new(Stat.LeechPctIsInstantPerMaximumPowerCharge, ChargeType.Power, [Stat.LeechPctIsInstant], PerMaximum: true),
    ];

    static (long Revision, IReadOnlyList<ChargeEffects.Rule> Rules, HashSet<uint> Stats) _cache = (-1, BuiltIn, [.. BuiltIn.Select(r => r.Stat)]);

    static (long Revision, IReadOnlyList<ChargeEffects.Rule> Rules, HashSet<uint> Stats) Current()
    {
        var cache = _cache;
        long revision = GameEvents.ChargeRules.Revision;
        if (cache.Revision == revision) return cache;
        var rules = (IReadOnlyList<ChargeEffects.Rule>)[.. BuiltIn, .. GameEvents.ChargeRules.All.SelectMany(provide => provide())];
        return _cache = (revision, rules, [.. rules.Select(r => r.Stat)]);
    }

    /// <summary>The built-in rules and those modules add through <see cref="GameEvents.ChargeRules"/>.</summary>
    public static IReadOnlyList<ChargeEffects.Rule> Rules => Current().Rules;

    public static HashSet<uint> RuleStats => Current().Stats;

    /// <summary>"Count as having maximum number of … Charges" (Ralakesh's Impatience): the per-charge effects and the
    /// counts shown use the maximum.</summary>
    public static bool CountsAsMaximum(ChargeType type, Func<uint, int> get) =>
        get(CountAsMaximumStat(type)) != 0 || get(AllCountAsMaximum) != 0;

    /// <summary>The two stats <see cref="CountsAsMaximum"/> reads, for a caller on the stat-snapshot path that checks them
    /// with its own lookup instead of making a delegate per type.</summary>
    public static uint CountAsMaximumStat(ChargeType type) => CountAsMaximumStats[(int)type];
    public const uint AllCountAsMaximum = Stat.CountAsHavingMaxEnduranceFrenzyPowerCharges;

    // Built once: the condition flags ask on every item-stat lookup (performance.md, "Hot paths").
    static readonly uint[] CountAsMaximumStats = [.. Enum.GetValues<ChargeType>()
        .OrderBy(t => (int)t).Select(t => Stat.Of($"count_as_having_max_{Charges.Name(t)}_charges"))];
}

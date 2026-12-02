/// <summary>Recipient elapsed time. Resource rates, periodic triggers, projectile flight and cooldowns are separate.</summary>
public static class RecipientEffectTime
{
    /// <summary>Debuff categories (ailments, curses, Madness, Corrupted Blood, Decay): they run on <c>debuff_time_passed_+%</c>.</summary>
    public static bool IsDebuffCategory(int category) => category is 2 or 5 or 11 or 14;

    /// <summary>How fast time passes for an effect on its recipient (1 = normal; 1.5 = it expires 50% faster; floor .25).
    /// <c>buff_time_passed_+%</c> ("Buffs on you expire N% faster/slower") is for buff categories only: a debuff uses
    /// <c>debuff_time_passed_+%</c>, so an item that slows the player's buffs does not also lengthen their ailments.</summary>
    public static double Rate(int category, Func<uint, int> get, bool temporalChains = false) =>
        Rate(category, get, temporalChains, additionalPercent: 0);

    internal static double Rate(int category, Func<uint, int> get, bool temporalChains, int additionalPercent)
    {
        bool debuff = IsDebuffCategory(category);
        long value = (long)(debuff ? get(Stat.DebuffTimePassedPlusPct) : get(Stat.BuffTimePassedPlusPct)) + additionalPercent;
        if (!temporalChains) value += get(Stat.BuffTimePassedPlusPctOtherThanTemporalChains);
        if (category is 1 or 7 or 13 or 16) value += get(Stat.BuffTimePassedPlusPctOnlyBuffCategory);
        return Math.Max(.25, 1 + value / 100d);
    }

    /// <summary>A player buff's duration in seconds under the recipient's <c>buff_time_passed_+%</c> (generic buff category).</summary>
    public static double BuffSeconds(double seconds, Func<uint, int> get) => seconds / Rate(1, get);

    // Settle at the OLD slope first; an expired effect cannot be resurrected by a slower new slope.
    public static double RetimedDeadline(double deadline, double now, double previousRate, double rate) =>
        deadline <= now ? deadline : now + (deadline - now) * previousRate / Math.Max(.25, rate);
}

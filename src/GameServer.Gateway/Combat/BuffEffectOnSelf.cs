/// <summary>The player's <c>buff_effect_on_self_+%</c> ("N% increased Effect of Buffs on you"): one increase, added to the
/// buff's other increased-effect terms, that scales the magnitude a buff applies to the player.
/// Scaled: a buff's numeric values (a skill's self buff such as Phase Run and Blood Rage, Onslaught, Arcane Surge, a warcry's
/// movement speed, Innervation, Momentum, a utility flask's effect, Berserk, guard skills, Elusive, a warcry's buff on its
/// recipient, Adrenaline, Fortification's damage reduction, Tailwind, Chaotic Might, Combat Rush).
/// Auras and heralds on the player take it through <see cref="AuraEffect"/>, in the effect they have on the player only, never in the
/// effect shared with allies.
/// Not scaled: a harmful effect (ailment, curse, Madness, Corrupted Blood, Decay), a boolean buff (Phasing), a permanent item or
/// passive stat, a charge's per-charge values, and Link buffs (they have their own stat).
/// Its twin for duration is <see cref="RecipientEffectTime"/> (<c>buff_time_passed_+%</c>).</summary>
public static class BuffEffectOnSelf
{
    /// <summary>The increase in percent (negative reduces).</summary>
    public static int Increase(Func<uint, int> get) => get(Stat.BuffEffectOnSelfPlusPct);

    /// <summary>1 + the increase as a multiplier, never below 0.</summary>
    public static double Multiplier(Func<uint, int> get) => Math.Max(0, 1 + Increase(get) / 100d);

    /// <summary>The aura effect the player's own and received auras use on the player: the effect they would share plus the
    /// increase (an ally keeps the caster's effect without it, as a Generosity-supported or shared aura does).</summary>
    public static int AuraEffect(int auraEffectPct, Func<uint, int> get) => ActorScale.Saturate((long)auraEffectPct + Increase(get));

    /// <summary>A buff's whole numeric value at the player's effect (rounded toward zero, as the stats are).</summary>
    public static int Scale(int value, Func<uint, int> get) =>
        value == 0 ? 0 : ActorScale.Saturate((long)Math.Truncate(value * Multiplier(get) + (value > 0 ? 1e-9 : -1e-9)));
}

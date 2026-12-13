using GameServer.Core.World;

public sealed class PlacedSkills
{
    public sealed record DamageProfile(DamagePacket Hit, MonsterIgnites.Settings Ignite,
        MonsterIgnites.Settings Bleed, MonsterPoisons.Settings Poison);
    public sealed record DamageSnapshot(DamageProfile Normal, DamageProfile Blinded,
        IReadOnlyDictionary<uint, int> Caster, bool Spell)
    {
        public SpiderDamageSource? Spider { get; init; }
        public IReadOnlyDictionary<uint, int>? WeaponLocal { get; init; }
    }

    public sealed record Placed(uint Id, ushort Skill, int Effect, (int X, int Y) At, bool Mine,
        double Armed, double Until, DamagePacket Damage, IReadOnlyDictionary<uint, int> Own,
        int Flat, int Percent, bool ReservesLife, int Efficiency)
    {
        public DamageSnapshot? Offense { get; init; }
        public GemSourceLifetimes.SourceLifetime? Source { get; init; }
        public double EffectDurationSeconds { get; init; }
        public double DetonateAt = double.PositiveInfinity;
        public bool SkitterTriggered;
        public bool VaalPayloadUsed;
        public double VaalPreventionSeconds { get; init; }
        public int VaalTemptationPerMinute { get; init; }
        public int TrapRepeatChance { get; init; }
        // Nonzero from the first successful repeat roll until this trap is retired.
        public double TrapRearmAt;
        // True while this trap/mine is currently executing its trigger or detonation; excluded from active counts.
        public bool Triggering;
        public int Chain;
        public double LandAt;
        public bool Landed = true;
        // How near a hostile monster sets a trap off, in cells (the Game module's TrapTriggerRadius).
        public double TriggerRadius = 10;
        public bool EnemiesCanTrigger { get; init; } = true;
    }
    public readonly Dictionary<uint, Placed> All = [];
    public int LastObservedActiveCount = -1;

    /// <summary>Live traps and mines currently active on the field at <paramref name="now"/>, excluding any currently
    /// triggering, re-arming after a trigger repeat, or re-arming after a Skitterbot trigger.</summary>
    public int ActiveTrapMineCount(double now)
    {
        int count = 0;
        foreach (var placed in All.Values)
            if (placed.Until > now && !placed.Triggering
                && (placed.TrapRearmAt == 0 || now >= placed.TrapRearmAt)
                && (!placed.SkitterTriggered || now >= placed.Armed))
                count++;
        return count;
    }
    public sealed record Ground(uint Object, ushort Source, (int X, int Y) At, double Radius,
        double DamagePerSecond, double Until, double Created)
    {
        public volatile bool Cancelled;
    }
    public readonly List<Ground> Grounds = [];
    // Traps and mines that have gone off, until their object is removed (the Game module's RetirePlacedLocked).
    public readonly List<(uint Object, double At)> Leaving = [];
    public double NextSkitter;
    public double NextChain;
    public int Chain;
    public int TriggeredInChain;
    public bool Dirty;
    public bool DetonationPublished;
    public static int Reserved(CharacterStats.Pools pools, IEnumerable<Placed> all, bool life) =>
        AuraCatalog.Required(life ? pools.Life : pools.Mana, life ? pools.LifeReservationEfficiencyPct : pools.ManaReservationEfficiencyPct,
            all.Where(p => p.ReservesLife == life).Select(p => new AuraCatalog.Aura(p.Skill, p.Effect, "", "", 0, 0,
                p.Flat, p.Percent, ReservationEfficiencyPct: p.Efficiency)));
}

public sealed partial class Player
{
    PlacedSkills? placedSkills;
    public PlacedSkills Placed => System.Threading.LazyInitializer.EnsureInitialized(ref placedSkills);
}

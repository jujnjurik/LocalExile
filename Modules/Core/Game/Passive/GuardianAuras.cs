using GameServer.Core.World;

public static partial class Game
{
    internal readonly record struct GuardianGrant(int Speed, int Area, int More, bool Onslaught, int Reduction)
    {
        internal GuardianGrant Merge(GuardianGrant other) => new(Math.Max(Speed, other.Speed),
            Math.Max(Area, other.Area), Math.Max(More, other.More), Onslaught || other.Onslaught,
            Math.Max(Reduction, other.Reduction));

        internal void Apply(Dictionary<uint, int> values, bool minion)
        {
            void Add(uint key, int amount)
            {
                if (amount != 0) values[key] = ActorScale.Saturate((long)values.GetValueOrDefault(key) + amount);
            }
            Add(Stat.AttackSpeedPlusPct, Speed);
            Add(Stat.BaseCastSpeedPlusPct, Speed);
            Add(Stat.BaseMovementVelocityPlusPct, Speed);
            Add(Stat.BaseSkillAreaOfEffectPlusPct, Area);
            Add(PassiveBuffAuras.CrusadeDamage, More);
            Add(Stat.BaseAdditionalPhysicalDamageReductionPct, Reduction);
            // The minion utility combiner applies the strongest Onslaught source once.
            if (minion && Onslaught) values[GuardianMinionOnslaught] = values[Stat.CurrentlyHasOnslaught] = 1;
        }
    }

    static readonly uint GuardianMinionOnslaught = Stat.Of("league_guardian_minion_onslaught");
    sealed class GuardianState { public GuardianGrant Received; }
    static readonly RuleTable<Player, GuardianState> GuardianStates = new();
    static bool GuardianOnslaught(Player player) =>
        GuardianStates.TryGetValue(player, out var state) && state.Received.Onslaught;

    // Owner stats already include the received aura. Replace only its contribution
    // on the proxy copy, even when the owner moved since the last stat rebuild.
    static readonly uint ReceivedGuardianSpeed = Stat.Of("league_received_guardian_speed");

    static int TotemSpeedDelta(Player owner, (int X, int Y) at, IReadOnlyDictionary<uint, int> stats)
    {
        if (!NeedsGuardianTick(owner) && !stats.ContainsKey(ReceivedGuardianSpeed)) return 0;
        var grant = GuardianAt(owner, at, AreaTime(owner));
        int delta = grant.Speed - stats.GetValueOrDefault(ReceivedGuardianSpeed);
        var flags = owner.StatSourcesCache?.Key.Flags;
        if (grant.Onslaught != GuardianOnslaught(owner) && flags?.GetValueOrDefault("source_onslaught") != true
            && flags?.GetValueOrDefault("independent_onslaught") != true && ItemsFor(owner).Onslaught is { } buff)
        {
            int Get(uint key) => stats.GetValueOrDefault(key);
            double effect = Math.Max(0, 1 + (Get(Stat.OnslaughtEffectPlusPct) + BuffEffectOnSelf.Increase(Get)) / 100d);
            int speed = UtilityFlasks.OnslaughtSources(buff, effect).Where(x => x.Stat == Stat.AttackSpeedPlusPct).Sum(x => x.Value);
            delta += grant.Onslaught ? speed : -speed;
        }
        return delta;
    }

    static void SetTotemCrusade(Player owner, (int X, int Y) at, Dictionary<uint, int> caster)
    {
        if (NeedsGuardianTick(owner) || caster.ContainsKey(PassiveBuffAuras.CrusadeDamage))
            caster[PassiveBuffAuras.CrusadeDamage] = GuardianAt(owner, at, AreaTime(owner)).More;
    }

    static bool GuardianSource(IReadOnlyDictionary<uint, int>? stats) => stats is not null &&
        (stats.GetValueOrDefault(PassiveBuffAuras.GuardianSpeed) > 0
        || stats.GetValueOrDefault(PassiveBuffAuras.GuardianMore) > 0
        || stats.GetValueOrDefault(PassiveBuffAuras.GuardianReduction) > 0);

    static bool NeedsGuardianTick(Player player)
    {
        if (GuardianStates.TryGetValue(player, out _) || GuardianSource(player.StatSourcesCache?.Sources)) return true;
        foreach (var peer in player.Instance?.PlayersExcept(player.Id) ?? [])
            if (GuardianSource(peer.StatSourcesCache?.Sources)) return true;
        return false;
    }

    static bool GuardianLive(Player owner, Player viewer) => !owner.Closed && !owner.LeavingArea
        && owner.PlayerLife > 0 && ReferenceEquals(owner.Area, viewer.Area) && !InTown(owner);

    internal static int GuardianAllies(Player source, double now)
    {
        var here = source.Walk.Position(now);
        int Count(Player owner)
        {
            if (!GuardianLive(owner, source)) return 0;
            int count = owner != source && Dist(here, owner.Walk.Position(now)) <= AuraCatalog.BaseRadius ? 1 : 0;
            foreach (var totem in owner.Totems.All)
                if (totem.Alive(now) && Dist(here, totem.At) <= AuraCatalog.BaseRadius) count++;
            foreach (var minion in owner.Minions.All)
                if (minion.Until > now && minion.Monster is { Dead: false, Life: > 0 } body
                    && owner.Area.Monsters.TryGetValue(minion.Id, out var live) && ReferenceEquals(live, body)
                    && Dist(here, body.Walk.Position(now)) <= AuraCatalog.BaseRadius) count++;
            return count;
        }
        int total = Count(source);
        foreach (var peer in source.Instance?.PlayersExcept(source.Id) ?? []) total += Count(peer);
        return total;
    }

    internal static GuardianGrant GuardianAt(Player viewer, (int X, int Y) at, double now,
        IReadOnlyDictionary<uint, int>? self = null)
    {
        GuardianGrant grant = default;
        void Fold(Player source, IReadOnlyDictionary<uint, int>? stats)
        {
            if (stats is null || !GuardianSource(stats) || !GuardianLive(source, viewer)
                || Dist(at, source.Walk.Position(now)) > AuraCatalog.BaseRadius) return;
            int more = stats.GetValueOrDefault(PassiveBuffAuras.GuardianMore);
            int threshold = stats.GetValueOrDefault(PassiveBuffAuras.GuardianThreshold);
            int allies = more > 0 ? GuardianAllies(source, now) : 0;
            int perAura = stats.GetValueOrDefault(PassiveBuffAuras.GuardianReduction);
            int auras = perAura == 0 ? 0 : source.Auras.Values.Count(a => SkillsFor(source).IsAura(a.Effect));
            grant = grant.Merge(new(stats.GetValueOrDefault(PassiveBuffAuras.GuardianSpeed),
                stats.GetValueOrDefault(PassiveBuffAuras.GuardianArea), allies > 0 ? more : 0,
                threshold > 0 && allies >= threshold, perAura * auras));
        }
        Fold(viewer, self ?? viewer.StatSourcesCache?.Sources);
        foreach (var peer in viewer.Instance?.PlayersExcept(viewer.Id) ?? []) Fold(peer, peer.StatSourcesCache?.Sources);
        return grant;
    }

    internal static void StepGuardian(Player player, double now)
    {
        var next = player.PlayerLife == 0 ? default : GuardianAt(player, player.Walk.Position(now), now);
        GuardianStates.TryGetValue(player, out var state);
        if ((state?.Received ?? default) == next) return;
        if (next == default) GuardianStates.Remove(player);
        else GuardianStates.GetOrCreateValue(player).Received = next;
        InvalidatePlayerStatSources(player);
        player.Minions.StatRevision++;
        player.ApplyMovementSpeedAt(now);
    }

    // Received auras carry regeneration, but only the caster gains recovery from their own skills.
    internal static long GuardianRecovery(Player player, int perAura)
    {
        if (perAura == 0) return 0;
        var skills = SkillsFor(player);
        int count = player.Auras.Values.Where(a => a.AffectsSelf && AuraCatalog.CommanderEligible(a, skills))
            .Select(a => AuraCatalog.Family(a.EffectId)).Distinct().Count();
        return (long)perAura * count;
    }

    static Dictionary<uint, int> WithGuardianStats(Player player, Dictionary<uint, int> sources)
    {
        if (player.PlayerLife == 0 || (!GuardianSource(sources) && !NeedsGuardianTick(player))) return sources;
        double now = AreaTime(player);
        var grant = GuardianAt(player, player.Walk.Position(now), now, sources);
        if (grant == default) return sources;
        var merged = new Dictionary<uint, int>(sources);
        grant.Apply(merged, minion: false);
        if (grant.Speed != 0) merged[ReceivedGuardianSpeed] = grant.Speed;
        return merged;
    }
}

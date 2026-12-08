using GameServer.Core.World;

public static partial class Game
{
    // The bow mastery ramp is zero through 35 distance and reaches its full increased chance at 70
    // (Path of Building ModParser.lua, the arrow critical chance DistanceRamp).
    internal sealed record ArrowDistanceCritical(int Maximum, int BlindedIncrease, GroundCritical GroundIncreases,
        Func<long, int, int> Chance)
    {
        public int On(Player player, uint target, double distance)
        {
            long extra = (long)Math.Round(Maximum * Math.Clamp((distance - 35) / 35, 0, 1), MidpointRounding.AwayFromZero);
            bool blinded = Blinded(player, target);
            extra += GroundCriticalOn(player, target, GroundIncreases, blinded) ?? (blinded ? BlindedIncrease : 0);
            int addedBase = GroundIncreases.ConsecratedBase;
            if (addedBase != 0 && !EnemyOnConsecratedGround(player, target)) addedBase = 0;
            return Math.Clamp(Chance(extra, addedBase) + EnemyCriticalBaseBonus(player, target), 0, 10_000);
        }
    }

    internal static ArrowDistanceCritical CaptureArrowDistanceCritical(Player player, int maximum, int blinded, Func<long, int, int> chance) =>
        new(maximum, blinded, GroundCriticalWith(player, (extra, _) => ActorScale.Saturate(extra), blinded, poisoned: 0), chance);

    internal static int ProjectileContactCriticalChance(Player shooter, SpawnedMonster target, uint targetId,
        double distance, bool isArea, bool secondForm, ProjectileOffense shot, IReadOnlyDictionary<uint, int> stats, double at)
    {
        int chance;
        bool usedDistanceSnapshot = false;
        if (secondForm && shot.SecondFormCriticalChance is int second)
            chance = CriticalChanceOn(shooter, targetId, second, shot.SecondFormOptions?.VsBlinded,
                shot.SecondFormOptions?.VsGround, applyTargetStateFactors: false);
        else if (shot.DistanceCritical is { } distanceCritical && distance > 35 && (!isArea || shot.ProjectileAttack == true))
        {
            chance = distanceCritical.On(shooter, targetId, distance);
            usedDistanceSnapshot = true;
        }
        else
            chance = CriticalChanceOn(shooter, targetId, shot.CriticalChance, shot.VsBlindedCriticalChance,
                shot.VsGroundCriticalChance, applyTargetStateFactors: false);

        long extraIncreased = usedDistanceSnapshot ? 0
            : MasteryMechanics.ArrowDistanceCriticalIncrease(distance, stats, shot.SkillStats, shot.Spell, shot.WeaponClass == "Bow");
        return TargetStateCriticalChance(shooter, target, chance, stats, shot.SkillStats, shot.Spell, includeFullLifeIncrease: true,
            at: at, targetId: targetId, melee: false, extraIncreased: extraIncreased);
    }

}

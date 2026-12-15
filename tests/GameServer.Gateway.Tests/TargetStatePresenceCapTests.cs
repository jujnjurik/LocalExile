namespace GameServer.Gateway.Tests;

public sealed class TargetStatePresenceCapTests
{
    [Fact]
    public void Presence_more_damage_caps_default_and_honour_overrides_without_allocating()
    {
        static int EvalPresence(Dictionary<uint, int> stats, int seconds, bool rare = true)
        {
            var snap = default(TargetStateSnapshot) with { Rare = rare, PresenceSeconds = seconds };
            return TargetStateModifiers.Evaluate(in snap, new TargetStateContext(), stats).GeneralMorePct;
        }

        var stock1s = new Dictionary<uint, int>
        {
            [Stat.GladiatorDamageVsRareUniqueEnemiesPlusPctFinalPerSecondInYourPresenceUpTo100Pct] = 1,
        };
        Assert.Equal(99, EvalPresence(stock1s, 99));
        Assert.Equal(100, EvalPresence(stock1s, 120));

        var scaled1s = new Dictionary<uint, int>
        {
            [Stat.GladiatorDamageVsRareUniqueEnemiesPlusPctFinalPerSecondInYourPresenceUpTo100Pct] = 8,
        };
        Assert.Equal(100, EvalPresence(scaled1s, 15));
        scaled1s[TargetStateModifiers.Presence1sMoreDamageCapStat] = 120;
        Assert.Equal(80, EvalPresence(scaled1s, 10));
        Assert.Equal(120, EvalPresence(scaled1s, 15));
        Assert.Equal(120, EvalPresence(scaled1s, 20));
        Assert.Equal(0, EvalPresence(scaled1s, 15, rare: false));

        var presence2s = new Dictionary<uint, int>
        {
            [Stat.GladiatorDamageVsRareUniqueEnemiesPlusPctFinalPer2SecondsInYourPresenceUpTo50Pct] = 1,
        };
        Assert.Equal(50, EvalPresence(presence2s, 160));
        presence2s[TargetStateModifiers.Presence2sMoreDamageCapStat] = 80;
        Assert.Equal(50, EvalPresence(presence2s, 100));
        Assert.Equal(79, EvalPresence(presence2s, 159));
        Assert.Equal(80, EvalPresence(presence2s, 160));
        Assert.Equal(80, EvalPresence(presence2s, 200));
        Assert.Equal(0, EvalPresence(presence2s, 160, rare: false));

        // Warm up, then confirm zero heap allocation during Evaluate with cap overrides active.
        var context = new TargetStateContext();
        var warmSnap = default(TargetStateSnapshot) with { Rare = true, PresenceSeconds = 20 };
        _ = TargetStateModifiers.Evaluate(in warmSnap, context, scaled1s).GeneralMorePct;
        long before = GC.GetAllocatedBytesForCurrentThread();
        int sum = 0;
        for (int i = 0; i < 1000; i++)
            sum += TargetStateModifiers.Evaluate(in warmSnap, context, scaled1s).GeneralMorePct;
        long after = GC.GetAllocatedBytesForCurrentThread();
        Assert.Equal(0, after - before);
        Assert.Equal(120_000, sum);
    }
}

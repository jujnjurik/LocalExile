using GameServer.Core.Accounts;
using GameServer.Modding;

namespace GameServer.Gateway.Tests;

[Collection("Gateway")]
public sealed class R89aHooksTests : IDisposable
{
    readonly IGameLogic? previousLogic = Program.GameLogicOrNull;
    readonly IModuleLifetime? previousLifetime = Game.CombatLifetime;
    readonly ModuleLifetime lifetime = new("Game");
    readonly List<Player> players = [];

    public R89aHooksTests()
    {
        Game.CombatLifetime = lifetime;
        Program.SetGameLogic(new GameServer.Modules.Game.GameLogic());
    }

    Player CreatePlayer(CaptureWire wire)
    {
        string name = $"r89a-{Guid.NewGuid():N}";
        var player = new Player(new(1, name, 300, 300, 100, 100, null, []), 1, 1)
        {
            Instance = new(),
            Character = { Name = name, Experience = CharacterStats.ExperienceFor(90) },
            LeagueModule = new(new GameServer.Core.Accounts.League("test", "Standard", false, false), new HashSet<string>(["Game"])),
            Connection = { Session = new("r89a", wire.Stream, wire.ServerCiphers), Driven = new(), PlayerSent = true, LockstepClient = false },
            PlayerLife = 1000,
        };
        player.Clock.Stop();
        players.Add(player);
        Program.InGame.TryAdd(player, 0);
        return player;
    }

    public void Dispose()
    {
        foreach (var player in players)
        {
            player.Closed = true;
            Program.InGame.TryRemove(player, out _);
            if (player.Character.Name is { Length: > 0 } name)
                PlayerInventories.Forget(name);
        }
        lifetime.Stop(ex => throw ex);
        Game.CombatLifetime = previousLifetime;
        Program.SetGameLogic(previousLogic!);
    }

    [Fact]
    public void Mana_area_and_cost_overrides_preserve_whole_steps_life_and_item_multipliers()
    {
        Assert.Equal(100, Hierophant.AreaFromMana(3, 5000));
        Assert.Equal(102, Hierophant.AreaFromMana(3, 1749, 110));
        Assert.Equal(110, Hierophant.AreaFromMana(3, 1900, 110));
        Dictionary<uint, int> stats = new() { [Stat.SupportVertexManaCostPlusPctFinal] = -50 };
        int Get(uint key) => stats.GetValueOrDefault(key);
        Assert.Equal(50, ManaRecoveryRules.Cost(100, Get));
        stats[PassiveBuffAuras.ManaCostFinal] = -20;
        Assert.Equal(40, ManaRecoveryRules.Cost(100, Get));
        Assert.Equal((24, 24, 40), ManaRecoveryRules.SplitCostToLife(100, Get, null, 1, 40));
        stats[Stat.KeystoneBloodMagic] = 1;
        Assert.Equal(100, ManaRecoveryRules.Cost(100, Get));
    }

    [Fact]
    public void Brand_windows_stack_independently_and_shield_radius_does_not_extend_armour()
    {
        using var wire = new CaptureWire();
        var player = CreatePlayer(wire);
        var gem = new Game.SupportedGem(Game.SkillsFor(player).EffectRow("StormBrand"), 1, 0, [],
            new Dictionary<uint, int> { [Stat.Of("base_sigil_repeat_frequency_ms")] = 900 });
        Dictionary<uint, int> stats = new()
        {
            [Stat.Of("brand_activation_rate_+%_final_during_last_20%_of_active_duration")] = 50
        };
        double Interval(double elapsed) => Game.BrandActivationSeconds(player, gem, stats, elapsed, 0, 0);
        Assert.Equal(0.9, Interval(0.749), 8);
        Assert.Equal(0.6, Interval(0.75), 8);
        stats[PassiveBuffAuras.BrandElapsedPct] = 65;
        stats[PassiveBuffAuras.BrandRateFinal] = 50;
        Assert.Equal(0.9, Interval(0.649), 8);
        Assert.Equal(0.6, Interval(0.65), 8);
        Assert.Equal(0.4, Interval(0.75), 8);

        Assert.Equal((12, 8), Game.RadiantFaithAt(40, 0, 12, 8));
        Assert.Equal((0, 0), Game.RadiantFaithAt(41, 0, 12, 8));
        Assert.Equal((0, 8), Game.RadiantFaithAt(65, 65, 12, 8));
        Assert.Equal((0, 0), Game.RadiantFaithAt(66, 65, 12, 8));
    }
}

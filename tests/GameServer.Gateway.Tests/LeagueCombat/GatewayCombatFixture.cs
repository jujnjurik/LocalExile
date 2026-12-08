using System.Net;
using System.Net.Sockets;
using GameServer.Core.Accounts;
using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

internal sealed class GatewayCombatFixture : IDisposable
{
    readonly string save = Path.Combine(Path.GetTempPath(), $"gateway-combat-{Guid.NewGuid():N}.db");
    readonly IGameLogic? previous = Program.GameLogicOrNull;
    readonly GameServer.Modding.IModuleLifetime? previousLifetime = Game.CombatLifetime;
    readonly ModuleLifetime lifetime = new("Game");
    readonly TcpListener listener = new(IPAddress.Loopback, 0);
    readonly TcpClient writer = new(), reader;
    readonly Task drain;
    readonly IDisposable requirements;
    internal ModuleLifetime Lifetime => lifetime;
    internal readonly Game.ProjectileSession Session;
    internal readonly ConnectionCiphers Ciphers = new(new byte[64], false);
    internal NetworkStream Stream => writer.GetStream();
    internal readonly Player Player = new(new(1, "animate", 1000, 1000, 100, 100, null, []), 1, 1)
    {
        Character = { Name = "Animate" + Guid.NewGuid().ToString("N"), Experience = CharacterStats.ExperienceFor(100) },
        Instance = new(),
        PlayerLife = 10000,
        PlayerMana = 10000,
        Connection = { PlayerSent = true },
        Pools = new(100, 10000, 10000, 2, 0, Strength: 1000, Dexterity: 1000, Intelligence: 1000),
        LeagueModule = new(new League("animate-test", "Standard", false, false), new HashSet<string>(["Game"]))
    };
    internal GatewayCombatFixture(IPlayerUpdateSchedule? projectileSchedule = null)
    {
        Saves.Open(save); Game.CombatLifetime = lifetime;
        Program.SetGameLogic(new GameServer.Modules.Game.GameLogic(lifetime));
        Player.Clock.Start(); Player.Summons.Restored = Player.Golems.Restored = true;
        requirements = TestRequirements.Waive(Player);
        Item Gem(string name)
        {
            var type = Program.Items.FindGem(name)!.Value;
            return ItemCatalog.Create(type.Type) with { GemVariant = type.Variant.Index,
                GemExperience = Program.Items.Gem(type.Type)!.ExperienceFor(20) };
        }
        var host = ItemCatalog.Create(Program.Items.Find("Gnarled Branch")!) with
        {
            Sockets = new[] { "Animate Weapon", "Animate Guardian", "Animate Weapon of Ranged Arms" }
                .Select(n => new ItemSocket(SocketColour.White, Gem(n))).ToArray(), Links = [1, 1, 1]
        };
        Game.ItemsOf(Player).Put(PlayerInventories.Weapon1, new(1, 0, 0, host));
        listener.Start(); var accept = listener.AcceptTcpClientAsync();
        writer.Connect(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
        reader = accept.GetAwaiter().GetResult();
        Player.Connection.Session = new("test", Stream, Ciphers);
        drain = Task.Run(async () => { try { var bytes = new byte[65536]; while (await reader.GetStream().ReadAsync(bytes) > 0) { } }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException) { } });
        // The projectile outbox captures the schedule when the session is created.
        var previousUpdates = Game.AreaUpdateContext.Value;
        if (projectileSchedule is not null) Game.AreaUpdateContext.Value = new(lifetime, projectileSchedule);
        try { Session = new(Player); }
        finally { Game.AreaUpdateContext.Value = previousUpdates; }
    }
    internal ushort[] Equip(params (string Name, int Level)[] gems)
    {
        Item Gem((string Name, int Level) gem)
        {
            var type = Program.Items.FindGem(gem.Name)!.Value;
            return ItemCatalog.Create(type.Type) with { GemVariant = type.Variant.Index,
                GemExperience = Program.Items.Gem(type.Type)!.ExperienceFor(gem.Level) };
        }
        uint id = Game.ItemsOf(Player).Items(PlayerInventories.Weapon1).Single().Id;
        Game.ItemsOf(Player).Change(PlayerInventories.Weapon1, id, item => item with
        { Sockets = gems.Select(g => new ItemSocket(SocketColour.White, Gem(g))).ToArray(),
            Links = [(byte)gems.Length] });
        return Game.GemSkillEffects(Player).Select(g => g.Id).ToArray();
    }
    public void Dispose()
    {
        requirements.Dispose();
        Session.Invalidate(); Session.OutputCompleted.GetAwaiter().GetResult();
        Player.Closed = true; lifetime.Stop(_ => { });
        PlayerInventories.Forget(Player.Character.Name!); Game.CombatLifetime = previousLifetime; Program.SetGameLogic(previous!);
        reader.Dispose(); writer.Dispose(); listener.Stop(); drain.GetAwaiter().GetResult(); TestEnvironment.ReleaseSaves(save);
    }
}

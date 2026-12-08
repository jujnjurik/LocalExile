using GameServer.Core;

namespace GameServer.Gateway.Tests;

static partial class TestEnvironment
{
    static partial void LoadCombatData()
    {
        GameServer.Storage.SqlUpdater.Update(ClientTables.DefaultPath, "client", log: _ => { });
        GameData.Open(Path.Combine(Run, "world.db"));
        ClientTables.LoadAll();
        WorldLoader.Load();
        GameServer.Modules.Game.GameModule.LoadData();
    }
}

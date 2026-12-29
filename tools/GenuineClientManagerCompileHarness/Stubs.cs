using System;

namespace FakePlayer
{
    internal sealed class Configuration
    {
        public string GenuineClientLauncherPath { get; set; } = "";
        public string GenuineClientGameDirectory { get; set; } = "";
        public bool AutoRegister { get; set; } = true;
    }

    internal static class Plugin
    {
        internal static Configuration Config = new();
        internal static string PluginName => "TerrariaBot";
        internal static long Tick;
        internal static void Log(string message) { }
        internal static void LogError(string message, Exception? exception = null) { }
    }

    internal sealed class FInfo
    {
        public string Password { get; set; } = "";
    }
}

namespace Terraria
{
    internal sealed class Vector
    {
        public float X { get; set; }
        public float Y { get; set; }
    }

    internal sealed class Tile
    {
        public ushort type { get; set; }
        public bool active() => true;
    }

    internal sealed class NPC
    {
        public bool active { get; set; }
        public int life { get; set; }
        public int type { get; set; }
        public Vector Center { get; } = new();
    }

    internal sealed class Player
    {
        public bool active { get; set; } = true;
        public bool dead { get; set; }
        public int width { get; set; } = 20;
        public int height { get; set; } = 42;
        public Vector position { get; } = new();
        public Vector Center => new() { X = position.X + width / 2f, Y = position.Y + height / 2f };
    }

    internal static class WorldGen
    {
        public static bool InWorld(int x, int y, int fluff = 0) => x >= 0 && y >= 0 && x < 1000 && y < 1000;
    }

    internal static class Main
    {
        public static Tile?[,] tile = new Tile?[1000, 1000];
        public static bool[] tileSolid = new bool[4096];
        public static bool[] tileSolidTop = new bool[4096];
        public static NPC[] npc = Array.Empty<NPC>();
    }

    internal static class Netplay
    {
        internal static int ListenPort => 7777;
    }
}

namespace TShockAPI
{
    internal sealed class TSPlayer
    {
        public bool Active { get; set; } = true;
        public bool IsLoggedIn { get; set; } = true;
        public string Name { get; set; } = "";
        public Terraria.Player? TPlayer { get; set; }
    }

    internal static class TShock
    {
        internal static TSPlayer?[] Players { get; } = Array.Empty<TSPlayer?>();
        internal static string SavePath => System.IO.Path.GetTempPath();
        internal static ServerConfiguration Config { get; } = new();
        internal static UserAccountManager UserAccounts { get; } = new();
    }

    internal sealed class ServerConfiguration
    {
        public ServerSettings Settings { get; } = new();
    }

    internal sealed class ServerSettings
    {
        public string ServerPassword { get; set; } = "";
    }
}

namespace FakePlayer
{
    internal static class BrainHttp
    {
        internal static TerrariaBot.Contracts.BrainOrderEnvelope CurrentOrder(string name)
            => new(TerrariaBot.Contracts.BrainContract.CurrentVersion, 0, "idle", 0, 0, "", false, 0);
        internal static bool ReportExternalTelemetry(TerrariaBot.Contracts.BrainTelemetryEnvelope telemetry) => true;
    }
}

namespace TShockAPI
{
    internal sealed class UserAccountManager
    {
        public object? GetUserAccountByName(string name) => null;
    }
}

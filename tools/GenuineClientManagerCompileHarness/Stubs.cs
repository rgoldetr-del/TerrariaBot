using System;
using Microsoft.Xna.Framework;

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

    internal static class NeedsDriver
    {
        internal static void MarkNavigationBlocked(string name, int tileX, int tileY) { }
    }

    internal sealed class FInfo
    {
        public string Password { get; set; } = "";
    }
}

namespace Terraria
{
    internal interface ITile
    {
        ushort type { get; }
        byte liquid { get; }
        bool active();
        bool inActive();
        byte liquidType();
        bool halfBrick();
        byte slope();
    }

    internal sealed class Tile : ITile
    {
        public ushort type { get; set; }
        public byte liquid { get; set; }
        public byte LiquidType { get; set; }
        public bool HalfBrick { get; set; }
        public byte Slope { get; set; }
        public bool HasTile { get; set; }
        public bool Inactive { get; set; }
        public bool active() => HasTile;
        public bool inActive() => Inactive;
        public byte liquidType() => LiquidType;
        public bool halfBrick() => HalfBrick;
        public byte slope() => Slope;
    }

    internal sealed class NPC
    {
        public bool active { get; set; }
        public int life { get; set; }
        public int type { get; set; }
        public Vector2 Center { get; } = new(0, 0);
    }

    internal sealed class Player
    {
        public bool active { get; set; } = true;
        public bool dead { get; set; }
        public int width { get; set; } = 20;
        public int height { get; set; } = 42;
        public Vector2 position { get; set; }
        public Vector2 velocity { get; set; }
        public Vector2 Center => new(position.X + width / 2f, position.Y + height / 2f);
    }

    internal static class WorldGen
    {
        public static bool InWorld(int x, int y, int fluff = 0) =>
            x >= fluff && y >= fluff && x < Main.maxTilesX - fluff && y < Main.maxTilesY - fluff;
    }

    internal static class Collision
    {
        public static bool LavaCollision(Vector2 position, int width, int height) => false;
    }

    internal static class Main
    {
        public static int maxTilesX = 1000;
        public static int maxTilesY = 1000;
        public static Tile?[,] tile = new Tile?[1000, 1000];
        public static bool[] tileSolid = new bool[4096];
        public static bool[] tileSolidTop = new bool[4096];
        public static bool[] tileRope = new bool[4096];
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

namespace Microsoft.Xna.Framework
{
    internal readonly struct Point : IEquatable<Point>
    {
        public int X { get; }
        public int Y { get; }
        public Point(int x, int y) { X = x; Y = y; }
        public bool Equals(Point other) => X == other.X && Y == other.Y;
        public override bool Equals(object? obj) => obj is Point other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(X, Y);
        public static bool operator ==(Point left, Point right) => left.Equals(right);
        public static bool operator !=(Point left, Point right) => !left.Equals(right);
        public override string ToString() => $"{{X:{X} Y:{Y}}}";
    }

    internal readonly struct Vector2
    {
        public float X { get; }
        public float Y { get; }
        public Vector2(float x, float y) { X = x; Y = y; }
    }
}

namespace Terraria.ID
{
    internal static class TileID
    {
        internal static class Sets
        {
            internal static class ForAdvancedCollision
            {
                public static bool[] ClosedDoors { get; } = new bool[4096];
            }
        }
    }
}

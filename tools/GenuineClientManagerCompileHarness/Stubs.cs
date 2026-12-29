using System;

namespace FakePlayer
{
    internal sealed class Configuration
    {
        public string GenuineClientLauncherPath { get; set; } = "";
        public string GenuineClientGameDirectory { get; set; } = "";
    }

    internal static class Plugin
    {
        internal static Configuration Config = new();
        internal static string PluginName => "TerrariaBot";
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
    internal static class Netplay
    {
        internal static int ListenPort => 7777;
    }
}

namespace TShockAPI
{
    internal static class TShock
    {
        internal static string SavePath => System.IO.Path.GetTempPath();
        internal static ServerConfiguration Config { get; } = new();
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

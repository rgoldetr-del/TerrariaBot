using TShockAPI;

namespace FakePlayer;

/// Боты, чьё тело (BotClient) запущено, но ещё не вошло на сервер.
internal static class HybridBodies
{
    private static readonly Dictionary<string, DummyPlayer> Waiting = new(StringComparer.OrdinalIgnoreCase);

    internal static IEnumerable<string> Names => Waiting.Keys;

    internal static void Add(DummyPlayer dp) => Waiting[dp.Name] = dp;

    internal static void Update()
    {
        if (Waiting.Count == 0) return;
        foreach (var (name, dp) in Waiting.ToArray())
        {
            var player = TShock.Players.FirstOrDefault(p => p != null && p.Active && p.IsLoggedIn && p.Name == name);
            if (player == null) continue;

            dp.Bind(player.Index);
            Plugin.Fakes[player.Index] = dp;

            // Выдать стартовый набор после привязки к настоящему TSPlayer:
            // в HybridMode сетевые SyncEquipment применяются сервером через DummyPlayer.SendPacket.
            StartingKit.Apply(dp);

            Waiting.Remove(name);
            Plugin.Log($"[body] {name}: мозг подключён к телу, слот {player.Index}");
        }
    }
}
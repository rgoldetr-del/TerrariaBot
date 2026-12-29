using System.Linq;
using Terraria;
using TShockAPI;

namespace FakePlayer;

/// Внешние боты, чей реальный клиент/сетевое тело запущено, но TSPlayer ещё не привязан.
internal static class HybridBodies
{
    private sealed record PendingBody(DummyPlayer Player, long StartedAtTick);

    private static readonly Dictionary<string, PendingBody> Waiting =
        new(StringComparer.OrdinalIgnoreCase);
    // Allow the genuine desktop client enough time to initialize, load assets and join.
    // Adapter IPC and telemetry have their own independent startup deadlines.
    private const long LoginTimeoutTicks = 5 * 60 * 60;

    internal static IEnumerable<string> Names => Waiting.Keys.ToArray();

    internal static void Add(DummyPlayer dp)
    {
        if (dp == null) throw new ArgumentNullException(nameof(dp));
        Waiting[dp.Name] = new PendingBody(dp, Plugin.Tick);
    }

    internal static bool Remove(string name)
        => !string.IsNullOrWhiteSpace(name) && Waiting.Remove(name);

    internal static bool IsWaiting(string name)
        => !string.IsNullOrWhiteSpace(name) && Waiting.ContainsKey(name);

    internal static void Update()
    {
        if (Waiting.Count == 0) return;

        foreach (var (name, pending) in Waiting.ToArray())
        {
            var player = TShock.Players.FirstOrDefault(p =>
                p != null && p.Active && p.IsLoggedIn &&
                string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));

            if (player != null)
            {
                var dp = pending.Player;
                dp.Bind(player.Index);
                Plugin.Fakes[player.Index] = dp;

                Waiting.Remove(name);

                var inventory = player.TPlayer == null ? null : player.TPlayer.inventory;
                string inventorySlots = inventory == null
                    ? "unavailable"
                    : string.Join(",", Enumerable.Range(0, Math.Min(6, inventory.Length)).Select(i =>
                    {
                        var item = inventory[i];
                        return i + ":" + (item == null ? 0 : item.type) + "x" +
                               (item == null ? 0 : item.stack);
                    }));
                Plugin.Log($"[body] {name}: мозг подключён к телу, слот {player.Index}; SSC={Main.ServerSideCharacter}; serverInventory=[{inventorySlots}]");
                continue;
            }

            long pendingTicks = Plugin.Tick - pending.StartedAtTick;
            if (pendingTicks > 2 * 60 && !BotCmd.IsBodyRunning(name))
            {
                Waiting.Remove(name);
                Plugin.LogError($"[body] {name}: внешний клиент завершился до входа на сервер");
                continue;
            }

            if (pendingTicks < LoginTimeoutTicks)
                continue;

            Waiting.Remove(name);
            BotCmd.StopBodyFor(name);
            Plugin.LogError($"[body] {name}: истёк тайм-аут входа внешнего клиента ({LoginTimeoutTicks / 60}s)");
        }
    }
}

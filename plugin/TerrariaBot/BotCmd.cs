using TShockAPI;
using static FakePlayer.Plugin;

namespace FakePlayer;

/// <summary>
/// Админская команда /bot (п.1 ТЗ): бот заходит на сервер только после /bot add.
/// Право: fake.admin (консоль — всегда). Регистрируется в Plugin.Initialize.
/// </summary>
internal static class BotCmd
{
    public const string cmd = "bot";
    public const string Perm = "fake.admin";

    internal static void MainCmd(CommandArgs args)
    {
        var plr = args.Player;
        string sub = args.Parameters.Count > 0 ? args.Parameters[0].ToLowerInvariant() : "help";

        switch (sub)
        {
            case "add":
            {
                int count = 1;
                if (args.Parameters.Count > 1 && int.TryParse(args.Parameters[1], out int n))
                    count = Math.Clamp(n, 1, 4);
                int okCount = 0;
                for (int i = 0; i < count; i++)
                {
                    try
                    {
                        MyCmd.CreateOne(plr);
                        okCount++;
                    }
                    catch (Exception ex)
                    {
                        Plugin.Log($"[bot] add failed: {ex.GetType().Name}: {ex.Message}");
                        Reply(args, $"add failed: {ex.Message}");
                        break;
                    }
                }
                if (okCount > 0)
                {
                    Reply(args, $"creating bot(s): {okCount} (copy of '{plr?.Name ?? "?"}')");
                    Plugin.Log($"[bot] add requested by '{plr?.Name ?? "?"}' count={okCount}");
                }
                break;
            }
            case "remove":
            case "rm":
            {
                if (args.Parameters.Count < 2 || !int.TryParse(args.Parameters[1], out int idx) ||
                    idx < 0 || idx >= Fakes.Length || Fakes[idx] == null)
                {
                    Reply(args, "usage: /bot remove <index>");
                    break;
                }
                var fake = Fakes[idx]!;
                string name = fake.TSPlayer?.Name ?? "?";
                try { fake.Close(); } catch { }
                Fakes[idx] = null;
                Reply(args, $"removed bot slot={idx} name='{name}'");
                Plugin.Log($"[bot] remove slot={idx} name='{name}' by '{plr?.Name ?? "?"}'");
                break;
            }
            case "list":
            {
                var items = new List<string>();
                for (int i = 0; i < Fakes.Length; i++)
                {
                    var f = Fakes[i];
                    if (f == null) continue;
                    items.Add($"#{i}:{f.TSPlayer?.Name ?? "?"}({(f.Active && f.IsPlaying ? "playing" : "offline")})");
                }
                Reply(args, items.Count == 0 ? "no bots" : "bots: " + string.Join("; ", items));
                break;
            }
            case "creds":
            {
                // Выдача реквизитов аккаунта бота из DummyInfo для ручного запуска тела (P0).
                string query = args.Parameters.Count > 1
                    ? string.Join(" ", args.Parameters.Skip(1)).Trim()
                    : string.Empty;
                if (query.Length == 0)
                {
                    var all = DummyInfo.LoadAll();
                    if (all.Count == 0)
                    {
                        Reply(args, "creds: no saved bot accounts");
                        break;
                    }
                    foreach (var info in all.OrderBy(f => f.Name, StringComparer.Ordinal))
                        Reply(args, FormatCreds(info));
                    Reply(args, "launch: BotClient --name \"<name>\" --password \"<password>\" --brain-url http://127.0.0.1:7778");
                    break;
                }
                var found = DummyInfo.LoadAll()
                    .FirstOrDefault(f => string.Equals(f.Name, query, StringComparison.OrdinalIgnoreCase))
                    ?? DummyInfo.Load(query);
                if (found == null)
                {
                    Reply(args, $"creds: bot '{query}' not found");
                    break;
                }
                Reply(args, FormatCreds(found));
                break;
            }
            default:
                Reply(args, "usage: /bot add [count] | /bot remove <index> | /bot list | /bot creds [name]  (permission: fake.admin)");
                break;
        }
    }

    private static string FormatCreds(FInfo f)
        => $"creds: name=\"{f.Name}\" password=\"{f.Password}\" uuid=\"{f.UUID}\" team={f.Team}";

    private static void Reply(CommandArgs args, string text)
    {
        args.Player?.SendMessage($"[bot] {text}", 180, 220, 255);
    }
}

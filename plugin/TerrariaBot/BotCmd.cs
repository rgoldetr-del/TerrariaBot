using TShockAPI;
using System.Diagnostics;
using static FakePlayer.Plugin;

namespace FakePlayer;

/// Примечание.
/// Админская команда /bot (п.1 ТЗ): бот заходит на сервер только после /bot add.
/// Право: fake.admin (консоль — всегда). Регистрируется в Plugin.Initialize.
/// Примечание.
internal static class BotCmd
{
    public const string cmd = "bot";
    public const string Perm = "fake.admin";
    private static readonly Dictionary<string, Process> BodyProcesses = new(StringComparer.OrdinalIgnoreCase);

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
                StopBody(name);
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
                    string name = f.TSPlayer?.Name ?? "?";
                    bool bodyRunning = BodyProcesses.TryGetValue(name, out var process) &&
                                       !process.HasExited;
                    items.Add($"#{i}:{name}({(f.Active && f.IsPlaying ? "playing" : "offline")};body={(bodyRunning ? "running" : "stopped")})");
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

    internal static void StartBody(string name)
    {
        try
        {
            var info = DummyInfo.Load(name);
            if (info == null) return;
            string? dll = FindBotClient();
            if (dll == null)
            {
                Plugin.Log($"[bot] тело не найдено для '{name}', BotClient.dll отсутствует");
                return;
            }
            // Подключаем BotClient к тому же endpoint, на котором реально слушает Terraria.
            // Пароль сервера и пароль аккаунта имеют разное назначение и не взаимозаменяемы.
            var psi = new ProcessStartInfo
            {
                FileName = "dotnet",
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add(dll);
            psi.ArgumentList.Add("--host");
            psi.ArgumentList.Add("127.0.0.1");
            psi.ArgumentList.Add("--port");
            psi.ArgumentList.Add(Terraria.Netplay.ListenPort.ToString(System.Globalization.CultureInfo.InvariantCulture));
            psi.ArgumentList.Add("--name");
            psi.ArgumentList.Add(name);
            psi.ArgumentList.Add("--password");
            psi.ArgumentList.Add(info.Password ?? "");
            psi.ArgumentList.Add("--uuid");
            psi.ArgumentList.Add(info.UUID);
            psi.ArgumentList.Add("--brain-url");
            psi.ArgumentList.Add($"http://127.0.0.1:{Config.BrainPort}");

            string serverPassword = TShock.Config.Settings.ServerPassword ?? "";
            if (!string.IsNullOrEmpty(serverPassword))
            {
                psi.ArgumentList.Add("--server-password");
                psi.ArgumentList.Add(serverPassword);
            }
            
            
            var process = Process.Start(psi);
            if (process != null)
            {
                BodyProcesses[name] = process;
                Plugin.Log($"[bot] process started name='{name}' pid={process.Id} dll='{dll}'");
            }
        }
        catch (Exception ex)
        {
            Plugin.LogError($"[bot] process start failed name='{name}'", ex);
        }
    }

    private static string? FindBotClient()
    {
        var roots = new[] { Environment.CurrentDirectory, AppContext.BaseDirectory }
            .Distinct(StringComparer.OrdinalIgnoreCase);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string root in roots)
        {
            var directory = new DirectoryInfo(root);
            while (directory != null)
            {
                string[] candidates =
                [
                    Path.Combine(directory.FullName, "BotClient.dll"),
                    Path.Combine(directory.FullName, "client", "BotClient", "bin", "Release", "net9.0", "BotClient.dll"),
                ];
                foreach (string candidate in candidates)
                {
                    string fullPath = Path.GetFullPath(candidate);
                    if (visited.Add(fullPath) && File.Exists(fullPath)) return fullPath;
                }
                directory = directory.Parent;
            }
        }
        return null;
    }

    private static void StopBody(string name)
    {
        if (!BodyProcesses.TryGetValue(name, out var process)) return;
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            process.Dispose();
        }
        catch (Exception ex) { Plugin.LogError($"[bot] process stop failed name='{name}'", ex); }
        BodyProcesses.Remove(name);
    }

    internal static void StopAllBodies()
    {
        foreach (string name in BodyProcesses.Keys.ToArray()) StopBody(name);
    }

    private static void Reply(CommandArgs args, string text)
    {
        args.Player?.SendMessage($"[bot] {text}", 180, 220, 255);
    }
}

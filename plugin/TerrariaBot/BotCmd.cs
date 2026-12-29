using TShockAPI;
using System.Diagnostics;
using System.Text;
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
                        if (MyCmd.CreateOne(plr))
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
                if (args.Parameters.Count < 2)
                {
                    Reply(args, "usage: /bot remove <index|name>");
                    break;
                }

                string selector = string.Join(" ", args.Parameters.Skip(1)).Trim();
                if (int.TryParse(selector, out int idx))
                {
                    if (idx < 0 || idx >= Fakes.Length || Fakes[idx] == null)
                    {
                        Reply(args, "bot slot not found");
                        break;
                    }

                    var fake = Fakes[idx]!;
                    string name = fake.Name;
                    StopBodyFor(name);
                    try { fake.Close(); } catch { }
                    Fakes[idx] = null;
                    Reply(args, $"removed bot slot={idx} name='{name}'");
                    Plugin.Log($"[bot] remove slot={idx} name='{name}' by '{plr?.Name ?? "?"}'");
                    break;
                }

                string pendingName = selector;
                bool wasPending = HybridBodies.Remove(pendingName);
                bool wasRunning = StopBodyFor(pendingName);
                int boundIndex = Array.FindIndex(Fakes, f =>
                    f != null && string.Equals(f.TSPlayer?.Name, pendingName, StringComparison.OrdinalIgnoreCase));
                if (boundIndex >= 0 && Fakes[boundIndex] is DummyPlayer bound)
                {
                    try { bound.Close(); } catch { }
                    Fakes[boundIndex] = null;
                }

                if (wasPending || wasRunning || boundIndex >= 0)
                    Reply(args, $"removed bot '{pendingName}'");
                else
                    Reply(args, $"bot '{pendingName}' not found");
                break;
            }
            case "list":
            {
                var items = new List<string>();
                for (int i = 0; i < Fakes.Length; i++)
                {
                    var f = Fakes[i];
                    if (f == null) continue;
                    string name = f.Name;
                    bool bodyRunning = IsBodyRunning(name);
                    string runtime = GenuineClientManager.TryGetStatus(name, out string details)
                        ? ";" + details
                        : string.Empty;
                    items.Add($"#{i}:{name}({(f.Active && f.IsPlaying ? "playing" : "offline")};body={(bodyRunning ? "running" : "stopped")}{runtime})");
                }
                foreach (string pendingName in HybridBodies.Names.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                {
                    string runtime = GenuineClientManager.TryGetStatus(pendingName, out string details)
                        ? ";" + details
                        : string.Empty;
                    items.Add($"{pendingName}(pending;body={(IsBodyRunning(pendingName) ? "running" : "stopped")}{runtime})");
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
                    Reply(args, Config.UseGenuineClient
                        ? "launch: /bot add starts the genuine Terraria client; configure ClientLauncher/game-copy paths in the plugin config."
                        : "launch: BotClient --name \"<name>\" --password \"<password>\" --brain-url http://127.0.0.1:7778");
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

    internal static bool StartBody(string name)
    {
        try
        {
            if (IsBodyRunning(name)) return true;

            var info = DummyInfo.Load(name);
            if (info == null)
            {
                Plugin.Log($"[bot] account profile not found for '{name}'");
                return false;
            }
            if (Config.UseGenuineClient)
                return GenuineClientManager.Start(name, info);

            string? dll = FindBotClient();
            if (dll == null)
            {
                Plugin.Log($"[bot] тело не найдено для '{name}', BotClient.dll отсутствует");
                return false;
            }
            // Подключаем BotClient к тому же endpoint, на котором реально слушает Terraria.
            // Пароль сервера и пароль аккаунта имеют разное назначение и не взаимозаменяемы.
            var psi = new ProcessStartInfo
            {
                FileName = "dotnet",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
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
            
            
            var process = new Process { StartInfo = psi };
            process.OutputDataReceived += (_, eventArgs) =>
                ForwardBodyLog(name, eventArgs.Data, isError: false);
            process.ErrorDataReceived += (_, eventArgs) =>
                ForwardBodyLog(name, eventArgs.Data, isError: true);

            if (!process.Start())
            {
                process.Dispose();
                Plugin.Log($"[bot] Process.Start returned false for '{name}'");
                return false;
            }

            BodyProcesses[name] = process;
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            Plugin.Log($"[bot] process started name='{name}' pid={process.Id} dll='{dll}' stdout/stderr capture=on");
            return true;
        }
        catch (Exception ex)
        {
            Plugin.LogError($"[bot] process start failed name='{name}'", ex);
            return false;
        }
    }

    private static void ForwardBodyLog(string name, string? message, bool isError)
    {
        if (string.IsNullOrWhiteSpace(message)) return;

        if (isError)
        {
            Plugin.LogError($"[body:{name}] {message}");
            return;
        }

        // Keep normal world-section and telemetry chatter out of the server log,
        // but expose the network/combat lifecycle needed to diagnose hybrid bodies.
        bool important =
            message.Contains("[combat]", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("[net]", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("[spawn]", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("[ошибка]", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("критическая ошибка", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("подключение установлено", StringComparison.OrdinalIgnoreCase);

        if (important)
            Plugin.Log($"[body:{name}] {message}");
    }

    /// <summary>Обслужить жизненный цикл внешних клиентов и отсоединить завершившиеся тела.</summary>
    internal static void UpdateBodies()
    {
        foreach (string name in GenuineClientManager.Update())
        {
            HybridBodies.Remove(name);
            BrainHttp.RemoveBot(name);
            int fakeIndex = Array.FindIndex(Fakes, fake =>
                fake != null && fake.External &&
                string.Equals(fake.Name, name, StringComparison.OrdinalIgnoreCase));
            if (fakeIndex >= 0 && Fakes[fakeIndex] is DummyPlayer dummy)
            {
                try { dummy.Close(); } catch { }
                Fakes[fakeIndex] = null;
            }
        }

        foreach (var (name, process) in BodyProcesses.ToArray())
        {
            bool exited;
            try { exited = process.HasExited; }
            catch { exited = true; }
            if (!exited) continue;

            try { process.Dispose(); } catch { }
            BodyProcesses.Remove(name);
            HybridBodies.Remove(name);
            BrainHttp.RemoveBot(name);

            int index = Array.FindIndex(Fakes, fake =>
                fake != null && fake.External &&
                string.Equals(fake.Name, name, StringComparison.OrdinalIgnoreCase));
            if (index >= 0 && Fakes[index] is DummyPlayer dummy)
            {
                try { dummy.Close(); } catch { }
                Fakes[index] = null;
            }

            Plugin.LogError($"[body] BotClient process for '{name}' exited; hybrid player detached");
        }
    }

    internal static bool IsBodyRunning(string name)
    {
        if (GenuineClientManager.IsRunning(name)) return true;
        if (!BodyProcesses.TryGetValue(name, out var process)) return false;
        try
        {
            if (!process.HasExited) return true;
        }
        catch { }
        try { process.Dispose(); } catch { }
        BodyProcesses.Remove(name);
        return false;
    }

    internal static bool StopBodyFor(string name)
    {
        bool stopped = StopBody(name);
        if (!stopped)
            BrainHttp.RemoveBot(name);
        return stopped;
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

    private static bool StopBody(string name)
    {
        if (GenuineClientManager.Stop(name))
        {
            BrainHttp.RemoveBot(name);
            return true;
        }
        if (!BodyProcesses.TryGetValue(name, out var process)) return false;
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            process.Dispose();
        }
        catch (Exception ex) { Plugin.LogError($"[bot] process stop failed name='{name}'", ex); }
        BodyProcesses.Remove(name);
        BrainHttp.RemoveBot(name);
        return true;
    }

    internal static void StopAllBodies()
    {
        GenuineClientManager.StopAll();
        foreach (string name in BodyProcesses.Keys.ToArray()) StopBody(name);
    }

    private static void Reply(CommandArgs args, string text)
    {
        args.Player?.SendMessage($"[bot] {text}", 180, 220, 255);
    }
}

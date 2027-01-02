using TShockAPI;
using System.Text.Json;
using TerrariaBot.Contracts;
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
                    count = Math.Clamp(n, 1, 1);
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
            case "tasks":
            {
                var reported = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < Fakes.Length; i++)
                {
                    var fake = Fakes[i];
                    if (fake == null || fake.TSPlayer == null)
                        continue;
                    string name = fake.TSPlayer.Name;
                    reported.Add(name);
                    Reply(args, BuildTaskLine(i, name,
                        fake.Active && fake.IsPlaying ? "playing" : "offline",
                        IsBodyRunning(name)));
                }

                foreach (string name in HybridBodies.Names.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                {
                    if (!reported.Add(name))
                        continue;
                    Reply(args, BuildTaskLine(-1, name, "pending", IsBodyRunning(name)));
                }

                if (reported.Count == 0)
                    Reply(args, "TASK|none");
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
            case "development":
            case "dev":
            {
                if (args.Parameters.Count == 1)
                {
                    Reply(args, $"DEVELOPMENT|{Config.DevelopmentPercent}");
                    break;
                }

                if (args.Parameters.Count != 2 ||
                    !int.TryParse(args.Parameters[1], out int requestedPercent))
                {
                    Reply(args, "usage: /bot development <0-100> (0 = manual-only; 100 = normal autonomous activity)");
                    break;
                }

                int previousPercent = Config.DevelopmentPercent;
                int percent = Math.Clamp(requestedPercent, 0, 100);
                try
                {
                    Config.DevelopmentPercent = percent;
                    Config.Write();
                    NeedsDriver.ApplyDevelopmentPercent(percent);
                    Reply(args, $"DEVELOPMENT|{percent}");
                    Plugin.Log($"[development] autonomous activity set to {percent}% by '{plr?.Name ?? "console"}'");
                }
                catch (Exception ex)
                {
                    Config.DevelopmentPercent = previousPercent;
                    Plugin.LogError($"[development] could not save setting {percent}%", ex);
                    Reply(args, $"development setting was not saved: {ex.Message}");
                }
                break;
            }
            case "mobility":
            {
                string action = args.Parameters.Count > 1
                    ? args.Parameters[1].ToLowerInvariant()
                    : "help";
                string result = action switch
                {
                    "start" => args.Parameters.Count > 2
                        ? MobilityTestRunner.Start(args.Parameters[2])
                        : MobilityTestRunner.Start(),
                    "status" => MobilityTestRunner.Status(),
                    "stop" => MobilityTestRunner.Stop(),
                    "preview" => args.Parameters.Count > 2 &&
                                 args.Parameters[2].Equals("clear", StringComparison.OrdinalIgnoreCase)
                        ? MobilityTestRunner.ClearPreview()
                        : MobilityTestRunner.Preview(),
                    _ => "usage: /bot mobility start [M080,M084,M085,M086] | status | stop | preview [clear] (preview builds M040/M041 visibly in the empty TerrariaBotTest world)"
                };
                Reply(args, result);
                Plugin.Log($"[mobility-test] command='{action}' result='{result}'");
                break;
            }
            case "route":
            {
                string result = ManualRouteRunner.Handle(args);
                Reply(args, result);
                Plugin.Log($"[manual-route] command='{(args.Parameters.Count > 1 ? args.Parameters[1] : "help")}' result='{result}'");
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
                    Reply(args, "launch: /bot add starts the genuine Terraria client; configure ClientLauncher and writable game-copy paths in the plugin config.");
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
                Reply(args, "usage: /bot add [count] | /bot remove <index> | /bot list | /bot tasks | /bot development <0-100> | /bot creds [name] | /bot mobility start|status|stop|preview [clear] | /bot route start|finish|approach|run|status|stop|clear (permission: fake.admin)");
                break;
        }
    }

    private static string BuildTaskLine(int index, string name, string botState, bool bodyRunning)
    {
        static string Safe(string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return "-";
            return value.Replace('|', '/').Replace('\r', ' ').Replace('\n', ' ').Trim();
        }

        BrainOrderEnvelope order = BrainHttp.CurrentOrder(name);
        BrainTelemetryEnvelope? telemetry = null;
        string? telemetryJson = BrainHttp.Tel(name);
        if (!string.IsNullOrWhiteSpace(telemetryJson))
        {
            try { telemetry = JsonSerializer.Deserialize<BrainTelemetryEnvelope>(telemetryJson); }
            catch (JsonException) { }
        }

        BotState memory = BotMemory.Get(name);
        string posX = telemetry?.PosTile is { Length: 2 } ? telemetry.PosTile[0].ToString() : "-";
        string posY = telemetry?.PosTile is { Length: 2 } ? telemetry.PosTile[1].ToString() : "-";
        string orderKind = Safe(order.Kind);
        string taskState = Safe(telemetry?.State ?? "waiting");
        string action = Safe(telemetry?.Action ?? "idle");
        string done = telemetry?.Done == true ? "true" : "false";
        string goal = Safe(memory.CurrentGoal);
        string stage = Safe(memory.CurrentStage);
        string body = bodyRunning ? "running" : "stopped";

        return $"TASK|{index}|{Safe(name)}|{botState}|{body}|{orderKind}|{order.X}|{order.Y}|" +
               $"{taskState}|{action}|{done}|{posX}|{posY}|{goal}|{stage}";
    }

    private static string FormatCreds(FInfo f)
        => $"creds: name=\"{f.Name}\" password=\"{f.Password}\" uuid=\"{f.UUID}\" team={f.Team}";

    /// <summary>Start only a real Terraria.exe controlled by ClientAdapter.</summary>
    internal static bool StartBody(string name)
    {
        try
        {
            if (GenuineClientManager.IsRunning(name))
                return true;

            var info = DummyInfo.Load(name);
            if (info == null)
            {
                Plugin.Log($"[bot] account profile not found for '{name}'");
                return false;
            }

            return GenuineClientManager.Start(name, info);
        }
        catch (Exception ex)
        {
            Plugin.LogError($"[bot] genuine Terraria client start failed name='{name}'", ex);
            return false;
        }
    }

    /// <summary>Update lifecycle of genuine Terraria client processes.</summary>
    internal static void UpdateBodies()
    {
        foreach (string name in GenuineClientManager.Update())
        {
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
        }
    }

    internal static bool IsBodyRunning(string name) => GenuineClientManager.IsRunning(name);

    internal static bool StopBodyFor(string name)
    {
        bool stopped = GenuineClientManager.Stop(name);
        BrainHttp.RemoveBot(name);
        return stopped;
    }

    internal static void StopAllBodies() => GenuineClientManager.StopAll();

    private static void Reply(CommandArgs args, string text)
    {
        args.Player?.SendMessage($"[bot] {text}", 180, 220, 255);
    }
}

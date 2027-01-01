using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Terraria;
using TShockAPI;
using TerrariaBot.Contracts;

namespace FakePlayer;

/// <summary>
/// Player-marked, in-world route challenges for Stage 1.
/// The route is executed by the existing genuine-client "goto" controller;
/// this class only captures markers, issues orders and records the result.
/// </summary>
internal static class ManualRouteRunner
{
    private const float StartToleranceX = 36f;
    private const float StartToleranceY = 48f;

    private sealed class Challenge
    {
        internal required string OwnerName { get; init; }
        internal required string BotName { get; init; }
        internal required string WorldName { get; init; }
        internal required int StartX { get; init; }
        internal required int StartY { get; init; }
        internal int FinishX { get; set; }
        internal int FinishY { get; set; }
        internal bool HasFinish { get; set; }
        internal DateTimeOffset MarkedStartUtc { get; init; }
        internal DateTimeOffset? MarkedFinishUtc { get; set; }
        internal DateTimeOffset? RunStartedUtc { get; set; }
        internal DateTimeOffset? FinishedUtc { get; set; }
        internal long OrderSeq { get; set; }
        internal string Phase { get; set; } = "draft";
        internal string LastState { get; set; } = "not-started";
        internal string LastAction { get; set; } = "idle";
        internal int? LastPositionX { get; set; }
        internal int? LastPositionY { get; set; }
        internal string? ReportPath { get; set; }
        internal bool ReportSaved { get; set; }
    }

    private static Challenge? _challenge;

    internal static string Handle(CommandArgs args)
    {
        if (args?.Player == null || !args.Player.RealPlayer)
            return "Эту команду нужно выполнять из мира игроком с правом fake.admin.";

        string action = args.Parameters.Count > 1
            ? args.Parameters[1].Trim().ToLowerInvariant()
            : "help";

        try
        {
            return action switch
            {
                "start" or "mark-start" => MarkStart(args.Player),
                "finish" or "mark-finish" => MarkFinish(args.Player),
                "approach" => ApproachStart(args.Player),
                "run" => Run(args.Player),
                "status" => Status(args.Player),
                "stop" => Stop(args.Player),
                "clear" => Clear(args.Player),
                _ => "usage: /bot route start | finish | approach | run | status | stop | clear"
            };
        }
        catch (Exception ex)
        {
            Plugin.LogError("[manual-route] command failed.", ex);
            return "Ошибка режима трассы: " + ex.Message;
        }
    }

    internal static bool ControlsBot(string name)
    {
        Challenge? challenge = _challenge;
        return challenge != null &&
            (challenge.Phase is "approaching-start" or "running") &&
            string.Equals(challenge.BotName, name, StringComparison.OrdinalIgnoreCase);
    }

    internal static void Update()
    {
        Challenge? challenge = _challenge;
        if (challenge == null ||
            challenge.Phase is not ("approaching-start" or "running"))
            return;

        Refresh(challenge);
    }

    internal static void Shutdown()
    {
        Challenge? challenge = _challenge;
        if (challenge == null)
            return;

        if (challenge.Phase is "approaching-start" or "running")
        {
            if (TryGetBot(challenge.BotName, out DummyPlayer? bot) && bot != null)
                BrainHttp.SetOrder(bot.Name, "rest", 0, 0, "manual-route-shutdown", 0);
            challenge.Phase = "stopped";
            challenge.LastState = "plugin-shutdown";
            challenge.FinishedUtc = DateTimeOffset.UtcNow;
            SaveReport(challenge);
        }

        _challenge = null;
    }

    private static string MarkStart(TSPlayer caller)
    {
        if (!TryGetBot(null, out DummyPlayer? bot, out string botError) || bot == null)
            return botError;

        if (_challenge != null && _challenge.Phase is "approaching-start" or "running")
            return "Трасса уже выполняется. Сначала используй /bot route stop.";

        if (!TryGetPlayerTile(caller, out int x, out int y, out string positionError))
            return positionError;

        _challenge = new Challenge
        {
            OwnerName = caller.Name,
            BotName = bot.Name,
            WorldName = Main.worldName,
            StartX = x,
            StartY = y,
            MarkedStartUtc = DateTimeOffset.UtcNow
        };

        Plugin.Log($"[manual-route] start marked owner='{caller.Name}' bot='{bot.Name}' world='{Main.worldName}' tile=({x},{y})");
        return $"Старт этапа 1 отмечен: ({x},{y}), бот: {bot.Name}. Встань на финиш и выполни /bot route finish.";
    }

    private static string MarkFinish(TSPlayer caller)
    {
        Challenge? challenge = _challenge;
        if (challenge == null)
            return "Сначала отметь старт: /bot route start.";
        if (!IsOwner(caller, challenge))
            return "Эту трассу может менять только игрок, который отметил старт.";
        if (!string.Equals(challenge.WorldName, Main.worldName, StringComparison.Ordinal))
            return "Мир изменился. Очисти трассу и отметь старт заново.";
        if (challenge.Phase is "approaching-start" or "running")
            return "Нельзя менять финиш во время прохода. Сначала /bot route stop.";
        if (!TryGetBot(challenge.BotName, out DummyPlayer? bot) || bot == null)
            return $"Бот '{challenge.BotName}' больше не подключён. Перезапусти его и отметь старт заново.";
        if (!TryGetPlayerTile(caller, out int x, out int y, out string positionError))
            return positionError;
        if (x == challenge.StartX && y == challenge.StartY)
            return "Финиш совпадает со стартом. Отойди к конечной точке и повтори /bot route finish.";

        challenge.FinishX = x;
        challenge.FinishY = y;
        challenge.HasFinish = true;
        challenge.MarkedFinishUtc = DateTimeOffset.UtcNow;
        challenge.Phase = "draft";
        challenge.LastState = "markers-ready";

        Plugin.Log($"[manual-route] finish marked owner='{caller.Name}' bot='{bot.Name}' world='{Main.worldName}' start=({challenge.StartX},{challenge.StartY}) finish=({x},{y})");
        return $"Финиш отмечен: ({x},{y}). Следующий шаг: /bot route run. Если бот ещё не у старта, он сначала самостоятельно подойдёт к нему.";
    }

    private static string ApproachStart(TSPlayer caller)
    {
        Challenge? challenge = _challenge;
        if (challenge == null)
            return "Сначала отметь старт: /bot route start.";
        if (!IsOwner(caller, challenge))
            return "Эту трассу может запускать только игрок, который отметил старт.";
        if (!string.Equals(challenge.WorldName, Main.worldName, StringComparison.Ordinal))
            return "Мир изменился. Очисти трассу и отметь старт заново.";
        if (!TryGetBot(challenge.BotName, out DummyPlayer? bot) || bot == null)
            return $"Бот '{challenge.BotName}' не подключён.";

        if (IsBotAtMarker(bot, challenge.StartX, challenge.StartY))
        {
            challenge.Phase = "ready";
            challenge.LastState = "at-start";
            return $"Бот уже находится у старта ({challenge.StartX},{challenge.StartY}). Можно выполнять /bot route run.";
        }

        IssueGoto(challenge, bot, challenge.StartX, challenge.StartY, "manual-stage1:start");
        challenge.Phase = "approaching-start";
        challenge.LastState = "moving-to-start";
        return $"Бот идёт к старту ({challenge.StartX},{challenge.StartY}) по обычной навигации. Ничего не телепортируется. Проверь /bot route status; после прибытия запусти /bot route run.";
    }

    private static string Run(TSPlayer caller)
    {
        Challenge? challenge = _challenge;
        if (challenge == null || !challenge.HasFinish)
            return "Нужно сначала выполнить /bot route start и /bot route finish.";
        if (!IsOwner(caller, challenge))
            return "Эту трассу может запускать только игрок, который отметил старт.";
        if (!string.Equals(challenge.WorldName, Main.worldName, StringComparison.Ordinal))
            return "Мир изменился. Очисти трассу и отметь старт заново.";
        if (challenge.Phase == "running")
            return "Трасса уже выполняется. Используй /bot route status.";
        if (!TryGetBot(challenge.BotName, out DummyPlayer? bot) || bot == null)
            return $"Бот '{challenge.BotName}' не подключён.";

        if (!IsBotAtMarker(bot, challenge.StartX, challenge.StartY))
        {
            IssueGoto(challenge, bot, challenge.StartX, challenge.StartY, "manual-stage1:start");
            challenge.Phase = "approaching-start";
            challenge.LastState = "moving-to-start";
            return $"Бот ещё не у стартовой отметки. Он направлен к ({challenge.StartX},{challenge.StartY}); после прибытия повтори /bot route run.";
        }

        IssueGoto(challenge, bot, challenge.FinishX, challenge.FinishY, "manual-stage1:finish");
        challenge.Phase = "running";
        challenge.RunStartedUtc = DateTimeOffset.UtcNow;
        challenge.FinishedUtc = null;
        challenge.LastState = "moving";
        challenge.ReportSaved = false;

        Plugin.Log($"[manual-route] run started owner='{caller.Name}' bot='{bot.Name}' world='{Main.worldName}' seq={challenge.OrderSeq} start=({challenge.StartX},{challenge.StartY}) finish=({challenge.FinishX},{challenge.FinishY})");
        return $"Этап 1 запущен: бот идёт от ({challenge.StartX},{challenge.StartY}) к ({challenge.FinishX},{challenge.FinishY}). Ты можешь двигаться рядом; бот управляется своим клиентом и сам выбирает путь.";
    }

    private static void ReleaseBlockedMovementOrder(
        DummyPlayer bot,
        Challenge challenge,
        string stage)
    {
        long previousSeq = challenge.OrderSeq;
        BrainHttp.SetOrder(bot.Name, "rest", 0, 0, "manual-stage1-blocked", 0);
        long replacementSeq = BrainHttp.CurrentOrder(bot.Name).Seq;
        Plugin.Log(
            $"[manual-route] released stale movement order after blocked {stage} " +
            $"bot='{bot.Name}' previousSeq={previousSeq} replacementSeq={replacementSeq}");
    }

    private static string Status(TSPlayer caller)
    {
        Challenge? challenge = _challenge;
        if (challenge == null)
            return "Активной ручной трассы нет. Отметь старт командой /bot route start.";
        if (!IsOwner(caller, challenge))
            return "Статус этой трассы доступен только игроку, который отметил старт.";

        Refresh(challenge);
        string finish = challenge.HasFinish
            ? $"({challenge.FinishX},{challenge.FinishY})"
            : "не отмечен";
        string position = challenge.LastPositionX.HasValue && challenge.LastPositionY.HasValue
            ? $" позиция бота=({challenge.LastPositionX},{challenge.LastPositionY})."
            : string.Empty;
        string report = string.IsNullOrWhiteSpace(challenge.ReportPath)
            ? string.Empty
            : $" Отчёт: {challenge.ReportPath}";
        string elapsed = challenge.RunStartedUtc.HasValue
            ? " длительность=" +
              (challenge.FinishedUtc ?? DateTimeOffset.UtcNow)
                  .Subtract(challenge.RunStartedUtc.Value)
                  .ToString(@"mm\:ss", System.Globalization.CultureInfo.InvariantCulture) + "."
            : string.Empty;
        return $"Трасса: {challenge.Phase}; бот={challenge.BotName}; старт=({challenge.StartX},{challenge.StartY}); финиш={finish}; состояние={challenge.LastState}/{challenge.LastAction}.{elapsed}{position}{report}";
    }

    private static string Stop(TSPlayer caller)
    {
        Challenge? challenge = _challenge;
        if (challenge == null)
            return "Ручная трасса не активна.";
        if (!IsOwner(caller, challenge))
            return "Остановить эту трассу может только игрок, который отметил старт.";
        if (TryGetBot(challenge.BotName, out DummyPlayer? bot) && bot != null)
            BrainHttp.SetOrder(bot.Name, "rest", 0, 0, "manual-stage1-stop", 0);

        bool wasRunning = challenge.Phase is "approaching-start" or "running";
        challenge.Phase = "stopped";
        challenge.LastState = "stopped-by-owner";
        challenge.FinishedUtc = DateTimeOffset.UtcNow;
        if (wasRunning)
            SaveReport(challenge);
        return wasRunning ? "Команда движения снята. Бот остановлен; результат сохранён как stopped." : "Трасса остановлена.";
    }

    private static string Clear(TSPlayer caller)
    {
        Challenge? challenge = _challenge;
        if (challenge == null)
            return "Метки трассы уже очищены.";
        if (!IsOwner(caller, challenge))
            return "Очистить эту трассу может только игрок, который отметил старт.";

        if (challenge.Phase is "approaching-start" or "running")
        {
            if (TryGetBot(challenge.BotName, out DummyPlayer? bot) && bot != null)
                BrainHttp.SetOrder(bot.Name, "rest", 0, 0, "manual-stage1-clear", 0);
            challenge.Phase = "stopped";
            challenge.LastState = "cleared-by-owner";
            challenge.FinishedUtc = DateTimeOffset.UtcNow;
            SaveReport(challenge);
        }

        _challenge = null;
        return "Метки и состояние ручной трассы очищены.";
    }

    private static void IssueGoto(Challenge challenge, DummyPlayer bot, int x, int y, string arg)
    {
        BrainHttp.SetOrder(bot.Name, "goto", x, y, arg, 0);
        challenge.OrderSeq = BrainHttp.CurrentOrder(bot.Name).Seq;
        challenge.ReportSaved = false;
        challenge.ReportPath = null;
    }

    private static void Refresh(Challenge challenge)
    {
        // Once the route has completed or become blocked, later autonomous
        // orders (for example night rest) must not rewrite its recorded result
        // as a manual-route interruption when /bot route status is queried.
        if (challenge.Phase is not ("approaching-start" or "running"))
            return;

        if (!TryGetBot(challenge.BotName, out DummyPlayer? bot) || bot == null)
        {
            challenge.Phase = "interrupted";
            challenge.LastState = "bot-disconnected";
            challenge.FinishedUtc = DateTimeOffset.UtcNow;
            SaveReport(challenge);
            return;
        }

        BrainOrderEnvelope order = BrainHttp.CurrentOrder(bot.Name);
        if (challenge.OrderSeq > 0 && order.Seq != challenge.OrderSeq)
        {
            challenge.Phase = "interrupted";
            challenge.LastState = "order-replaced";
            challenge.LastAction = order.Kind;
            challenge.FinishedUtc = DateTimeOffset.UtcNow;
            SaveReport(challenge);
            Plugin.Log($"[manual-route] order replaced bot='{bot.Name}' expected={challenge.OrderSeq} actual={order.Seq} kind='{order.Kind}'");
            return;
        }

        string? telemetryJson = BrainHttp.Tel(bot.Name);
        if (string.IsNullOrWhiteSpace(telemetryJson))
            return;

        try
        {
            using JsonDocument document = JsonDocument.Parse(telemetryJson);
            JsonElement root = document.RootElement;
            long seq = root.TryGetProperty("seq", out JsonElement seqValue) && seqValue.TryGetInt64(out long readSeq)
                ? readSeq
                : 0;
            if (seq != challenge.OrderSeq)
                return;

            challenge.LastState = ReadString(root, "state");
            challenge.LastAction = ReadString(root, "action");
            if (root.TryGetProperty("posTile", out JsonElement pos) &&
                pos.ValueKind == JsonValueKind.Array && pos.GetArrayLength() == 2 &&
                pos[0].TryGetInt32(out int px) && pos[1].TryGetInt32(out int py))
            {
                challenge.LastPositionX = px;
                challenge.LastPositionY = py;
            }

            if (root.TryGetProperty("done", out JsonElement doneValue) &&
                doneValue.ValueKind == JsonValueKind.True)
            {
                if (challenge.Phase == "approaching-start" && challenge.LastState == "done")
                {
                    challenge.Phase = "ready";
                    challenge.LastState = "at-start";
                    challenge.OrderSeq = 0;
                    Plugin.Log($"[manual-route] bot reached start bot='{bot.Name}' tile=({challenge.StartX},{challenge.StartY})");
                }
                else if (challenge.Phase == "running")
                {
                    challenge.Phase = challenge.LastState == "done" ? "completed" : "blocked";
                    challenge.FinishedUtc = DateTimeOffset.UtcNow;
                    SaveReport(challenge);
                    Plugin.Log($"[manual-route] run finished phase='{challenge.Phase}' bot='{bot.Name}' state='{challenge.LastState}' start=({challenge.StartX},{challenge.StartY}) finish=({challenge.FinishX},{challenge.FinishY})");
                    if (challenge.Phase == "blocked")
                        ReleaseBlockedMovementOrder(bot, challenge, "finish");
                }
                else if (challenge.Phase == "approaching-start")
                {
                    challenge.Phase = "blocked";
                    challenge.FinishedUtc = DateTimeOffset.UtcNow;
                    if (string.IsNullOrWhiteSpace(challenge.LastState))
                        challenge.LastState = "unable-to-reach-start";
                    SaveReport(challenge);
                    Plugin.Log($"[manual-route] bot could not reach start bot='{bot.Name}' state='{challenge.LastState}' action='{challenge.LastAction}' start=({challenge.StartX},{challenge.StartY})");
                    ReleaseBlockedMovementOrder(bot, challenge, "start");
                }
            }
        }
        catch (JsonException ex)
        {
            Plugin.LogError("[manual-route] telemetry JSON was invalid.", ex);
        }
    }

    private static bool TryGetPlayerTile(TSPlayer caller, out int x, out int y, out string error)
    {
        x = y = 0;
        error = string.Empty;
        Player? player = caller.TPlayer;
        if (player == null || !player.active || player.dead)
        {
            error = "Нужен живой персонаж в мире.";
            return false;
        }

        x = (int)Math.Floor(player.Center.X / 16f);
        y = (int)Math.Floor(player.Center.Y / 16f);
        if (!WorldGen.InWorld(x, y, 3))
        {
            error = "Позиция метки находится за пределами мира.";
            return false;
        }

        return true;
    }

    private static bool IsBotAtMarker(DummyPlayer bot, int x, int y)
    {
        Player? player = bot.TSPlayer?.TPlayer;
        if (player == null || !player.active || player.dead)
            return false;

        float targetX = x * 16f + 8f;
        float targetY = y * 16f + 8f;
        return Math.Abs(player.Center.X - targetX) <= StartToleranceX &&
               Math.Abs(player.Center.Y - targetY) <= StartToleranceY;
    }

    private static bool TryGetBot(string? preferredName, out DummyPlayer? bot)
        => TryGetBot(preferredName, out bot, out _);

    private static bool TryGetBot(string? preferredName, out DummyPlayer? bot, out string error)
    {
        bot = null;
        DummyPlayer[] candidates = Plugin.Fakes
            .Where(fake => fake != null &&
                fake.External &&
                fake.Active &&
                fake.IsPlaying &&
                fake.TSPlayer != null &&
                fake.TSPlayer.Active &&
                fake.TSPlayer.IsLoggedIn &&
                GenuineClientManager.IsRunning(fake.Name))
            .Select(fake => fake!)
            .ToArray();

        if (!string.IsNullOrWhiteSpace(preferredName))
        {
            bot = candidates.FirstOrDefault(fake =>
                string.Equals(fake.Name, preferredName, StringComparison.OrdinalIgnoreCase));
            error = bot == null ? $"Бот '{preferredName}' не подключён к миру." : string.Empty;
            return bot != null;
        }

        if (candidates.Length == 0)
        {
            error = "Не найден подключённый настоящий бот. Сначала запусти его командой /bot add.";
            return false;
        }
        if (candidates.Length > 1)
        {
            error = "Найдено несколько подключённых ботов. Для ручного этапа 1 пока поддерживается один настоящий клиент.";
            return false;
        }

        bot = candidates[0];
        error = string.Empty;
        return true;
    }

    private static bool IsOwner(TSPlayer caller, Challenge challenge)
        => string.Equals(caller.Name, challenge.OwnerName, StringComparison.OrdinalIgnoreCase);

    private static string ReadString(JsonElement root, string name)
        => root.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;

    private static void SaveReport(Challenge challenge)
    {
        if (challenge.ReportSaved)
            return;

        try
        {
            string directory = Path.GetFullPath(Path.Combine(
                TShock.SavePath, Plugin.PluginName, "manual-routes"));
            Directory.CreateDirectory(directory);

            string fileName = "stage1-route-" +
                DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture) +
                "-" + Guid.NewGuid().ToString("N") + ".json";
            string path = Path.Combine(directory, fileName);

            var report = new
            {
                SchemaVersion = 1,
                Stage = 1,
                World = challenge.WorldName,
                Owner = challenge.OwnerName,
                Bot = challenge.BotName,
                Start = new { X = challenge.StartX, Y = challenge.StartY },
                Finish = challenge.HasFinish ? new { X = challenge.FinishX, Y = challenge.FinishY } : null,
                Phase = challenge.Phase,
                LastState = challenge.LastState,
                LastAction = challenge.LastAction,
                LastPosition = challenge.LastPositionX.HasValue && challenge.LastPositionY.HasValue
                    ? new { X = challenge.LastPositionX.Value, Y = challenge.LastPositionY.Value }
                    : null,
                OrderSeq = challenge.OrderSeq,
                MarkedStartUtc = challenge.MarkedStartUtc,
                MarkedFinishUtc = challenge.MarkedFinishUtc,
                RunStartedUtc = challenge.RunStartedUtc,
                FinishedUtc = challenge.FinishedUtc,
                Engine = typeof(Player).Assembly.GetName().Version?.ToString() ?? "unknown"
            };

            File.WriteAllText(path, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
            challenge.ReportPath = path;
            challenge.ReportSaved = true;
        }
        catch (Exception ex)
        {
            Plugin.LogError("[manual-route] failed to save route result.", ex);
        }
    }
}

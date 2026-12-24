using Newtonsoft.Json;
using System.Text;
using Terraria;
using TShockAPI;
using static FakePlayer.Plugin;

namespace FakePlayer;

public class PlaceInfo
{
    public int X { get; set; }
    public int Y { get; set; }
    public string Source { get; set; } = "";
    public DateTime SavedAt { get; set; } = DateTime.UtcNow;
    public string Note { get; set; } = "";
}

public class LearnedQa
{
    public string Question { get; set; } = "";
    public string Answer { get; set; } = "";
    public int Weight { get; set; } = 0;
    public string Source { get; set; } = "";
    public DateTime SavedAt { get; set; } = DateTime.UtcNow;
}

public class DiaryEntry
{
    public DateTime Timestamp { get; set; } = DateTime.UtcNow;
    public string Kind { get; set; } = "";
    public string Text { get; set; } = "";
    public string? Where { get; set; }
}

public class PendingQuestion
{
    public string Text { get; set; } = "";
    public long AskedAtTick { get; set; }
    public int TimeoutTicks { get; set; } = 1800;   // 30 с @ 60 tps
    public string Context { get; set; } = "";
    public string? Answer { get; set; }
    public long AnsweredAtTick { get; set; }
}

public class BotState
{
    [JsonProperty("current_goal")]     public string CurrentGoal { get; set; } = "";
    [JsonProperty("goal_progress")]    public float GoalProgress { get; set; } = 0f;
    [JsonProperty("current_stage")]    public string CurrentStage { get; set; } = "none";

    [JsonProperty("trust")]            public Dictionary<string, int> Trust { get; set; } = new();
    [JsonProperty("places")]           public Dictionary<string, PlaceInfo> Places { get; set; } = new();
    [JsonProperty("learned")]          public List<LearnedQa> Learned { get; set; } = new();
    [JsonProperty("diary")]            public List<DiaryEntry> Diary { get; set; } = new();

    [JsonProperty("pending_question")] public PendingQuestion? PendingQuestion { get; set; }
    [JsonProperty("last_asked_question_tick")] public long LastAskedQuestionTick { get; set; } = 0;
    [JsonProperty("question_cooldown_ticks")]  public int QuestionCooldownTicks { get; set; } = 600;   // 10 с

    [JsonProperty("last_answer_text")] public string? LastAnswerText { get; set; }
    [JsonProperty("last_answer_from")] public string? LastAnswerFrom { get; set; }
    [JsonProperty("last_answer_tick")] public long LastAnswerTick { get; set; } = 0;

    [JsonIgnore] public DateTime LastSavedAt { get; set; } = DateTime.MinValue;
}

internal static class BotMemory
{
    private static readonly string MemDir = Path.Combine(TShock.SavePath, PluginName, "memory");
    private static readonly Dictionary<string, BotState> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object Gate = new();

    public static void Init()
    {
        try { if (!Directory.Exists(MemDir)) Directory.CreateDirectory(MemDir); }
        catch (Exception ex) { Plugin.LogError("BotMemory.Init", ex); }
        lock (Gate) Cache.Clear();
    }

    public static BotState Get(string botName)
    {
        if (string.IsNullOrWhiteSpace(botName)) return new BotState();
        lock (Gate)
        {
            if (Cache.TryGetValue(botName, out var s)) return s;
            var path = Path.Combine(MemDir, Sanitize(botName) + ".json");
            if (File.Exists(path))
            {
                try { s = JsonConvert.DeserializeObject<BotState>(File.ReadAllText(path)) ?? new(); }
                catch (Exception ex) { Plugin.LogError($"BotMemory.Get read {botName}", ex); s = new(); }
            }
            else s = new();
            Cache[botName] = s;
            return s;
        }
    }

    public static void Save(string botName)
    {
        if (string.IsNullOrWhiteSpace(botName)) return;
        lock (Gate)
        {
            if (!Cache.TryGetValue(botName, out var s)) return;
            try
            {
                if (!Directory.Exists(MemDir)) Directory.CreateDirectory(MemDir);
                var path = Path.Combine(MemDir, Sanitize(botName) + ".json");
                File.WriteAllText(path, JsonConvert.SerializeObject(s, Formatting.Indented));
                s.LastSavedAt = DateTime.UtcNow;
            }
            catch (Exception ex) { Plugin.LogError($"BotMemory.Save {botName}", ex); }
        }
    }

    public static void SaveAll()
    {
        List<string> names;
        lock (Gate) names = Cache.Keys.ToList();
        foreach (var n in names) Save(n);
    }

    public static void Forget(string botName)
    {
        if (string.IsNullOrWhiteSpace(botName)) return;
        lock (Gate)
        {
            Cache.Remove(botName);
            try
            {
                var path = Path.Combine(MemDir, Sanitize(botName) + ".json");
                if (File.Exists(path)) File.Delete(path);
            }
            catch { }
        }
    }

    // === Convenience ===

    public static void AddDiary(string botName, string kind, string text, string? where = null)
    {
        var s = Get(botName);
        s.Diary.Add(new DiaryEntry { Kind = kind, Text = text, Where = where });
        if (s.Diary.Count > 500) s.Diary.RemoveRange(0, s.Diary.Count - 500);
    }

    public static void SetPlace(string botName, string name, int tileX, int tileY, string source)
    {
        var s = Get(botName);
        s.Places[name] = new PlaceInfo { X = tileX, Y = tileY, Source = source };
    }

    public static bool TryGetPlace(string botName, string name, out PlaceInfo place)
    {
        var s = Get(botName);
        return s.Places.TryGetValue(name, out place!);
    }

    // === Question cooldown ===

    /// <summary>Может ли бот сейчас задать вопрос в чат.</summary>
    public static bool CanAskQuestion(string botName, long nowTick)
    {
        var s = Get(botName);
        if (s.PendingQuestion != null)
        {
            // Уже ждём ответа — новый вопрос не задаём.
            if (nowTick - s.PendingQuestion.AskedAtTick > s.PendingQuestion.TimeoutTicks)
            {
                s.PendingQuestion = null;   // таймаут истёк, но LastAskedQuestionTick остаётся для cooldown
            }
            else return false;
        }
        return nowTick - s.LastAskedQuestionTick >= s.QuestionCooldownTicks;
    }

    public static void MarkAsked(string botName, string text, long nowTick, string context = "")
    {
        var s = Get(botName);
        s.PendingQuestion = new PendingQuestion { Text = text, AskedAtTick = nowTick, Context = context };
        s.LastAskedQuestionTick = nowTick;
    }

    /// <summary>Игрок ответил на вопрос. Сбрасывает cooldown (п.7 из ТЗ).</summary>
    public static bool TryAcceptAnswer(string botName, string fromPlayer, string text, long nowTick)
    {
        var s = Get(botName);
        if (s.PendingQuestion == null) return false;
        if (nowTick - s.PendingQuestion.AskedAtTick > s.PendingQuestion.TimeoutTicks)
        {
            s.PendingQuestion = null;
            return false;
        }
        s.PendingQuestion.Answer = text;
        s.PendingQuestion.AnsweredAtTick = nowTick;
        s.LastAnswerText = text;
        s.LastAnswerFrom = fromPlayer;
        s.LastAnswerTick = nowTick;
        s.LastAskedQuestionTick = 0;           // <-- сброс кулдауна после ответа
        s.PendingQuestion = null;
        return true;
    }

    private static string Sanitize(string name)
    {
        var sb = new StringBuilder();
        foreach (var c in name)
            sb.Append(char.IsLetterOrDigit(c) || c == ' ' || c == '_' || c == '-' ? c : '_');
        return sb.ToString().Trim();
    }
}
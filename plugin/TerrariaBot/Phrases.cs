using System;
using System.Collections.Generic;
using System.Text;

namespace FakePlayer;

/// Примечание.
/// Библиотека готовых фраз (п.7 ТЗ: бот отвечает без задержек, LLM выбирает индекс).
/// Плейсхолдеры: {biome}, {layer}, {enemy}, {ore}, {goal}, {stage}, {task}.
/// Примечание.
internal static class Phrases
{
    internal static readonly Dictionary<string, string[]> Data = new(StringComparer.OrdinalIgnoreCase)
    {
        ["need_help"] = new[]
        {
            "Помогите, я в {biome}.",
            "Тут {enemy}, не справляюсь!",
            "Нужна помощь, {biome}.",
        },
        ["found_ore"] = new[]
        {
            "Нашёл {ore}!",
            "Тут {ore}, копаю.",
            "О, {ore} — забираю.",
        },
        ["ask_biome"] = new[]
        {
            "Кто-нибудь знает, где {biome_query}?",
            "Мне нужен {biome_query}, не подскажете?",
            "Где тут {biome_query}?",
        },
        ["defer"] = new[]
        {
            "Сейчас {goal}, потом иду.",
            "Щас добуду {goal} и приду.",
            "Секунду, {goal} — и к тебе.",
        },
        ["stage_report"] = new[]
        {
            "Сейчас стадия {stage}: {task}.",
            "Занимаюсь: {task}.",
        },
        ["greet"] = new[]
        {
            "Привет!",
            "Здарова!",
        },
        ["dont_know"] = new[]
        {
            "Не знаю.",
            "Без понятия.",
            "Хм, не уверен.",
        },
        ["ok"] = new[]
        {
            "Ок.",
            "Понял.",
            "Сделаю.",
        },
    };

    /// <summary>Разбор ключа "category:index" (или просто "category" → index 0).</summary>
    internal static (string category, int idx, string[] lines) Lookup(string key)
    {
        var parts = (key ?? "").Split(':', 2);
        var cat = parts[0].Trim();
        int idx = 0;
        if (parts.Length > 1 && int.TryParse(parts[1].Trim(), out var parsed)) idx = parsed;
        if (Data.TryGetValue(cat, out var lines))
            return (cat, Math.Clamp(idx, 0, lines.Length - 1), lines);
        return (cat, 0, Array.Empty<string>());
    }

    /// <summary>Подставить значения из снапшота и extraArg.</summary>
    internal static string Fill(string template, WorldSnapshot snap, string? extraArg = null)
    {
        if (string.IsNullOrEmpty(template)) return "";
        var sb = new StringBuilder(template);
        sb.Replace("{biome}", snap.Biome);
        sb.Replace("{layer}", snap.Layer);
        sb.Replace("{enemy}", snap.NearbyEnemies.Count > 0 ? snap.NearbyEnemies[0].Name : "мобы");
        sb.Replace("{ore}", string.IsNullOrEmpty(extraArg) ? "руда" : extraArg);
        sb.Replace("{biome_query}", string.IsNullOrEmpty(extraArg) ? "биом" : extraArg);
        sb.Replace("{goal}", string.IsNullOrEmpty(snap.CurrentGoal) ? "дело" : snap.CurrentGoal);
        sb.Replace("{stage}", snap.CurrentStage);
        sb.Replace("{task}", string.IsNullOrEmpty(snap.CurrentGoal) ? "разведка" : snap.CurrentGoal);
        return sb.ToString();
    }
}
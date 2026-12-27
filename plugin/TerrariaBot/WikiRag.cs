using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using TShockAPI;
using static FakePlayer.Plugin;

namespace FakePlayer;

/// Примечание.
/// Задача 6d: RAG по вики Terraria. Индекс — <c>tshock/TerrariaBot/wiki/*_chunks.jsonl</c>
/// (собирается scripts/build-wiki.py: чанки 300–500 токенов, en = terraria.wiki.gg, ru = русская вики).
/// Поиск — BM25 по словам (без внешних зависимостей и без ML-рантайма в C#);
/// мультиязычный запрос ищет и по ru-, и по en-чанкам одновременно.
/// Примечание.
internal static class WikiRag
{
    private sealed class Chunk
    {
        public int Id;
        public string Title = "";
        public string Text = "";
        public int Len;
        public Dictionary<string, int> Tf = new();
    }

    private static List<Chunk>? _chunks;
    private static Dictionary<string, List<int>> _postings = new();
    private static double _avgLen = 1;
    private static long _stamp = -1;
    private static readonly object Gate = new();

    // ≤ 800 токенов контекста: для смеси ru/en ~1600 символов ≈ 500–600 токенов
    internal const int MaxContextChars = 1600;
    private const float MinScore = 0.8f;

    internal static string Dir => Path.Combine(TShock.SavePath, PluginName, "wiki");

    internal static void Reset()
    {
        lock (Gate) { _chunks = null; _postings = new(); _avgLen = 1; _stamp = -1; }
    }

    internal static bool Loaded => _chunks != null && _chunks.Count > 0;

    internal static int ChunkCount => _chunks?.Count ?? 0;

    private static string[] Files()
    {
        try
        {
            if (!Directory.Exists(Dir)) return Array.Empty<string>();
            return Directory.GetFiles(Dir, "*_chunks.jsonl").OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToArray();
        }
        catch { return Array.Empty<string>(); }
    }

    private static long Stamp()
    {
        try
        {
            long s = 0;
            foreach (var f in Files()) s += new FileInfo(f).Length;
            return s;
        }
        catch { return 0; }
    }

    private static readonly HashSet<string> Stop = new(StringComparer.Ordinal)
    {
        "the","and","for","with","that","this","from","are","was","you","your","not","can","will","has","have","but","its","into","than","then","they","them","their",
        "как","что","где","для","или","это","этот","эта","эти","его","она","они","оно","при","без","над","под","про","все","всё","ещё","еще","уже","так","там","тут","был","была","были","быть","есть","нет","мне","меня","тебя","тебе","наш","ваш","свой","свои","чтобы","если","когда","потом","можно","нужно","надо","очень","только","также","после","через","между","перед","около","более","менее","какой","какая","какие","кого","чего","чем","кто","сколько","почему","зачем","куда","откуда","ли","же","бы","не","ни","на","по","из","от","до","за","со","ко","во","об","о","а","и","в","с","к","у","я","мы","вы","он"
    };

    private static List<string> Tokenize(string s)
    {
        var res = new List<string>();
        foreach (Match m in Regex.Matches(s.ToLowerInvariant(), @"[\p{L}\p{N}]+"))
        {
            var t = m.Value;
            if (t.Length < 2) continue;
            if (Stop.Contains(t)) continue;
            t = Stem(t);
            if (t.Length < 2) continue;
            res.Add(t);
        }
        return res;
    }

    /// <summary>Очень лёгкий стеммер: отсечение частых окончаний (ru/en), без словарей.</summary>
    private static string Stem(string t)
    {
        if (t.Length <= 4) return t;
        string[] ruEnds = { "иями","ями","ами","ого","его","ому","ему","ыми","ими","ской","цкой","ов","ев","ей","ой","ый","ий","ая","яя","ое","ее","ые","ие","ую","юю","ам","ям","ах","ях","ом","ем","у","ю","а","я","о","е","ы","и","ь" };
        foreach (var e in ruEnds)
            if (t.Length - e.Length >= 3 && t.EndsWith(e, StringComparison.Ordinal)) return t[..^e.Length];
        if (t.EndsWith("ies", StringComparison.Ordinal) && t.Length > 5) return t[..^3] + "y";
        string[] enEnds = { "ing", "ed", "es", "s" };
        foreach (var e in enEnds)
            if (t.Length - e.Length >= 3 && t.EndsWith(e, StringComparison.Ordinal)) return t[..^e.Length];
        return t;
    }

    internal static void EnsureLoaded()
    {
        long st = Stamp();
        if (_chunks != null && _chunks.Count > 0 && _stamp == st) return;
        lock (Gate)
        {
            st = Stamp();
            if (_chunks != null && _chunks.Count > 0 && _stamp == st) return;
            var chunks = new List<Chunk>();
            var post = new Dictionary<string, List<int>>(StringComparer.Ordinal);
            foreach (var f in Files())
            {
                try
                {
                    int added = 0;
                    foreach (var line in File.ReadLines(f))
                    {
                        if (line.Length < 40) continue;
                        JObject jo;
                        try { jo = JObject.Parse(line); } catch { continue; }
                        string text = jo["text"]?.ToString() ?? "";
                        if (text.Length < 30) continue;
                        var ch = new Chunk { Id = chunks.Count, Title = jo["title"]?.ToString() ?? "", Text = text };
                        var toks = Tokenize(text);
                        if (toks.Count == 0) continue;
                        ch.Len = toks.Count;
                        foreach (var t in toks)
                            ch.Tf[t] = ch.Tf.TryGetValue(t, out int freq) ? freq + 1 : 1;
                        int idx = chunks.Count;
                        foreach (var t in ch.Tf.Keys)
                        {
                            if (!post.TryGetValue(t, out var l)) post[t] = l = new List<int>();
                            l.Add(idx);
                        }
                        chunks.Add(ch);
                        added++;
                    }
                    Plugin.Log($"[wiki] loaded {Path.GetFileName(f)}: chunks={added}");
                }
                catch (Exception ex) { Plugin.LogError($"[wiki] read {Path.GetFileName(f)} failed", ex); }
            }
            _chunks = chunks;
            _postings = post;
            _avgLen = chunks.Count > 0 ? chunks.Average(c => (double)c.Len) : 1;
            _stamp = st;
            if (chunks.Count > 0) Plugin.Log($"[wiki] index ready: chunks={chunks.Count} terms={post.Count} dir='{Dir}'");
        }
    }

    /// <summary>Top-K релевантных чанков (BM25). Возвращает контекст для промпта (≤ MaxContextChars) или "".</summary>
    internal static string Search(string? query, int topK = 5)
    {
        if (string.IsNullOrWhiteSpace(query)) return "";
        EnsureLoaded();
        var chunks = _chunks;
        if (chunks == null || chunks.Count == 0) return "";

        var qtoks = Tokenize(query);
        if (qtoks.Count == 0) return "";
        var qtf = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var t in qtoks) qtf[t] = qtf.TryGetValue(t, out int qfreq) ? qfreq + 1 : 1;

        int n = chunks.Count;
        var scores = new Dictionary<int, double>();
        foreach (var kv in qtf)
        {
            if (!_postings.TryGetValue(kv.Key, out var list)) continue;
            int df = list.Count;
            double idf = Math.Log(1.0 + (n - df + 0.5) / (df + 0.5));
            double qw = 1.0 + Math.Log(kv.Value);
            const double k1 = 1.5, b = 0.75;
            foreach (int ci in list)
            {
                var c = chunks[ci];
                c.Tf.TryGetValue(kv.Key, out int tf);
                if (tf <= 0) continue;
                double denom = tf + k1 * (1.0 - b + b * c.Len / _avgLen);
                double s = idf * qw * (tf * (k1 + 1.0)) / denom;
                scores[ci] = scores.TryGetValue(ci, out double cur) ? cur + s : s;
            }
        }
        if (scores.Count == 0) return "";

        // Бонус за совпадение с заголовком статьи.
        foreach (var kv in qtf)
        {
            foreach (int ci in scores.Keys.ToList())
            {
                var title = chunks[ci].Title;
                if (title.Length > 0 && title.ToLowerInvariant().Contains(kv.Key, StringComparison.Ordinal))
                    scores[ci] += 1.5;
            }
        }

        var top = scores.Where(kv => kv.Value >= MinScore)
            .OrderByDescending(kv => kv.Value)
            .Take(Math.Max(1, topK))
            .Select(kv => chunks[kv.Key])
            .ToList();
        if (top.Count == 0) return "";

        var sb = new System.Text.StringBuilder();
        foreach (var c in top)
        {
            // не дублируем заголовок в тексте
            string body = c.Text;
            if (body.StartsWith(c.Title + ": ", StringComparison.Ordinal)) body = body[(c.Title.Length + 2)..];
            string piece = $"### {c.Title}\n{body}\n";
            if (sb.Length + piece.Length > MaxContextChars)
            {
                int room = MaxContextChars - sb.Length - 2;   // −2 на "…\n"
                if (room > 120) sb.Append(piece.AsSpan(0, room).ToString()).Append("…\n");
                break;
            }
            sb.Append(piece);
        }

        Plugin.Log($"[wiki] query='{Trim(query, 60)}' tokens={qtoks.Count} hits={top.Count} top='{top[0].Title}' score={scores[top[0].Id]:0.0} chars={sb.Length}");
        return sb.ToString().Trim();
    }

    private static string Trim(string s, int max) => s.Length <= max ? s : s[..max] + "…";
}

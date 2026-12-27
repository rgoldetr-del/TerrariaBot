extern alias TrAlias;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using TShockAPI;
using static FakePlayer.Plugin;

namespace FakePlayer;

internal class Configuration
{
    #region peizhixiangchengyuan
    [JsonProperty("UsageNotes", Order = -100)]
    public List<string> UsageNotes { get; set; } = new List<string>();
    [JsonProperty("UsePoolSock", Order = 0)]
    public bool UsePoolSock { get; set; } = true;
    [JsonProperty("Names", Order = 1)]
    public string Names { get; set; } = "Bot";
    [JsonProperty("AutoRegister", Order = 2)]
    public bool AutoRegister { get; set; } = true;
    [JsonProperty("DefPass", Order = 3)]
    public string DefPass { get; set; } = "botpass";
    [JsonProperty("DefTeam", Order = 4)]
    public int DefTeam { get; set; } = 4;
    [JsonProperty("Version", Order = 5)]
    public string Version { get; set; } = "Terraria329";
    [JsonProperty("ConfigRev", Order = 54)]
    public int ConfigRev { get; set; } = 0;
    [JsonProperty("AutoStart", Order = 55)]
    public bool AutoStart { get; set; } = false;
    [JsonProperty("DebugPackets", Order = 56)]
    public bool DebugPackets { get; set; } = false;
    [JsonProperty("LlmEnabled", Order = 70)]
    public bool LlmEnabled { get; set; } = true;
    [JsonProperty("LlmUrl", Order = 71)]
    public string LlmUrl { get; set; } = "http://127.0.0.1:8080/v1/chat/completions";
    [JsonProperty("LlmModel", Order = 72)]
    public string LlmModel { get; set; } = "bot";
    [JsonProperty("LlmTimeoutMs", Order = 73)]
    public int LlmTimeoutMs { get; set; } = 15000;
    [JsonProperty("LlmMaxTokens", Order = 74)]
    public int LlmMaxTokens { get; set; } = 192;
    [JsonProperty("LlmTemperature", Order = 75)]
    public float LlmTemperature { get; set; } = 0f;
    [JsonProperty("ChatTriggers", Order = 76)]
    public List<string> ChatTriggers { get; set; } = new() { "бот", "bot" };
    [JsonProperty("BridgeReplies", Order = 77)]
    public bool BridgeReplies { get; set; } = true;
    [JsonProperty("AutoStartHold", Order = 78)]
    public bool AutoStartHold { get; set; } = false;
    [JsonProperty("HybridMode", Order = 81)]
    public bool HybridMode { get; set; } = false;
    [JsonProperty("CommandWhitelist", Order = 79)]
    public List<string> CommandWhitelist { get; set; } = new();
    [JsonProperty("CommandCooldownMs", Order = 80)]
    public int CommandCooldownMs { get; set; } = 800;
    [JsonProperty("UpdateTime", Order = 6)]
    public int UpdateTime { get; set; } = 4;
    [JsonProperty("StopDist", Order = 7)]
    public int StopDist { get; set; } = 2;
    [JsonProperty("MoveSpeed", Order = 8)]
    public float MoveSpeed { get; set; } = 12f;  // tiles per second

    [JsonProperty("xundixuyaoshixian", Order = 11)]
    public bool CanSeeNpc { get; set; } = false;
    [JsonProperty("xundijianchabanjing", Order = 12)]
    public int NpcRange { get; set; } = 40;
    [JsonProperty("manyousuijifanweigeshu", Order = 14)]
    public int RoamDist { get; set; } = 500;
    [JsonProperty("manyougongjidiguai", Order = 15)]
    public bool RoamAttack { get; set; } = true;
    [JsonProperty("manyouchuizhibili", Order = 18)]
    public float RoamVert { get; set; } = 0.5f;

    [JsonProperty("paichiguaiwu", Order = 19)]
    public bool RepelNpc { get; set; } = true;
    [JsonProperty("paichiguaiwulidu(xiangsu/zhen)", Order = 20)]
    public float RepelNpcForce { get; set; } = 4f;

    [JsonProperty("gongjijulisuofang", Order = 23)]
    public float AtkDistMul { get; set; } = 0.8f;
    [JsonProperty("yuanchenggongjifanweigeshu", Order = 24)]
    public int RangeRng { get; set; } = 50;

    [JsonProperty("duobidanmukaiguan", Order = 53)]
    public bool DodgeProj { get; set; } = true;
    [JsonProperty("duobidanmujianchabanjing", Order = 54)]
    public float DodgeCheckRadius { get; set; } = 30f;
    [JsonProperty("duobidanmufanwei(ge)", Order = 55)]
    public float DodgeRange { get; set; } = 25f;
    [JsonProperty("duobidanmuyupanzhenshu", Order = 56)]
    public int DodgeLook { get; set; } = 8;
    [JsonProperty("duobidanmulengquezhenshu", Order = 57)]
    public int DodgeCool { get; set; } = 20;
    [JsonProperty("duobidanmupengzhuangxiangkuoda(ge)", Order = 58)]
    public float DgExpand { get; set; } = 4f;
    public int BrainPort { get; set; } = 7778;

    [JsonProperty("jinzhikaojinNPC", Order = 59)]
    public List<int> BlockNpc { get; set; } = new();     // heimingdanNPC ID
    #endregion

    #region yushecanshufangfa

    public void SetDefault()
    {
        UsageNotes ??= new List<string>();
        UsageNotes.Clear();
        UsageNotes.AddRange(
        [
            "=== jiarenchajianshiyongshuoming ===",
            "1.baTrProtocol.dllyujiarenchajianfangServerPluginwenjianjiabingzhongqi" ,
            "2.shiyongzhiling/f re chuangjianyigejiaren",
            "3.yong/f ap me all bazishenzhuangbeifuzhigeijiaren",
            "4.zaiyong/f me all rangsuoyoujiarengensuiziji】",
            "《ruguofaxianjiarenzhanzaiyuandibudong》：",
            "qingshiyongzhilingxiugaijiarenmima:/user password “mingzi” 123456",
            "kenengyouchajianganraozidongzhuce，qingquebaojiarenyuyixiamimayizhi：",
            "tshock/jiarenchajian/jiaren/**.jsonwenjianzhongde【mima】",

        ]);
    }
    #endregion

    #region duquyuchuangjianpeizhiwenjianfangfa
    public static readonly string CfgPath = Path.Combine(TShock.SavePath, PluginName, $"peizhiwenjian.json"); // peizhiwenjianlujing
    public void Write()
    {
        string json = JsonConvert.SerializeObject(this, Formatting.Indented);
        File.WriteAllText(CfgPath, json);
    }
    public static Configuration Read()
    {
        Configuration config;
        if (!File.Exists(CfgPath))
        {
            config = new Configuration();
            config.SetDefault();
        }
        else
        {
            try
            {
                string json = File.ReadAllText(CfgPath);
                config = JsonConvert.DeserializeObject<Configuration>(json)! ?? new Configuration();
            }
            catch (JsonReaderException ex)
            {
                string json = File.ReadAllText(CfgPath);
                string[] lines = json.Split('\n');
                int line = ex.LineNumber;
                int idx = Math.Max(0, Math.Min(line - 2, lines.Length - 1));
                string text = lines[idx].Trim();
                throw new Exception($"weizhi: di {line - 1} xing\n" +
                                    $"neirong: {text ?? string.Empty}\n" +
                                    $"lujing: {FormatPath(ex.Path ?? string.Empty)}", ex);
            }
        }

        // Миграция старого конфига (ConfigRev < 3): по ТЗ бот входит только через /bot add,
        // а не автостартом; hold-по-умолчанию тоже выключаем.
        // rev 2 успел сохранить AutoStart=true в некоторых установках, поэтому поднимаем порог.
        // ВАЖНО: у отсутствующего в JSON поля остаётся инициализатор свойства, поэтому
        // ConfigRev по умолчанию = 0, а актуальная версия проставляется здесь.
        if (config.ConfigRev < 3)
        {
            config.AutoStart = false;
            config.AutoStartHold = false;
            config.ConfigRev = 3;
        }

        // Чистим дубликаты триггеров чата (старые версии дописывали "бот"/"bot" при каждом запуске).
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var clean = new List<string>();
        foreach (var t in config.ChatTriggers ?? new List<string>())
        {
            var trig = (t ?? "").Trim();
            if (trig.Length == 0 || !seen.Add(trig)) continue;
            clean.Add(trig);
        }
        if (clean.Count == 0) { clean.Add("бот"); clean.Add("bot"); }
        config.ChatTriggers = clean;
        return config;
    }

    public static string FormatPath(string path)
    {
        if (string.IsNullOrEmpty(path))
            return path;

        // shiyongzhengzebiaodashipipei "[shuzi]"
        return Regex.Replace(path, @"\[(\d+)\]", match =>
        {
            int index = int.Parse(match.Groups[1].Value);
            return $":di{index + 1}xiang";
        });
    }
    #endregion
}
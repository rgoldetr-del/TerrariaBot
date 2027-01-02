extern alias TrAlias;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using TShockAPI;
using static FakePlayer.Plugin;

namespace FakePlayer;

internal class Configuration
{
    #region Примечание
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
    public bool HybridMode { get; set; } = true;
    [JsonProperty("UseGenuineClient", Order = 82)]
    public bool UseGenuineClient { get; set; } = true;
    [JsonProperty("GenuineClientLauncherPath", Order = 83)]
    public string GenuineClientLauncherPath { get; set; } = "";
    [JsonProperty("GenuineClientGameDirectory", Order = 84)]
    public string GenuineClientGameDirectory { get; set; } = "";
    [JsonProperty("DevelopmentPercent", Order = 85)]
    public int DevelopmentPercent { get; set; } = 100;
    [JsonProperty("OracleMode", Order = 86)]
    public bool OracleMode { get; set; } = false;
    [JsonProperty("OraclePipeName", Order = 87)]
    public string OraclePipeName { get; set; } = "TerrariaBotEngineOracle";
    [JsonProperty("OracleWorldName", Order = 88)]
    public string OracleWorldName { get; set; } = "TerrariaBotOracle";
    [JsonProperty("CommandWhitelist", Order = 79)]
    public List<string> CommandWhitelist { get; set; } = new();
    [JsonProperty("CommandCooldownMs", Order = 80)]
    public int CommandCooldownMs { get; set; } = 800;
    [JsonProperty("UpdateTime", Order = 6)]
    public int UpdateTime { get; set; } = 4;
    [JsonProperty("StopDist", Order = 7)]
    public int StopDist { get; set; } = 2;
    [JsonProperty("MoveSpeed", Order = 8)]
    public float MoveSpeed { get; set; } = 12f;  // Примечание.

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
    public List<int> BlockNpc { get; set; } = new();     // Примечание.
    #endregion

    #region Примечание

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
            "GenuineClient: UseGenuineClient=true, set genuine ClientLauncher path and a separate writable Terraria game copy. Initial runtime supports one client.",

        ]);
    }
    #endregion

    #region Примечание
    public static readonly string CfgPath = Path.Combine(TShock.SavePath, PluginName, $"peizhiwenjian.json"); // Примечание.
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

        config.NormalizeValues();
        return config;
    }

    private void NormalizeValues()
    {
        bool changed = false;

        // The only supported runtime is a genuine Terraria desktop client.
        // Keep legacy JSON keys for migration compatibility, but never permit the
        // old BotClient simulator or non-client body to be selected by config.
        if (!UseGenuineClient || !HybridMode)
        {
            UseGenuineClient = true;
            HybridMode = true;
            changed = true;
            TShock.Log.ConsoleInfo($"[{PluginName}] migrated to genuine Terraria client mode; legacy simulated BotClient mode is disabled");
        }

        int ClampInt(int value, int min, int max, string key)
        {
            int normalized = Math.Clamp(value, min, max);
            if (normalized != value)
            {
                TShock.Log.ConsoleError($"[{PluginName}] invalid {key}={value}; clamped to {normalized}");
                changed = true;
            }
            return normalized;
        }

        float ClampFloat(float value, float min, float max, string key)
        {
            float normalized = float.IsFinite(value) ? Math.Clamp(value, min, max) : min;
            if (!normalized.Equals(value))
            {
                TShock.Log.ConsoleError($"[{PluginName}] invalid {key}={value}; clamped to {normalized}");
                changed = true;
            }
            return normalized;
        }

        if (string.IsNullOrWhiteSpace(Names))
        {
            Names = "Bot";
            changed = true;
        }
        else
        {
            string normalized = Names.Trim();
            if (normalized != Names)
            {
                Names = normalized;
                changed = true;
            }
        }

        if (string.IsNullOrWhiteSpace(DefPass))
        {
            DefPass = "botpass";
            changed = true;
        }
        if (string.IsNullOrWhiteSpace(Version))
        {
            Version = "Terraria329";
            changed = true;
        }

        if (string.IsNullOrWhiteSpace(OraclePipeName) ||
            !Regex.IsMatch(OraclePipeName, @"\A[A-Za-z0-9_.-]{1,200}\z"))
        {
            OraclePipeName = "TerrariaBotEngineOracle";
            changed = true;
        }
        if (string.IsNullOrWhiteSpace(OracleWorldName))
        {
            OracleWorldName = "TerrariaBotOracle";
            changed = true;
        }
        else
        {
            string normalizedWorldName = OracleWorldName.Trim();
            if (normalizedWorldName.Length > 64)
                normalizedWorldName = normalizedWorldName[..64];
            if (normalizedWorldName != OracleWorldName)
            {
                OracleWorldName = normalizedWorldName;
                changed = true;
            }
        }

        BrainPort = ClampInt(BrainPort, 1024, 65535, nameof(BrainPort));
        DefTeam = ClampInt(DefTeam, 0, 5, nameof(DefTeam));
        LlmTimeoutMs = ClampInt(LlmTimeoutMs, 1000, 120000, nameof(LlmTimeoutMs));
        LlmMaxTokens = ClampInt(LlmMaxTokens, 16, 4096, nameof(LlmMaxTokens));
        CommandCooldownMs = ClampInt(CommandCooldownMs, 100, 60000, nameof(CommandCooldownMs));
        DevelopmentPercent = ClampInt(DevelopmentPercent, 0, 100, nameof(DevelopmentPercent));
        UpdateTime = ClampInt(UpdateTime, 1, 60, nameof(UpdateTime));
        StopDist = ClampInt(StopDist, 1, 20, nameof(StopDist));
        NpcRange = ClampInt(NpcRange, 1, 200, nameof(NpcRange));
        RoamDist = ClampInt(RoamDist, 10, 5000, nameof(RoamDist));
        RangeRng = ClampInt(RangeRng, 1, 1000, nameof(RangeRng));
        DodgeLook = ClampInt(DodgeLook, 1, 60, nameof(DodgeLook));
        DodgeCool = ClampInt(DodgeCool, 1, 600, nameof(DodgeCool));

        MoveSpeed = ClampFloat(MoveSpeed, 0.1f, 20f, nameof(MoveSpeed));
        LlmTemperature = ClampFloat(LlmTemperature, 0f, 2f, nameof(LlmTemperature));
        RoamVert = ClampFloat(RoamVert, 0f, 1f, nameof(RoamVert));
        AtkDistMul = ClampFloat(AtkDistMul, 0.1f, 2f, nameof(AtkDistMul));
        DodgeCheckRadius = ClampFloat(DodgeCheckRadius, 1f, 200f, nameof(DodgeCheckRadius));
        DodgeRange = ClampFloat(DodgeRange, 1f, 200f, nameof(DodgeRange));
        DgExpand = ClampFloat(DgExpand, 0f, 30f, nameof(DgExpand));

        if (!Uri.TryCreate(LlmUrl, UriKind.Absolute, out var llmUri) ||
            (llmUri.Scheme != Uri.UriSchemeHttp && llmUri.Scheme != Uri.UriSchemeHttps))
        {
            TShock.Log.ConsoleError($"[{PluginName}] invalid LlmUrl; using the default endpoint and disabling LLM until configured");
            LlmUrl = "http://127.0.0.1:8080/v1/chat/completions";
            LlmEnabled = false;
            changed = true;
        }

        ChatTriggers ??= new List<string>();
        CommandWhitelist ??= new List<string>();
        UsageNotes ??= new List<string>();
        BlockNpc ??= new List<int>();
        BlockNpc = BlockNpc.Where(id => id >= 0).Distinct().ToList();

        if (changed)
            TShock.Log.ConsoleInfo($"[{PluginName}] configuration values normalized");
    }

    public static string FormatPath(string path)
    {
        if (string.IsNullOrEmpty(path))
            return path;

        // Примечание.
        return Regex.Replace(path, @"\[(\d+)\]", match =>
        {
            int index = int.Parse(match.Groups[1].Value);
            return $":di{index + 1}xiang";
        });
    }
    #endregion
}

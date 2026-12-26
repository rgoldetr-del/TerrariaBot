extern alias TrAlias;
using System.Security.AccessControl;
using Newtonsoft.Json;
using Terraria;
using TShockAPI;
using static FakePlayer.Plugin;
using TrColor = TrAlias.Microsoft.Xna.Framework.Color;

namespace FakePlayer;

public class FInfo
{
    [JsonProperty("mingzi", Order = 0)]
    public string Name { get; set; } = string.Empty;
    [JsonProperty("mima", Order = 1)]
    public string Password { get; set; } = Config.DefPass;
    public string UUID { get; set; } = Guid.NewGuid().ToString();
    [JsonProperty("nandu", Order = 2)]
    public byte Difficulty { get; set; } = 0;      // 0:ruanhe,1:zhonghe,2:yinghe,3:lvtu
    [JsonProperty("duiwu", Order = 3)]
    public byte Team { get; set; } = 4;  // 0:wu, 1:hong, 2:lv, 3:lan, 4:huang, 5:fen
    [JsonProperty("ewaishipinlan", Order = 5)]
    public bool ExtraAccessory { get; set; } = true;
    [JsonProperty("shiyongshengwuqunluohuoba", Order = 6)]
    public bool UsingBiomeTorches { get; set; } = true;
    [JsonProperty("kuailehuobashijian", Order = 7)]
    public bool HappyFunTorchTime { get; set; } = true;
    [JsonProperty("jiesuoshengwuqunluohuoba", Order = 8)]
    public bool UnlockedBiomeTorches { get; set; } = true;
    [JsonProperty("jiesuochaojikuangche", Order = 9)]
    public bool UnlockedSuperCart { get; set; } = true;
    [JsonProperty("qiyongchaojikuangche", Order = 10)]
    public bool EnabledSuperCart { get; set; } = true;
    [JsonProperty("yuyinbianti", Order = 11)]
    public byte VoiceVariant { get; set; } = 1;
    [JsonProperty("yuyinyingao", Order = 12)]
    public float VoicePitchOffset { get; set; } = 0f;
    [JsonProperty("pifu", Order = 13)]
    public byte SkinVariant { get; set; }
    [JsonProperty("toufa", Order = 14)]
    public byte Hair { get; set; }
    [JsonProperty("ranfa", Order = 15)]
    public byte HairDye { get; set; }
    [JsonProperty("yincangshezhi", Order = 16)]
    public byte HideMisc { get; set; }
    [JsonProperty("toufayanse", Order = 17)]
    public TrColor HairColor { get; set; }
    [JsonProperty("pifuyanse", Order = 18)]
    public TrColor SkinColor { get; set; }
    [JsonProperty("yanjingyanse", Order = 19)]
    public TrColor EyeColor { get; set; }
    [JsonProperty("shangyiyanse", Order = 20)]
    public TrColor ShirtColor { get; set; }
    [JsonProperty("neiyiyanse", Order = 21)]
    public TrColor UnderShirtColor { get; set; }
    [JsonProperty("kuziyanse", Order = 22)]
    public TrColor PantsColor { get; set; }
    [JsonProperty("xieziyanse", Order = 23)]
    public TrColor ShoeColor { get; set; }
    /// <summary>6c: роль закреплена вручную (/bt equip) — сохраняется при реконнекте и не перезаписывается OnNpcKilled.</summary>
    [JsonProperty("RoleLocked", Order = 24)]
    public bool RoleLocked { get; set; }
    [JsonProperty("RoleTier", Order = 25)]
    public int RoleTier { get; set; } = -1;

    /// <summary>Скопировать внешность (причёску, цвета, стиль) из реального игрока — бот-копия игрока (п.3 ТЗ).</summary>
    public void CopyLookFrom(Player p)
    {
        if (p == null) return;
        Hair = (byte)Math.Clamp(p.hair, 0, 255);
        HairDye = p.hairDye;
        SkinVariant = (byte)Math.Clamp(p.skinVariant, 0, 255);
        VoiceVariant = (byte)Math.Clamp(p.voiceVariant, 0, 255);
        HideMisc = (byte)p.hideMisc;
        HairColor = ToTr(p.hairColor);
        SkinColor = ToTr(p.skinColor);
        EyeColor = ToTr(p.eyeColor);
        ShirtColor = ToTr(p.shirtColor);
        UnderShirtColor = ToTr(p.underShirtColor);
        PantsColor = ToTr(p.pantsColor);
        ShoeColor = ToTr(p.shoeColor);
    }

    private static TrColor ToTr(Microsoft.Xna.Framework.Color c) => new() { R = c.R, G = c.G, B = c.B, A = c.A };

    public void SetRandom(int idx,string? name = null)
    {
        Name = string.IsNullOrEmpty(name) ? $"{Config.Names} {idx:D5}" : name;
        Hair = (byte)Main.rand.Next(1, 134);
        HairDye = (byte)Main.rand.Next(0, 32);
        SkinVariant = (byte)Main.rand.Next(0, 10);
        VoiceVariant = (byte)Main.rand.Next(1, 5);
        VoicePitchOffset = (float)(Main.rand.NextDouble() * 2 - 1);
        byte r = (byte)Main.rand.Next(180, 255);
        byte g = (byte)Main.rand.Next(180, 255);
        byte b = (byte)Main.rand.Next(180, 255);
        var randCol = new TrColor { R = r, G = g, B = b, A = 255 };
        HairColor = randCol;
        SkinColor = randCol;
        EyeColor = randCol;
        ShirtColor = randCol;
        UnderShirtColor = randCol;
        PantsColor = randCol;
        ShoeColor = randCol;

        // qitamorenzhi: случайный пароль на каждого нового бота
        Password = DummyInfo.GeneratePassword();
        UUID = Guid.NewGuid().ToString();
        Difficulty = 0;
        ExtraAccessory = true;
        UsingBiomeTorches = true;
        HappyFunTorchTime = true;
        UnlockedBiomeTorches = true;
        UnlockedSuperCart = true;
        EnabledSuperCart = true;
        HideMisc = 0;
    }
}

internal class DummyInfo
{
    /// <summary>Случайный пароль бота (32 hex-символа, криптостойкий генератор).</summary>
    internal static string GeneratePassword() =>
        Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));

    #region chuangjianmulu
    private static readonly string DummyDir = Path.Combine(TShock.SavePath, PluginName, "jiaren");
    public static string GetPath(string name) => Path.Combine(DummyDir, $"{name}.json");
    public static void Init()
    {
        if (!Directory.Exists(DummyDir))
            Directory.CreateDirectory(DummyDir);
    }
    #endregion

    #region baocunwaimaomuban
    public static bool Save(FInfo data)
    {
        try
        {
            Init();
            string json = JsonConvert.SerializeObject(data, Formatting.Indented);
            File.WriteAllText(GetPath(data.Name), json);
            return true;
        }
        catch (Exception ex)
        {
            TShock.Log.ConsoleError($"baocunjiarenpeizhishibai: {ex.Message}");
            return false;
        }
    }
    #endregion

    #region baocunsuoyou
    public static void SaveAll()
    {
        var infos = LoadAll();
        foreach (var info in infos)
            Save(info);
    }
    #endregion

    #region duquzhidingjiarenwaimaomuban
    public static FInfo? Load(string name)
    {
        string path = GetPath(name);
        if (!File.Exists(path)) return null;
        try
        {
            string json = File.ReadAllText(path);
            return JsonConvert.DeserializeObject<FInfo>(json);
        }
        catch (Exception ex)
        {
            TShock.Log.ConsoleError($"jiazaijiarenpeizhishibai: {ex.Message}");
            return null;
        }
    }
    #endregion

    #region shanchuzhidingwaimaojiarenmuban
    public static bool Delete(string name)
    {
        string path = GetPath(name);
        if (!File.Exists(path)) return false;
        try { File.Delete(path); return true; }
        catch { return false; }
    }
    #endregion

    #region duququanbujiarenwaimaomubanfangfa
    public static List<FInfo> LoadAll()
    {
        Init();
        var files = Directory.GetFiles(DummyDir, "*.json");
        var list = new List<FInfo>();
        foreach (var f in files)
        {
            try
            {
                string json = File.ReadAllText(f);
                var info = JsonConvert.DeserializeObject<FInfo>(json);
                if (info != null) list.Add(info);
            }
            catch (Exception ex)
            {
                TShock.Log.ConsoleError($"jiazaijiarenwenjianshibai: {f} - {ex.Message}");
            }
        }
        return list;
    }
    #endregion

    #region shezhimorenfangfa
    public static void SetDefault()
    {
        Init();

        // ruguomuluweikong，shengcheng5gesuijijiaren
        if (Directory.GetFiles(DummyDir, "*.json").Length == 0)
        {
            for (int i = 0; i < 5; i++)
            {
                var info = new FInfo();
                info.Team = 4;
                info.SetRandom(i + 1);
                Save(info);
            }
        }
    }
    #endregion
}
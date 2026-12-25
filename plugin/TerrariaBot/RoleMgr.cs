using Newtonsoft.Json;
using Terraria.ID;
using TerrariaApi.Server;
using TShockAPI;
using static FakePlayer.Plugin;

namespace FakePlayer;

#region juesewenjianwupin
public class FakeRole
{
    [JsonProperty("jinducankao", Order = -100)]
    public List<string> Reference { get; set; } = new List<string>();
    [JsonProperty("jieduanzhi", Order = 0)]   // shuzhiyuedayuegaoji，rouqian<rouhou<huahoudeng
    public int Tier { get; set; } = -1;
    [JsonProperty("jinduxianzhi", Order = 1)]
    public List<string> Limit { get; set; } = new();
    [JsonProperty("wupinshuzu", Order = 2)]
    public NetItem[] Items { get; set; } = new NetItem[99];
}
#endregion

internal static class RoleMgr
{
    #region chuangjianmulu
    private static readonly string RoleDir = Path.Combine(TShock.SavePath, PluginName, "juesemuban");
    public static string GetPath(string name) => Path.Combine(RoleDir, $"{name}.json");
    public static void Init()
    {
        if (!Directory.Exists(RoleDir))
            Directory.CreateDirectory(RoleDir);
    }
    #endregion

    #region baocunjuesewenjian
    public static bool Save(string name, FakeRole data)
    {
        try
        {
            Init();
            data.Reference.Clear();
            data.Reference =
            [ 
                "0 wu | 1 keyan | 2 shiwang | 3 shitun | 4 kenao | 5 shitunhuokenao | 6 julu | 7 fengwang | 8 kulouwangqian | 9 kulouwanghou",
                "10 rouqian | 11 rouhou | 12 huimiezhe | 13 shuangzimoyan | 14 jixiekulouwang | 15 shihua | 16 shijuren | 17 shihou | 18 guangnv | 19 zhusha",
                "20 baiyue | 21 yuezong | 22 aimu | 23 nanguawang | 24 jianjiaoguai | 25 bingxuenvwang | 26 shengdantanke | 27 huoxingfeidie | 28 xiaochou",
                "29 riyaozhu | 30 xingxuanzhu | 31 xingyunzhu | 32 xingchenzhu | 33 yiwanghou | 34 sanwanghou | 35 yizhuhou | 36 sizhuhou",
                "37 gebulin | 38 haidao | 39 shuangyue | 40 xueyue | 41 yutian | 42 baitian | 43 yewan | 44 dafengtian | 45 wanshengjie | 46 shengdanjie | 47 paidui",
                "48 jiuriyi | 49 jiurier | 50 jiurisan | 51 zuijiuzhongzi | 52 shizhounian | 53 ftwzhongzi | 54 mifengzhongzi | 55 jihuangzhongzi",
                "56 diandaozhongzi | 57 xianjingzhongzi | 58 tiandingzhongzi",
                "59 senlin | 60 conglin | 61 shamo | 62 xueyuan | 63 dongxue | 64 haiyang | 65 dibiao | 66 taikong | 67 diyu | 68 shensheng | 69 mogu",
                "70 fuhua | 71 xinghong | 72 xiee | 73 dilao | 74 mudi | 75 fengchao | 76 shenmiao | 77 shachenbao | 78 tiankong | 79 weiguang",
                "80 manyue | 81 kuituyue | 82 xiaxianyue | 83 canyue | 84 xinyue | 85 emeiyue | 86 shangxianyue | 87 yingtuyue",
                "jieduanzhi:yuedayuegaoji,huahou80>rouhou79>kulouwang78,quebaobuhuibeidijijuesefugaigaojijuese",
                "ketongguo/f sv jueseming jiangzijidangqianbeibaobaocunweijuesewenjian",
            ];

            string json = JsonConvert.SerializeObject(data, Formatting.Indented);
            File.WriteAllText(GetPath(name), json);
            return true;
        }
        catch (Exception ex)
        {
            TShock.Log.ConsoleError($"baocunjuesemubanshibai: {ex.Message}");
            return false;
        }
    }
    #endregion

    #region baocunsuoyouwenjian
    public static void SaveAll()
    {
        foreach (var name in ListNames())
        {
            var role = Load(name);
            if (role != null)
            {
                Save(name, role);
            }
        }
    }
    #endregion

    #region duqujuesewenjian
    public static FakeRole? Load(string name)
    {
        string path = GetPath(name);
        if (!File.Exists(path)) return null;
        try
        {
            string json = File.ReadAllText(path);
            return JsonConvert.DeserializeObject<FakeRole>(json);
        }
        catch (Exception ex)
        {
            TShock.Log.ConsoleError($"jiazaijuesemubanshibai: {ex.Message}");
            return null;
        }
    }
    #endregion

    #region shanchujuesewenjian
    public static bool Delete(string name)
    {
        string path = GetPath(name);
        if (!File.Exists(path)) return false;
        try { File.Delete(path); return true; }
        catch { return false; }
    }
    #endregion

    #region liechujuesewenjian
    public static List<string> ListNames()
    {
        Init();
        var files = Directory.GetFiles(RoleDir, "*.json");
        var names = new List<string>();
        foreach (var f in files)
            names.Add(Path.GetFileNameWithoutExtension(f));
        return names;
    }
    #endregion

    #region chuangjianyushemuban（shiyongyuanbancaowei）
    public static void SetDefaultRoles()
    {
        if (Directory.GetFiles(RoleDir, "*.json").Length > 0) return;

        void Put(NetItem[] items, int slot, int type, int stack = 1, byte prefix = 0, bool favorited = false)
        {
            if (slot >= 0 && slot < items.Length)
                items[slot] = new NetItem(type, stack, prefix, favorited);
        }

        // morenmuban（tongyong）
        // 6c: Tier=-1 у всех дефолтных шаблонов — они только для ручного /bt equip и не применяются
        // авто-выбором в OnNpcKilled (иначе любой убитый босс затирал бы инвентарь бота шаблоном).
        // Авто-роли: /f sv <имя> <tier> (см. docs/RUNBOOK.md).
        var def = new FakeRole();
        Put(def.Items, PlayerItemSlotID.Inventory0, ItemID.CopperShortsword);
        Put(def.Items, PlayerItemSlotID.Inventory0 + 1, ItemID.CopperPickaxe);
        Put(def.Items, PlayerItemSlotID.Inventory0 + 2, ItemID.CopperAxe);
        Put(def.Items, PlayerItemSlotID.Inventory0 + 3, ItemID.WoodenHammer);
        Put(def.Items, PlayerItemSlotID.Inventory0 + 4, ItemID.WoodPlatform, 999);
        Put(def.Items, PlayerItemSlotID.Inventory0 + 5, ItemID.Wood, 999);
        Put(def.Items, PlayerItemSlotID.Inventory0 + 6, ItemID.WoodWall, 999);
        Put(def.Items, PlayerItemSlotID.Inventory0 + 7, ItemID.MinecartTrack, 999);
        Put(def.Items, PlayerItemSlotID.Inventory0 + 8, ItemID.Rope, 999);
        Put(def.Items, PlayerItemSlotID.Inventory0 + 9, ItemID.Torch, 999);
        Put(def.Items, PlayerItemSlotID.Inventory0 + 10, ItemID.Glowstick, 999);
        Put(def.Items, PlayerItemSlotID.Inventory0 + 11, ItemID.Bomb, 9999);
        Put(def.Items, PlayerItemSlotID.Inventory0 + 12, ItemID.Acorn, 999);
        Put(def.Items, PlayerItemSlotID.Armor0, ItemID.RobotMask);
        Put(def.Items, PlayerItemSlotID.Armor0 + 1, ItemID.RobotShirt);
        Put(def.Items, PlayerItemSlotID.Armor0 + 2, ItemID.RobotPants);
        Put(def.Items, PlayerItemSlotID.Armor0 + 3, ItemID.Magiluminescence);
        Save("moren", def);

        // zhanshi
        var war = new FakeRole();
        Put(war.Items, PlayerItemSlotID.Inventory0, ItemID.WoodenSword);
        Put(war.Items, PlayerItemSlotID.Inventory0 + 1, ItemID.CopperPickaxe);
        Put(war.Items, PlayerItemSlotID.Inventory0 + 2, ItemID.CopperAxe);
        Put(war.Items, PlayerItemSlotID.Inventory0 + 3, ItemID.WoodenHammer);
        Put(war.Items, PlayerItemSlotID.Inventory0 + 4, ItemID.WoodPlatform, 999);
        Put(war.Items, PlayerItemSlotID.Inventory0 + 5, ItemID.Wood, 999);
        Put(war.Items, PlayerItemSlotID.Inventory0 + 6, ItemID.WoodWall, 999);
        Put(war.Items, PlayerItemSlotID.Inventory0 + 7, ItemID.MinecartTrack, 999);
        Put(war.Items, PlayerItemSlotID.Inventory0 + 8, ItemID.Rope, 999);
        Put(war.Items, PlayerItemSlotID.Inventory0 + 9, ItemID.Torch, 999);
        Put(war.Items, PlayerItemSlotID.Inventory0 + 10, ItemID.Glowstick, 999);
        Put(war.Items, PlayerItemSlotID.Inventory0 + 11, ItemID.Bomb, 9999);
        Put(war.Items, PlayerItemSlotID.Inventory0 + 12, ItemID.Acorn, 999);
        Put(war.Items, PlayerItemSlotID.Armor0, ItemID.RobotMask);
        Put(war.Items, PlayerItemSlotID.Armor0 + 1, ItemID.RobotShirt);
        Put(war.Items, PlayerItemSlotID.Armor0 + 2, ItemID.RobotPants);
        Put(war.Items, PlayerItemSlotID.Armor0 + 3, ItemID.Magiluminescence);
        Save("zhanshi", war);

        // sheshou
        var rng = new FakeRole();
        Put(rng.Items, PlayerItemSlotID.Inventory0, ItemID.IronBow);
        Put(rng.Items, PlayerItemSlotID.Inventory0 + 1, ItemID.CopperPickaxe);
        Put(rng.Items, PlayerItemSlotID.Inventory0 + 2, ItemID.CopperAxe);
        Put(rng.Items, PlayerItemSlotID.Inventory0 + 3, ItemID.WoodenHammer);
        Put(rng.Items, PlayerItemSlotID.Inventory0 + 4, ItemID.WoodPlatform, 999);
        Put(rng.Items, PlayerItemSlotID.Inventory0 + 5, ItemID.Wood, 999);
        Put(rng.Items, PlayerItemSlotID.Inventory0 + 6, ItemID.WoodWall, 999);
        Put(rng.Items, PlayerItemSlotID.Inventory0 + 7, ItemID.MinecartTrack, 999);
        Put(rng.Items, PlayerItemSlotID.Inventory0 + 8, ItemID.Rope, 999);
        Put(rng.Items, PlayerItemSlotID.Inventory0 + 9, ItemID.Torch, 999);
        Put(rng.Items, PlayerItemSlotID.Inventory0 + 10, ItemID.Glowstick, 999);
        Put(rng.Items, PlayerItemSlotID.Inventory0 + 11, ItemID.Bomb, 9999);
        Put(rng.Items, PlayerItemSlotID.Inventory0 + 12, ItemID.Acorn, 999);
        Put(rng.Items, PlayerItemSlotID.Inventory0 + 54, ItemID.WoodenArrow, 9999);
        Put(rng.Items, PlayerItemSlotID.Armor0, ItemID.RobotMask);
        Put(rng.Items, PlayerItemSlotID.Armor0 + 1, ItemID.RobotShirt);
        Put(rng.Items, PlayerItemSlotID.Armor0 + 2, ItemID.RobotPants);
        Put(rng.Items, PlayerItemSlotID.Armor0 + 3, ItemID.Magiluminescence);
        Save("sheshou", rng);

        // fashi
        var mag = new FakeRole();
        Put(mag.Items, PlayerItemSlotID.Inventory0, ItemID.WandofSparking);
        Put(mag.Items, PlayerItemSlotID.Inventory0 + 1, ItemID.CopperPickaxe);
        Put(mag.Items, PlayerItemSlotID.Inventory0 + 2, ItemID.CopperAxe);
        Put(mag.Items, PlayerItemSlotID.Inventory0 + 3, ItemID.WoodenHammer);
        Put(mag.Items, PlayerItemSlotID.Inventory0 + 4, ItemID.WoodPlatform, 999);
        Put(mag.Items, PlayerItemSlotID.Inventory0 + 5, ItemID.Wood, 999);
        Put(mag.Items, PlayerItemSlotID.Inventory0 + 6, ItemID.WoodWall, 999);
        Put(mag.Items, PlayerItemSlotID.Inventory0 + 7, ItemID.MinecartTrack, 999);
        Put(mag.Items, PlayerItemSlotID.Inventory0 + 8, ItemID.Rope, 999);
        Put(mag.Items, PlayerItemSlotID.Inventory0 + 9, ItemID.Torch, 999);
        Put(mag.Items, PlayerItemSlotID.Inventory0 + 10, ItemID.Glowstick, 999);
        Put(mag.Items, PlayerItemSlotID.Inventory0 + 11, ItemID.Bomb, 9999);
        Put(mag.Items, PlayerItemSlotID.Inventory0 + 12, ItemID.Acorn, 999);
        Put(mag.Items, PlayerItemSlotID.Armor0, ItemID.RobotMask);
        Put(mag.Items, PlayerItemSlotID.Armor0 + 1, ItemID.RobotShirt);
        Put(mag.Items, PlayerItemSlotID.Armor0 + 2, ItemID.RobotPants);
        Put(mag.Items, PlayerItemSlotID.Armor0 + 3, ItemID.Magiluminescence);
        Save("fashi", mag);

        // zhaohuanshi
        var sum = new FakeRole();
        Put(sum.Items, PlayerItemSlotID.Inventory0, ItemID.ThornWhip);
        Put(sum.Items, PlayerItemSlotID.Inventory0 + 1, ItemID.CopperPickaxe);
        Put(sum.Items, PlayerItemSlotID.Inventory0 + 2, ItemID.CopperAxe);
        Put(sum.Items, PlayerItemSlotID.Inventory0 + 3, ItemID.WoodenHammer);
        Put(sum.Items, PlayerItemSlotID.Inventory0 + 4, ItemID.WoodPlatform, 999);
        Put(sum.Items, PlayerItemSlotID.Inventory0 + 5, ItemID.Wood, 999);
        Put(sum.Items, PlayerItemSlotID.Inventory0 + 6, ItemID.WoodWall, 999);
        Put(sum.Items, PlayerItemSlotID.Inventory0 + 7, ItemID.MinecartTrack, 999);
        Put(sum.Items, PlayerItemSlotID.Inventory0 + 8, ItemID.Rope, 999);
        Put(sum.Items, PlayerItemSlotID.Inventory0 + 9, ItemID.Torch, 999);
        Put(sum.Items, PlayerItemSlotID.Inventory0 + 10, ItemID.Glowstick, 999);
        Put(sum.Items, PlayerItemSlotID.Inventory0 + 11, ItemID.Bomb, 9999);
        Put(sum.Items, PlayerItemSlotID.Inventory0 + 12, ItemID.Acorn, 999);
        Put(sum.Items, PlayerItemSlotID.Armor0, ItemID.RobotMask);
        Put(sum.Items, PlayerItemSlotID.Armor0 + 1, ItemID.RobotShirt);
        Put(sum.Items, PlayerItemSlotID.Armor0 + 2, ItemID.RobotPants);
        Put(sum.Items, PlayerItemSlotID.Armor0 + 3, ItemID.Magiluminescence);
        Save("zhaohuan", sum);
    }
    #endregion
}
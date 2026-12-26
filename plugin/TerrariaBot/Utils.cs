using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.GameContent.Events;
using TShockAPI;
using static FakePlayer.Plugin;

namespace FakePlayer;

internal class Utils
{
    #if DEBUG
    public static void Log(string text)
    {
        TSPlayer.All.SendMessage(TextGrad(text),color);
        TShock.Log.ConsoleInfo("{0}", text);  // shiyongzhanweifubimianjiexi
    }
    #endif

    #region genjuzhenshiwanjiafasongxiaoxi
    public static void SendMess(TSPlayer plr, string help)
    {
        if (plr.RealPlayer)
            plr.SendMessage(TextGrad(help), color);
        else
            plr.SendMessage(help, color);
    }
    #endregion

    #region danseyusuijise
    public static Color color => new(240, 250, 150); // naihuangse
    public static Color c2 => new(Main.rand.Next(180, 250), // danxingsuijise
                              Main.rand.Next(180, 250),
                              Main.rand.Next(180, 250));
    #endregion

    #region jianbiansefangfa
    public static string TextGrad(string text, TSPlayer? plr = null)
    {
        if (string.IsNullOrEmpty(text))
            return text;

        // jianchashifouyibaohanyansebiaoqian
        if (text.Contains("[c/") || text.Contains("[i:") || text.Contains("[i/s"))
        {
            // ruguoyouyansebiaoqian，baoliutamenbingchuliqitabufen
            return MixedText(text);
        }
        else
        {
            // ruguomeiyouyansebiaoqian，zhijieyingyongjianbian
            return Grad(text);
        }
    }
    #endregion

    #region hunhewenben
    // pipeiyansebiaoqian [color/yanse:wenben] huo wupintubiaobiaoqian [i:wupinID] huo [i/sshuliang:wupinID]
    private static readonly Regex regex = new Regex(@"(\[c/([0-9a-fA-F]+):([^\]]+)\]|\[i(?:/s\d+)?:\d+\])");
    private static string MixedText(string text)
    {
        var res = new StringBuilder();
        var mats = regex.Matches(text);
        if (mats.Count == 0) return Grad(text);

        int idx = 0;
        foreach (Match m in mats.Cast<Match>())
        {
            // tianjiabiaoqianqiandeputongwenben（yingyongjianbian）
            if (m.Index > idx) res.Append(Grad(text.Substring(idx, m.Index - idx)));

            // tianjiabiaoqianbenshen
            res.Append(m.Value);
            idx = m.Index + m.Length;
        }

        // tianjiazuihouyigebiaoqianhoudeputongwenben
        if (idx < text.Length) res.Append(Grad(text.Substring(idx)));

        return res.ToString();
    }
    #endregion

    #region fanhuiwupintubiaofangfa
    // genjuwupinIDfanhuiwupintubiao
    public static string ItemIcon(int itemID) => $"[i:{itemID}]";
    // fanhuidaishuliangdewupintubiao
    public static string ItemIcon(int itemID, int stack = 1) => $"[i/s{stack}:{itemID}]";
    #endregion

    #region wenbenjianbianfangfa
    private static string Grad(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;

        var res = new StringBuilder();
        var start = new Microsoft.Xna.Framework.Color(165, 210, 235);
        var end = new Microsoft.Xna.Framework.Color(245, 250, 175);

        // jisuanyouxiaozifushu（paichuhuanhangfu）
        int cnt = 0;

        foreach (char c in text)
            if (c != '\n' && c != '\r') cnt++;

        // ruguomeiyouyouxiaozifu，zhijiefanhui
        if (cnt == 0) return text;

        int idx = 0;

        foreach (char c in text)
        {
            if (c == '\n' || c == '\r')
            {
                res.Append(c);
                continue;
            }

            // jisuanjianbianbili
            float ratio = (float)idx / (cnt - 1);
            var clr = Microsoft.Xna.Framework.Color.Lerp(start, end, ratio);

            // tianjiadaojieguo
            res.Append($"[c/{clr.Hex3()}:{c}]");
            idx++;
        }

        return res.ToString();
    }
    #endregion

    #region huoqupohuaitugedewupinshuxing
    public static Item GetItem(int x, int y)
    {
        var noPrefix = false;
        WorldGen.KillTile_GetItemDrops(x, y, Main.tile[x, y], out int type, out int stack, out _, out _, out noPrefix);

        Item item = ContentSamples.ItemsByType[type];
        item.stack = stack;
        return item;
    }
    #endregion

    #region huoquwupindedanmuyutugeshuxingxinxi
    public static void ItemInfo(Player plr, Item item)
    {
        if (item == null || item.IsAir) return;

        var proj = 0;
        var speed = 0f;
        var canShoot = false;
        var damage = 0;
        var knockBack = 0f;
        var useItemID = 0;
        var tileType = item.createTile > 0 ? item.createTile : item.createWall > 0 ? item.createWall : -1;
        plr.PickAmmo(item, ref proj, ref speed, ref canShoot, ref damage, ref knockBack, out useItemID);

        var speedInfo = speed > 0 ? $"sudu:{speed}" : string.Empty;
        var tileInfo = tileType > -1 ? $"tugeID:{tileType}" : string.Empty;
        var kbInfo = knockBack > 0 ? $"jitui:{knockBack}" : string.Empty;
        SendMess(TShock.Players[plr.whoAmI], $"wupin:{ItemIcon(item.type, item.stack)}({item.type}) " +
                                             $"danmu:{Lang.GetProjectileName(proj).Value}({proj}) " +
                                             $"{tileInfo} {kbInfo} {speedInfo}");
    }
    #endregion


    #region jindutiaojian
    // jianchatiaojianzuzhongdesuoyoutiaojianshifoudoumanzu
    public static bool CheckConds(List<string> conds, Player? p = null)
    {
        foreach (var c in conds)
        {
            if (!CheckCond(c, p))
                return false;
        }
        return true;
    }

    // jianchadangetiaojianshifoumanzu - zhijiepipeizhongwen
    public static bool CheckCond(string cond, Player? p = null)
    {
        switch (cond)
        {
            case "0":
            case "wu":
                return true;
            case "1":
            case "keyan":
            case "kesuluzhiyan":
                return NPC.downedBoss1;
            case "2":
            case "shilaimuwang":
            case "shiwang":
                return NPC.downedSlimeKing;
            case "3":
            case "shitun":
            case "heizhangzhi":
            case "shijietunshizhe":
            case "shijietunshiguai":
                return NPC.downedBoss2 &&
                       (IsDefeated(NPCID.EaterofWorldsHead) ||
                        IsDefeated(NPCID.EaterofWorldsBody) ||
                        IsDefeated(NPCID.EaterofWorldsTail));
            case "4":
            case "kenao":
            case "naozi":
            case "kesuluzhinao":
                return NPC.downedBoss2 && IsDefeated(NPCID.BrainofCthulhu);
            case "5":
            case "xieeboss2":
            case "shitunhuokenao":
            case "jibaishitunkenaorenyiyige":
                return NPC.downedBoss2;
            case "6":
            case "julu":
            case "lujiaoguai":
                return NPC.downedDeerclops;
            case "7":
            case "fengwang":
                return NPC.downedQueenBee;
            case "8":
            case "kulouwangqian":
                return !NPC.downedBoss3;
            case "9":
            case "wuke":
            case "kulouwang":
            case "kulouwanghou":
                return NPC.downedBoss3;
            case "10":
            case "rouqian":
                return !Main.hardMode;
            case "11":
            case "kunnanmoshi":
            case "roushan":
            case "rouhou":
            case "xuerouqiang":
                return Main.hardMode;
            case "12":
            case "huimiezhe":
            case "tiezhangzhi":
                return NPC.downedMechBoss1;
            case "13":
            case "shuangziyan":
            case "shuangzimoyan":
                return NPC.downedMechBoss2;
            case "14":
            case "tiewuke":
            case "jixiewuke":
            case "jixiekulouwang":
                return NPC.downedMechBoss3;
            case "15":
            case "shijizhihua":
            case "huahou":
            case "shihua":
                return NPC.downedPlantBoss;
            case "16":
            case "shihou":
            case "shijuren":
                return NPC.downedGolemBoss;
            case "17":
            case "shihou_slime":
            case "shilaimuhuanghou":
                return NPC.downedQueenSlime;
            case "18":
            case "guangzhinvhuang":
            case "guangnv":
                return NPC.downedEmpressOfLight;
            case "19":
            case "zhusha":
            case "zhulongyugongjue":
                return NPC.downedFishron;
            case "20":
            case "baiyue":
            case "baiyuejiao":
            case "jiaotu":
            case "baiyuejiaoxiejiaotu":
                return NPC.downedAncientCultist;
            case "21":
            case "yuezong":
            case "yuelianglingzhu":
                return NPC.downedMoonlord;
            case "22":
            case "aimu":
                return NPC.downedHalloweenTree;
            case "23":
            case "nanguawang":
                return NPC.downedHalloweenKing;
            case "24":
            case "changlvjianjiaoguai":
                return NPC.downedChristmasTree;
            case "25":
            case "bingxuenvwang":
                return NPC.downedChristmasIceQueen;
            case "26":
            case "shengdantanke":
                return NPC.downedChristmasSantank;
            case "27":
            case "huoxingfeidie":
                return NPC.downedMartians;
            case "28":
            case "xiaochou":
                return NPC.downedClown;
            case "29":
            case "riyaozhu":
                return NPC.downedTowerSolar;
            case "30":
            case "xingxuanzhu":
                return NPC.downedTowerVortex;
            case "31":
            case "xingyunzhu":
                return NPC.downedTowerNebula;
            case "32":
            case "xingchenzhu":
                return NPC.downedTowerStardust;
            case "33":
            case "yiwanghou":
            case "renyijixieboss":
                return NPC.downedMechBossAny;
            case "34":
            case "sanwanghou":
                return NPC.downedMechBoss1 && NPC.downedMechBoss2 && NPC.downedMechBoss3;
            case "35":
            case "yizhuhou":
                return NPC.downedTowerNebula || NPC.downedTowerSolar || NPC.downedTowerStardust || NPC.downedTowerVortex;
            case "36":
            case "sizhuhou":
                return NPC.downedTowerNebula && NPC.downedTowerSolar && NPC.downedTowerStardust && NPC.downedTowerVortex;
            case "37":
            case "gebulinruqin":
                return NPC.downedGoblins;
            case "38":
            case "haidaoruqin":
                return NPC.downedPirates;
            case "39":
            case "shuangyue":
                return NPC.downedFrost;
            case "40":
            case "xueyue":
                return Main.bloodMoon;
            case "41":
            case "yutian":
                return Main.raining;
            case "42":
            case "baitian":
                return Main.dayTime;
            case "43":
            case "wanshang":
                return !Main.dayTime;
            case "44":
            case "dafengtian":
                return Main.IsItAHappyWindyDay;
            case "45":
            case "wanshengjie":
                return Main.halloween;
            case "46":
            case "shengdanjie":
                return Main.xMas;
            case "47":
            case "paidui":
                return BirthdayParty.PartyIsUp;
            case "48":
            case "jiuriyi":
            case "heianfashi":
            case "sadanyi":
                return DD2Event._downedDarkMageT1;
            case "49":
            case "jiurier":
            case "jumo":
            case "shirenmo":
            case "sadaner":
                return DD2Event._downedOgreT2;
            case "50":
            case "jiurisan":
            case "beidisi":
            case "shuangzuyilong":
            case "sadansan":
                return DD2Event._spawnedBetsyT3;
            case "51":
            case "2020":
            case "zuijiu":
            case "zuijiuzhongzi":
            case "zuijiushijie":
                return Main.drunkWorld;
            case "52":
            case "2021":
            case "shizhounian":
            case "shizhounianzhongzi":
                return Main.tenthAnniversaryWorld;
            case "53":
            case "ftw":
            case "zhenshishijie":
            case "zhenshishijiezhongzi":
                return Main.getGoodWorld;
            case "54":
            case "ntb":
            case "mifengshijie":
            case "mifengshijiezhongzi":
                return Main.notTheBeesWorld;
            case "55":
            case "dst":
            case "jihuang":
            case "yonghenglingyu":
                return Main.dontStarveWorld;
            case "56":
            case "remix":
            case "diandao":
            case "diandaoshijie":
            case "diandaozhongzi":
                return Main.remixWorld;
            case "57":
            case "noTrap":
            case "xianjingzhongzi":
            case "xianjingshijie":
                return Main.noTrapsWorld;
            case "58":
            case "tianding":
            case "tiandingzhongzi":
            case "fenghezhongzi":
            case "tiandingshijie":
            case "fengheshijie":
                return Main.zenithWorld;
            case "59":
            case "senlin":
                if (p != null)
                    return p.ShoppingZone_Forest;
                else
                {
                    TShock.Log.ConsoleInfo($"[{PluginName}] wanjiabucunzai,wufajiancetiaojian:senlin");
                    return false;
                }
            case "60":
            case "conglin":
                if (p != null)
                    return p.ZoneJungle;
                else
                {
                    TShock.Log.ConsoleInfo($"[{PluginName}] wanjiabucunzai,wufajiancetiaojian:conglin");
                    return false;
                }
            case "61":
            case "shamo":
                if (p != null)
                    return p.ZoneDesert;
                else
                {
                    TShock.Log.ConsoleInfo($"[{PluginName}] wanjiabucunzai,wufajiancetiaojian:shamo");
                    return false;
                }
            case "62":
            case "xueyuan":
                if (p != null)
                    return p.ZoneSnow;
                else
                {
                    TShock.Log.ConsoleInfo($"[{PluginName}] wanjiabucunzai,wufajiancetiaojian:xueyuan");
                    return false;
                }
            case "63":
            case "dongxue":
                if (p != null)
                    return p.ZoneRockLayerHeight;
                else
                {
                    TShock.Log.ConsoleInfo($"[{PluginName}] wanjiabucunzai,wufajiancetiaojian:dongxue");
                    return false;
                }
            case "64":
            case "haiyang":
                if (p != null)
                    return p.ZoneBeach;
                else
                {
                    TShock.Log.ConsoleInfo($"[{PluginName}] wanjiabucunzai,wufajiancetiaojian:haiyang");
                    return false;
                }
            case "65":
            case "dibiao":
                if (p != null)
                    return (p.position.Y / 16) <= Main.worldSurface;
                else
                {
                    TShock.Log.ConsoleInfo($"[{PluginName}] wanjiabucunzai,wufajiancetiaojian:dibiao");
                    return false;
                }
            case "66":
            case "taikong":
                if (p != null)
                    return (p.position.Y / 16) <= (Main.worldSurface * 0.35);
                else
                {
                    TShock.Log.ConsoleInfo($"[{PluginName}] wanjiabucunzai,wufajiancetiaojian:taikong");
                    return false;
                }
            case "67":
            case "diyu":
                if (p != null)
                    return (p.position.Y / 16) >= Main.UnderworldLayer;
                else
                {
                    TShock.Log.ConsoleInfo($"[{PluginName}] wanjiabucunzai,wufajiancetiaojian:diyu");
                    return false;
                }
            case "68":
            case "shensheng":
                if (p != null)
                    return p.ZoneHallow;
                else
                {
                    TShock.Log.ConsoleInfo($"[{PluginName}] wanjiabucunzai,wufajiancetiaojian:shensheng");
                    return false;
                }
            case "69":
            case "mogu":
                if (p != null)
                    return p.ZoneGlowshroom;
                else
                {
                    TShock.Log.ConsoleInfo($"[{PluginName}] wanjiabucunzai,wufajiancetiaojian:mogudi");
                    return false;
                }
            case "70":
            case "fuhua":
            case "fuhuadi":
            case "fuhuahuanjing":
                if (p != null)
                    return p.ZoneCorrupt;
                else
                {
                    TShock.Log.ConsoleInfo($"[{PluginName}] wanjiabucunzai,wufajiancetiaojian:fuhua");
                    return false;
                }
            case "71":
            case "xinghong":
            case "xinghongdi":
            case "xinghonghuanjing":
                if (p != null)
                    return p.ZoneCrimson;
                else
                {
                    TShock.Log.ConsoleInfo($"[{PluginName}] wanjiabucunzai,wufajiancetiaojian:xinghong");
                    return false;
                }
            case "72":
            case "xiee":
            case "xieehuanjing":
                if (p != null)
                    return p.ZoneCrimson || p.ZoneCorrupt;
                else
                {
                    TShock.Log.ConsoleInfo($"[{PluginName}] wanjiabucunzai,wufajiancetiaojian:xiee");
                    return false;
                }
            case "73":
            case "dilao":
                if (p != null)
                    return p.ZoneDungeon;
                else
                {
                    TShock.Log.ConsoleInfo($"[{PluginName}] wanjiabucunzai,wufajiancetiaojian:dilao");
                    return false;
                }
            case "74":
            case "mudi":
                if (p != null)
                    return p.ZoneGraveyard;
                else
                {
                    TShock.Log.ConsoleInfo($"[{PluginName}] wanjiabucunzai,wufajiancetiaojian:mudi");
                    return false;
                }
            case "75":
            case "fengchao":
                if (p != null)
                    return p.ZoneHive;
                else
                {
                    TShock.Log.ConsoleInfo($"[{PluginName}] wanjiabucunzai,wufajiancetiaojian:fengchao");
                    return false;
                }
            case "76":
            case "shenmiao":
                if (p != null)
                    return p.ZoneLihzhardTemple;
                else
                {
                    TShock.Log.ConsoleInfo($"[{PluginName}] wanjiabucunzai,wufajiancetiaojian:shenmiao");
                    return false;
                }
            case "77":
            case "shachenbao":
                if (p != null)
                    return p.ZoneSandstorm;
                else
                {
                    TShock.Log.ConsoleInfo($"[{PluginName}] wanjiabucunzai,wufajiancetiaojian:shachenbao");
                    return false;
                }
            case "78":
            case "tiankong":
                if (p != null)
                    return p.ZoneSkyHeight;
                else
                {
                    TShock.Log.ConsoleInfo($"[{PluginName}] wanjiabucunzai,wufajiancetiaojian:tiankong");
                    return false;
                }
            case "79":
            case "weiguang":
            case "yitai":
                if (p != null)
                    return p.ZoneShimmer;
                else
                {
                    TShock.Log.ConsoleInfo($"[{PluginName}] wanjiabucunzai,wufajiancetiaojian:weiguang");
                    return false;
                }
            case "80":
            case "manyue":
                return Main.moonPhase == 0;
            case "81":
            case "kuituyue":
                return Main.moonPhase == 1;
            case "82":
            case "xiaxianyue":
                return Main.moonPhase == 2;
            case "83":
            case "canyue":
                return Main.moonPhase == 3;
            case "84":
            case "xinyue":
                return Main.moonPhase == 4;
            case "85":
            case "emeiyue":
                return Main.moonPhase == 5;
            case "86":
            case "shangxianyue":
                return Main.moonPhase == 6;
            case "87":
            case "yingtuyue":
                return Main.moonPhase == 7;
            default:
                TShock.Log.ConsoleInfo($"[{PluginName}] weizhitiaojian: {cond}");
                return false;
        }
    }

    // shifoujiesuoguaiwutujianyidadaojiesuowupindiaoluodechengdu（yongyudulipanduankenao、shitun）
    private static bool IsDefeated(int type)
    {
        var unlockState = Main.BestiaryDB.FindEntryByNPCID(type).UIInfoProvider.GetEntryUICollectionInfo().UnlockState;
        return unlockState == Terraria.GameContent.Bestiary.BestiaryEntryUnlockState.CanShowDropsWithDropRates_4;
    }
    #endregion

}

using System.Text;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.Utilities;
using TShockAPI;

namespace FakePlayer;

/// <summary>
/// xiangsuzhuanhuanheyouxishitigongjulei
/// tigongxiangsuyugeshudezhuanhuan、shitiyanzheng、julijisuandengchangyonggongneng
/// </summary>
public static class PxUtil
{
    #region jichuzhuanhuanfangfa
    // geshuzhuanxiangsu
    public static float ToPx(float tiles) => tiles * 16f;
    // geshuzhuanxiangsu
    public static Vector2 ToPx(Vector2 tiles) => tiles * 16f;
    // geshuzhuanxiangsu
    public static int ToPx(int tiles) => tiles * 16;
    // xiangsuzhuangeshu
    public static float ToTiles(float pixels) => pixels / 16f;
    // xiangsuzhuangeshu
    public static Vector2 ToTiles(Vector2 pixels) => pixels / 16f;
    // xiangsuzhuangeshu
    public static int ToTiles(int pixels) => pixels / 16;
    #endregion

    #region kuozhanfangfa
    // kuozhanfangfa：geshuzhuanxiangsu
    public static Vector2 ToPx2(this Vector2 tiles) => PxUtil.ToPx(tiles);
    // kuozhanfangfa：geshuzhuanxiangsu
    public static float ToPx2(this float tiles) => PxUtil.ToPx(tiles);
    // kuozhanfangfa：geshuzhuanxiangsu
    public static int ToPx2(this int tiles) => PxUtil.ToPx(tiles);
    // kuozhanfangfa：xiangsuzhuangeshu
    public static Vector2 ToTiles2(this Vector2 pixels) => PxUtil.ToTiles(pixels);
    // kuozhanfangfa：xiangsuzhuangeshu
    public static float ToTiles2(this float pixels) => PxUtil.ToTiles(pixels);
    // kuozhanfangfa：xiangsuzhuangeshu
    public static int ToTiles2(this int pixels) => PxUtil.ToTiles(pixels);
    // kuozhanfangfa：jianchashifouzaixiangsufanweinei
    public static bool IsInRangeOf(this Vector2 from, Vector2 to, float rangePx) => 
        InRange(from, to, rangePx);
    // kuozhanfangfa：jianchashifouzaigeshufanweinei
    public static bool IsInRangeOfTiles(this Vector2 from, Vector2 to, float rangeTiles) => 
        InRangeTiles(from, to, rangeTiles);
    #endregion

    #region shuxuegongjufangfa
    // xianxingchazhi
    public static float Lerp(float from, float to, float amount) => MathHelper.Lerp(from, to, amount);
    // xianzhifudianshufanwei
    public static float Clamp(float value, float min, float max) => MathHelper.Clamp(value, min, max);
    // xianzhizhengshufanwei
    public static int Clamp(int value, int min, int max) => value < min ? min : (value > max ? max : value);
    // pinghuachazhi
    public static float SmoothStep(float min, float max, float x) => Terraria.Utils.SmoothStep(min, max, x);
    // huoquchazhibili
    public static float GetLerpValue(float from, float to, float t, bool clamped = false) => 
        Terraria.Utils.GetLerpValue(from, to, t, clamped);
    #endregion

    #region julijisuan
    // jisuanliangdianjianjulipingfang（xingnenggenghao）
    public static float DistanceSquared(Vector2 from, Vector2 to) => Vector2.DistanceSquared(from, to);
    // jisuanliangdianjianshijijuli
    public static float Distance(Vector2 from, Vector2 to) => Vector2.Distance(from, to);
    // jisuancongqidiandaomubiaodiandejiaodu
    public static float AngleTo(Vector2 from, Vector2 to) => (float)Math.Atan2(to.Y - from.Y, to.X - from.X);
    #endregion

    #region fanweijiancha
    // jianchaliangdianshifouzaizhidingxiangsufanweinei
    public static bool InRange(Vector2 from, Vector2 to, float rangePx) => 
        Vector2.DistanceSquared(from, to) <= rangePx * rangePx;
    
    // jianchaliangdianshifouzaizhidinggeshufanweinei
    public static bool InRangeTiles(Vector2 from, Vector2 to, float rangeTiles) => 
        InRange(from, to, ToPx(rangeTiles));
    
    // shiyongpingfangjulijianchafanwei（bimiankaifangyunsuan）
    public static bool InRangeSquared(Vector2 from, Vector2 to, float rangePx) => 
        Vector2.DistanceSquared(from, to) <= rangePx * rangePx;
    #endregion

    #region fangxiangjisuan
    
    // huoqucongqidianzhixiangmubiaodiandefangxiangxiangliang
    public static Vector2 DirectionTo(Vector2 from, Vector2 to)
    {
        if (from == to) return Vector2.UnitX;
        return Vector2.Normalize(to - from);
    }
    
    // anquanhuoqufangxiangxiangliang（bimianchulingcuowu）
    public static Vector2 SafeDirectionTo(Vector2 from, Vector2 to, Vector2 defaultValue = default) => 
        (to - from).SafeNormalize(defaultValue);
    
    #endregion

    #region shitiyanzheng
    // yanzhengNPCshifouyouxiao
    public static bool IsValidMst(NPC mst, NPC excludeNpc = null!) => 
        mst?.active == true && (excludeNpc == null || mst.whoAmI != excludeNpc.whoAmI);
    
    // yanzhengwanjiashifouyouxiao（Playerduixiang）
    public static bool IsValidPlr(Player plr) => 
        plr?.active == true && !plr.dead && plr.statLife > 0;
    
    // yanzhengwanjiashifouyouxiao（TSPlayerduixiang）
    public static bool IsValidPlr(TSPlayer plr) => 
        plr?.Active == true && !plr.Dead && plr.TPlayer != null && plr.TPlayer.statLife > 0;
    
    // yanzhengpaoshewushifouyouxiao
    public static bool IsValidProj(Projectile proj) => 
        proj?.active == true && proj.owner == Main.myPlayer;
    #endregion

    #region shengmingzhijisuan
    // huoquNPCshengmingzhibaifenbi
    public static float GetLifeRatio(NPC npc)
    {
        if (npc?.active != true || npc.lifeMax <= 0) return 0f;
        return MathHelper.Clamp(npc.life * 100f / npc.lifeMax, 0f, 100f);
    }
    
    // huoquwanjiashengmingzhibaifenbi
    public static float GetLifeRatio(Player plr)
    {
        if (plr?.active != true || plr.statLifeMax2 <= 0) return 0f;
        return MathHelper.Clamp(plr.statLife * 100f / plr.statLifeMax2, 0f, 100f);
    }
    #endregion

    #region xiangliangheweizhigongju
    // shengchengsuijipianyixiangliang（duichenfanwei）
    public static Vector2 RandomOffset(float maxOffset)
    {
        if (maxOffset <= 0) return Vector2.Zero;
        return new Vector2(
            Main.rand.Next((int)-maxOffset, (int)maxOffset),
            Main.rand.Next((int)-maxOffset, (int)maxOffset)
        );
    }
    
    // shengchengsuijipianyixiangliang（zhidingfanwei）
    public static Vector2 RandomOffset(float minOffset, float maxOffset)
    {
        if (minOffset > maxOffset) 
        {
            float temp = minOffset;
            minOffset = maxOffset;
            maxOffset = temp;
        }
        return new Vector2(
            Main.rand.Next((int)minOffset, (int)maxOffset),
            Main.rand.Next((int)minOffset, (int)maxOffset)
        );
    }
    
    // yuceshitiweilaiweizhi
    public static Vector2 PredictPos(Vector2 currentPos, Vector2 velocity, float time) => 
        currentPos + velocity * Math.Max(0, time);
    
    // xuanzhuanxiangliang
    public static Vector2 RotateVector(Vector2 vector, float radians) => vector.RotatedBy(radians);
    
    // huoqushitizhongxinweizhi
    public static Vector2 GetEntityCenter(Entity entity) => entity?.Center ?? Vector2.Zero;
    
    // huoqushitipengzhuangxiang
    public static Rectangle GetEntityHitbox(Entity entity) => entity?.Hitbox ?? new Rectangle(0, 0, 0, 0);
    
    #endregion

    #region shijiebianjiejiancha
    
    // jianchaweizhishifouzaishijiebianjienei
    public static bool InWorldBounds(Vector2 position, float margin = 0f) => 
        position.X >= margin && position.X <= Main.maxTilesX * 16f - margin &&
        position.Y >= margin && position.Y <= Main.maxTilesY * 16f - margin;
    
    // jianchageshuweizhishifouzaishijiebianjienei
    public static bool InWorldBoundsTiles(Vector2 tilePosition, float margin = 0f) => 
        tilePosition.X >= margin && tilePosition.X <= Main.maxTilesX - margin &&
        tilePosition.Y >= margin && tilePosition.Y <= Main.maxTilesY - margin;
    
    // jiangweizhixianzhizaishijiebianjienei
    public static Vector2 ClampToWorld(Vector2 position, float margin = 16f)
    {
        float maxX = Main.maxTilesX * 16f;
        float maxY = Main.maxTilesY * 16f;
        return new Vector2(
            MathHelper.Clamp(position.X, margin, maxX - margin),
            MathHelper.Clamp(position.Y, margin, maxY - margin)
        );
    }
    
    #endregion

    #region youxiluojigongju
    // huoquNPCdeyouxiaomubiaowanjia
    public static Player? GetValidTarget(NPC npc)
    {
        if (npc?.active != true || npc.target < 0 || npc.target >= Main.maxPlayers) return null;
        var plr = Main.player[npc.target];
        return IsValidPlr(plr) ? plr : null;
    }
    
    // jianchawanjiashengmingzhitiaojian
    public static bool CheckHPCondition(Player plr, int hpValue, int hpRatio) => 
        plr != null && CheckHPCondition(hpValue, hpRatio, plr.statLife, plr.statLifeMax2);
    
    // jianchaTSPlayershengmingzhitiaojian
    public static bool CheckHPCondition(TSPlayer plr, int hpValue, int hpRatio) => 
        plr?.TPlayer != null && CheckHPCondition(hpValue, hpRatio, plr.TPlayer.statLife, plr.TPlayer.statLifeMax2);
    
    // jianchashuliangtiaojianbingjiluxiaoxi
    public static bool CheckCountCondition(int required, int actual, string typeName, StringBuilder message = null)
    {
        if (required == 0) return true;
        
        if (required > 0 && actual < required)
        {
            message?.AppendLine($" {typeName}shuliangbuzu: xuyao{required}ge, dangqian{actual}ge");
            return false;
        }
        
        if (required < 0 && actual >= Math.Abs(required))
        {
            message?.AppendLine($" {typeName}shuliangguoduo: xuyaoshaoyu{Math.Abs(required)}ge, dangqian{actual}ge");
            return false;
        }
        
        return true;
    }
    
    #endregion

    #region fuzagongjufangfa
    // jiexifanweizifuchuan（ru "1,10"）
    public static (bool success, T min, T max) ParseRange<T>(string rangeStr, Func<string, T> parser) where T : IComparable<T>
    {
        if (string.IsNullOrWhiteSpace(rangeStr)) return (false, default, default)!;
            
        var parts = rangeStr.Split(',', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2) return (false, default, default)!;
        
        try
        {
            T val1 = parser(parts[0].Trim());
            T val2 = parser(parts[1].Trim());
            return (true, 
                val1.CompareTo(val2) <= 0 ? val1 : val2, 
                val1.CompareTo(val2) >= 0 ? val1 : val2);
        }
        catch
        {
            return (false, default, default)!;
        }
    }
    
    // jiexifudianshufanwei
    public static (bool success, float min, float max) ParseFloatRange(string rangeStr) => 
        ParseRange(rangeStr, float.Parse);
    
    // jiexizhengshufanwei
    public static (bool success, int min, int max) ParseIntRange(string rangeStr) => 
        ParseRange(rangeStr, int.Parse);
    
    // neibufangfa：jianchashengmingzhitiaojian
    private static bool CheckHPCondition(int hpValue, int hpRatio, int currentHP, int maxHP)
    {
        if (maxHP <= 0) return false;

        bool hpOk = hpValue == -1 || 
                   (hpValue > 0 ? currentHP >= hpValue : currentHP < Math.Abs(hpValue));

        bool ratioOk = true;
        if (hpRatio != -1)
        {
            float currentRatio = currentHP * 100f / maxHP;
            ratioOk = hpRatio > 0 ? currentRatio >= hpRatio : currentRatio < Math.Abs(hpRatio);
        }

        return hpOk && ratioOk;
    }
    
    #endregion
    
    #region jiaodujisuan（weiTarLockbuchong）
    // jisuancongyuandianchufadelianggexiangliangzhijiandejiaoducha
    public static float AngleTo(Vector2 origin, Vector2 v1, Vector2 v2)
    {
        // guiyihuaxiangliang
        v1 = Vector2.Normalize(v1 - origin);
        v2 = Vector2.Normalize(v2 - origin);
        
        var dot = Vector2.Dot(v1, v2);
        var det = v1.X * v2.Y - v1.Y * v2.X;
        return (float)(Math.Atan2(det, dot) * (180.0 / Math.PI));
    }
    #endregion

    #region jiangzifuchuanjiexiweiVector2，bingqiejiangjiexidaodelianggefudianshuzuoweigeshu
    public static Vector2 ToVec(this string vecStr, Vector2 val = default)
    {
        if (string.IsNullOrWhiteSpace(vecStr) || vecStr == "0,0")
            return val;

        try
        {
            // andouhaofengezifuchuan
            var parts = vecStr.Split(',', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 2)
                return val;

            // jiexiweifudianshu，baochiyuanshishunxu
            float x = float.Parse(parts[0].Trim());
            float y = float.Parse(parts[1].Trim());

            // fanhuixiangsuzuobiao（ruguoshurushigeshu）
            return ToPx(new Vector2(x, y));
        }
        catch (Exception)
        {
            return val;
        }
    }
    #endregion

    #region jiangjiaoduchaguifandao [-PI, PI]
    public static float NormAng(float rad)
    {
        while (rad > Math.PI) rad -= (float)Math.PI * 2;
        while (rad < -Math.PI) rad += (float)Math.PI * 2;
        return rad;
    }
    #endregion

    #region gongjuhanshu：jiexipianyi/xiangliang（geshuzhuanxiangsu）
    // jieximoshicanshu：shuliang, canshu1, canshu2
    public static (int cnt, float p1, float p2) GetMode(string args)
    {
        if (string.IsNullOrWhiteSpace(args)) return (1, 0f, 0f);
        var p = args.Split(',');
        int cnt = 1;
        float p1 = 0f, p2 = 0f;
        if (p.Length >= 1) int.TryParse(p[0], out cnt);
        if (p.Length >= 2) float.TryParse(p[1], out p1);
        if (p.Length >= 3) float.TryParse(p[2], out p2);
        return (cnt, p1, p2);
    }
    #endregion

    #region jiexifanweizifuchuan，fanhuisuijizhi（ruguozhigeiyigeshuzefanhuigudingzhi）
    // jiexifanweizifuchuan，fanhuisuijizhi（ruguozhigeiyigeshuzefanhuigudingzhi）
    public static float GetRngFloat(string s, UnifiedRandom rand)
    {
        if (string.IsNullOrWhiteSpace(s)) return 0;
        var p = s.Split(',');
        if (p.Length == 1 && float.TryParse(p[0], out float v)) return v;
        if (p.Length == 2 && float.TryParse(p[0], out float min) && float.TryParse(p[1], out float max))
            return min + (float)rand.NextDouble() * (max - min);
        return 0;
    }
    #endregion

    // jiexixiangliangfanwei，fanhuisuiji Vector2（geshu，xuzhuanxiangsu）
    #region jiexixiangliangfanwei，fanhuisuiji Vector2（geshu，xuzhuanxiangsu）
    public static Vector2 GetRngVec(string s, UnifiedRandom rand)
    {
        if (string.IsNullOrWhiteSpace(s) || s == "0,0") return Vector2.Zero;
        var p = s.Split(',');
        if (p.Length == 2)
        {
            // "x,y" gudingzhi
            if (float.TryParse(p[0], out float x) && float.TryParse(p[1], out float y))
                return new Vector2(x, y);
        }
        else if (p.Length == 4)
        {
            // "xMin,xMax,yMin,yMax" suijifanwei
            if (float.TryParse(p[0], out float xMin) && float.TryParse(p[1], out float xMax) &&
                float.TryParse(p[2], out float yMin) && float.TryParse(p[3], out float yMax))
            {
                float x = xMin + (float)rand.NextDouble() * (xMax - xMin);
                float y = yMin + (float)rand.NextDouble() * (yMax - yMin);
                return new Vector2(x, y);
            }
        }
        return Vector2.Zero;
    } 
    #endregion

    #region chazhaozuijindemubiaojuli
    internal static float? FindTarget(Entity Entity, Vector2 Center, int Range)
    {
        if (Range <= 0) return null;

        float min = Range * 16f;
        float max = min * min;

        // genjuEntityleixingjuedingchazhaodemubiaoleixing
        switch (Entity)
        {
            case NPC npcEt:
                // chazhaoNPC
                var npc = Main.npc
                    .Where(n => n.active && !n.friendly && n.life > 0)
                    .Where(n => n.DistanceSQ(Center) <= max)
                    .OrderBy(n => n.DistanceSQ(Center))
                    .FirstOrDefault();
                return npc?.Distance(Center);

            case Projectile projEt:
                // chazhaodanmu
                var projectile = Main.projectile
                    .Where(p => p.active && !p.friendly)
                    .Where(p => p.DistanceSQ(Center) <= max)
                    .OrderBy(p => p.DistanceSQ(Center))
                    .FirstOrDefault();
                return projectile?.Distance(Center);

            case Player plrEt:
                // chazhaowanjia（paichuziji）
                var plr = TShock.Players
                    .Where(p => p != null && p.Active && p.TPlayer.whoAmI != plrEt.whoAmI)
                    .Where(p => p.TPlayer.DistanceSQ(Center) <= max)
                    .OrderBy(p => p.TPlayer.DistanceSQ(Center))
                    .FirstOrDefault();
                return plr?.TPlayer.Distance(Center);

            case WorldItem itemEt:
                // chazhaowupin
                var item = Main.item
                    .Where(i => i.active)
                    .Where(i => i.DistanceSQ(Center) <= max)
                    .OrderBy(i => i.DistanceSQ(Center))
                    .FirstOrDefault();
                return item?.Distance(Center);

            // chazhaowukuai
            case ITile tileEt:
                return FindTile(Center, Range);
            default:
                return null;
        }
    }

    private static float? FindTile(Vector2 Center, int Range)
    {
        if (Range <= 0) return null;

        int startX = (int)(Center.X / 16) - Range;
        int endX = (int)(Center.X / 16) + Range;
        int startY = (int)(Center.Y / 16) - Range;
        int endY = (int)(Center.Y / 16) + Range;

        // quebaozaibianjienei
        startX = Math.Max(0, startX);
        endX = Math.Min(Main.maxTilesX - 1, endX);
        startY = Math.Max(0, startY);
        endY = Math.Min(Main.maxTilesY - 1, endY);

        float? Distance = null;
        for (int x = startX; x <= endX; x++)
        {
            for (int y = startY; y <= endY; y++)
            {
                ITile tile = Main.tile[x, y];
                if (tile != null && tile.active())
                {
                    Vector2 tileCenter = new Vector2(x * 16 + 8, y * 16 + 8); // wukuaizhongxin
                    float distance = Vector2.Distance(Center, tileCenter);

                    if (!Distance.HasValue || distance < Distance.Value)
                    {
                        Distance = distance;
                    }
                }
            }
        }

        return Distance;
    }
    #endregion

    #region chazhaozuijindeshiti
    internal static Entity? FindEntity(Entity Entity, Vector2 Center, int Range)
    {
        if (Range <= 0) return null;

        float min = Range * 16f;
        float max = min * min;

        // genjuEntityleixingjuedingchazhaodemubiaoleixing
        switch (Entity)
        {
            case NPC npcEt:
                // chazhaoNPC
                var npc = Main.npc
                    .Where(n => n.active && !n.friendly && n.life > 0)
                    .Where(n => n.DistanceSQ(Center) <= max)
                    .OrderBy(n => n.DistanceSQ(Center))
                    .FirstOrDefault();
                return npc;

            case Projectile projEt:
                // chazhaodanmu
                var projectile = Main.projectile
                    .Where(p => p.active && !p.friendly)
                    .Where(p => p.DistanceSQ(Center) <= max)
                    .OrderBy(p => p.DistanceSQ(Center))
                    .FirstOrDefault();
                return projectile;

            case Player plrEt:
                // chazhaowanjia（paichuziji）
                var plr = Main.player
                    .Where(p => p != null && p.active && p.whoAmI != plrEt.whoAmI)
                    .Where(p => p.DistanceSQ(Center) <= max)
                    .OrderBy(p => p.DistanceSQ(Center))
                    .FirstOrDefault();
                return plr;

            case WorldItem itemEt:
                // chazhaowupin
                var item = Main.item
                    .Where(i => i.active)
                    .Where(i => i.DistanceSQ(Center) <= max)
                    .OrderBy(i => i.DistanceSQ(Center))
                    .FirstOrDefault();
                return item;

            default:
                return null;
        }
    }
    #endregion
}
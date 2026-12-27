extern alias TrAlias;
using System.Text;
using Microsoft.Xna.Framework;
using Newtonsoft.Json;
using Terraria;
using Terraria.ID;
using TerrariaApi.Server;
using TShockAPI;
using static FakePlayer.Plugin;

namespace FakePlayer;

#region danmushengchengpeizhilei
/// Примечание.danmushengchengpeizhi（JSONyingshe）</summary>
public class ProjSpawnCfg
{
    [JsonProperty("danmuming", Order = 1)] public string Name { get; set; } = "";     // Примечание.
    [JsonProperty("danmuID", Order = 2)] public int Type = -1;                      // Примечание.
    [JsonProperty("yiNPCweizhongxin", Order = 3)] public bool NpcCenter = false;
    [JsonProperty("shanghai", Order = 3)] public int Dmg = -1;                         // Примечание.
    [JsonProperty("jitui", Order = 4)] public float Kb = -1f;                       // Примечание.
    [JsonProperty("chixushijianzhen", Order = 5)] public int Life = 180;                 // Примечание.
    [JsonProperty("fashesudu", Order = 6)] public float Spd = 0f;                  // Примечание.
    [JsonProperty("suduxiangliangXY/ge", Order = 7)] public string VelXY = "0,0";        // Примечание.
    [JsonProperty("fashepianyiXY/ge", Order = 8)] public string OffXY = "0,0";        // Примечание.
    [JsonProperty("fashejiaodu", Order = 9)] public string Ang = "0";                 // Примечание.
    [JsonProperty("moshi", Order = 10)] public string Mode = "danfa";                // Примечание.
    [JsonProperty("moshicanshu", Order = 11)] public string ModeArgs = "";            // Примечание.
    [JsonProperty("gengxinliebiao", Order = 12)] public List<string> UpList = new();     // Примечание.
    [JsonProperty("shuoming", Order = 13)] public string Desc { get; set; } = "";      // Примечание.
}
#endregion

#region danmugengxinpeizhilei
/// Примечание.danmugengxinjieduanpeizhi（JSONyingshe）</summary>
public class ProjUpdCfg
{
    [JsonProperty("danmuming", Order = 1)] public string Name { get; set; } = "";
    [JsonProperty("xindanmuID", Order = 2)] public int NewId = 0;                    // Примечание.
    [JsonProperty("shanghai", Order = 3)] public int Dmg = 40;                         // Примечание.
    [JsonProperty("jitui", Order = 4)] public float Kb = 5f;                        // Примечание.
    [JsonProperty("gengxinjiangehaomiao", Order = 5)] public double Intvl = 500;           // Примечание.
    [JsonProperty("jiashizhen", Order = 6)] public int PlusLife = 0;                   // Примечание.（zhen）
    [JsonProperty("xinsudu", Order = 7)] public float Spd = 0f;                     // Примечание.
    [JsonProperty("xinsuduxiangliang", Order = 8)] public string VelXY = "0,0";           // Примечание.
    [JsonProperty("weizhipianyi", Order = 9)] public string OffXY = "0,0";             // Примечание.（ge）
    [JsonProperty("xuanzhuanjiaodu", Order = 10)] public float Rot = 0f;                  // Примечание.
    [JsonProperty("banjingpianyi", Order = 11)] public float Rad = 0f;                  // Примечание.
    [JsonProperty("jiuzhuizongqiangdu", Order = 12)] public float Homing = 0f;             // Примечание.
    [JsonProperty("AIfuzhi", Order = 13)] public Dictionary<int, float> AI = new(); // Примечание.
    [JsonProperty("qiyongzhuizong", Order = 14)] public bool TrkEn = false;              // Примечание.
    [JsonProperty("zhuizongqiangdu", Order = 15)] public float TrkStr = 0.05f;            // Примечание.
    [JsonProperty("zhuizongfanweige", Order = 16)] public float TrkRng = 80f;            // Примечание.
    [JsonProperty("zuidazhuanxiangdu", Order = 17)] public float MaxAng = 15f;            // Примечание.
    [JsonProperty("shuoming", Order = 18)] public string Desc { get; set; } = "";
}
#endregion

#region wuqibangdingpeizhi
/// Примечание.wuqiyudanmudebangdingguanxi（JSONyingshe）</summary>
public class ProjWeaponBind
{
    [JsonProperty("wupinming", Order = 1)] public string Name { get; set; } = "";      // Примечание.
    [JsonProperty("wupinID", Order = 2)] public string Ids { get; set; } = "";       // Примечание.
    [JsonProperty("danmuliebiao", Order = 3)] public List<string> Names { get; set; } = new(); // Примечание.
}
#endregion

#region danmuzhuangtaijilu
/// Примечание.
internal class ProjUpSt
{
    public DummyPlayer? fake;      // Примечание.
    public int Owner;              // Примечание.
    public int Idx;                // Примечание.
    public int Generation;         // поколение слота (защита от переиспользования)
    public int CurUp;              // Примечание.
    public int Dmg;                // Примечание.
    public float Kb;               // Примечание.
    public List<ProjUpdCfg>? UpList; // Примечание.
    public DateTime NextUp;        // Примечание.
}
#endregion

#region zidonggongjihexinlei
public static class AutoAttack
{
    #region jingtaishuju
    public static readonly string CfgDir = Path.Combine(TShock.SavePath, PluginName, "danmuku"); // Примечание.
    private static string HelpFile => Path.Combine(AutoAttack.CfgDir, "shiyongshuoming.txt");
    private static string BindFile => Path.Combine(TShock.SavePath, PluginName, "wuqibangding.json"); // Примечание.
    private static string UpdDir => Path.Combine(CfgDir, "gengxindanmu");                           // Примечание.
    internal static List<ProjUpSt> MyProj = new();                                              // Примечание.
    public static Dictionary<int, List<string>> BindMap = new();                                // Примечание.
    public static Dictionary<string, ProjSpawnCfg> SpawnCache = new();                          // Примечание.
    public static Dictionary<string, List<ProjUpdCfg>> UpdCache = new();                        // Примечание.
    #endregion

    #region TryAtk - jiarengongjiNPC
    /// <summary>
/// </summary>
    /// Примечание.
    /// Примечание.
    /// Примечание.
    /// Примечание.
    /// Примечание.
    internal static bool TryAtk(DummyPlayer dp, NPC npc)
    {
        var plr = dp.TSPlayer.TPlayer;
        if (plr == null) return false;

        // Примечание.
        if (dp.UseTime > 0) return false;

        // Примечание.
        if (!Collision.CanHit(plr.position, plr.width, plr.height, npc.position, npc.width, npc.height))
            return false;

        // Осознанно выбранный ApplyRole слот оружия (а не жёстко слот 0).
        int wpnSlot = Math.Clamp(dp.WeaponSlot, 0, plr.inventory.Length - 1);
        var wpn = plr.inventory[wpnSlot];
        if (wpn == null || wpn.IsAir || wpn.damage <= 0) return false;
        if (npc.Distance(plr.Center) >= GetAtkRange(wpn, npc)) return false;

        int type = wpn.shoot;
        float speed = wpn.shootSpeed;
        bool canShoot = false;
        int da = wpn.damage;
        float kb = wpn.knockBack;
        int ammoID = 0;
        plr.PickAmmo(wpn, ref type, ref speed, ref canShoot, ref da, ref kb, out ammoID);

        // Примечание.
        bool isCrit = false;
        if (!ItemID.Sets.SummonerWeaponThatScalesWithAttackSpeed[wpn.type])
        {
            int critChance = plr.GetWeaponCrit(wpn);
            isCrit = Main.rand.Next(100) < critChance;
            if (isCrit) da = (int)(da * 1.5);
        }

        // Примечание.
        kb = plr.GetWeaponKnockback(wpn, kb);

        // Примечание.
        Vector2 direction = npc.Center - plr.Center;
        if (direction != Vector2.Zero) direction.Normalize();
        else direction = new Vector2(plr.direction, 0f);
        Vector2 vel = direction * speed;

        // Примечание.
        float spread = wpn.useAmmo == AmmoID.Arrow ? 0.05f : 0.02f;
        vel = vel.RotatedByRandom(spread);

        // Примечание.
        Strike(dp, npc, plr, wpn, type, da, kb, isCrit, vel);

        // Примечание.
        int delay = ItemID.Sets.SummonerWeaponThatScalesWithAttackSpeed[wpn.type] ||
                    wpn.melee ? wpn.useAnimation : wpn.useTime;

        dp.UseTime = delay;  // Примечание.

        return true;
    }
    #endregion

    #region Strike - shengchengshanghaifangfa
    private static void Strike(DummyPlayer dp, NPC npc, Player plr, Item wpn, int type, int dmg, float kb, bool crit, Vector2 vel)
    {
        // Примечание.
        if (TryShoot(dp, npc, plr, wpn, vel, dmg, kb)) return;

        var slot = Projectile.NewProjectile(plr.GetProjectileSource_Item(wpn),
                     plr.Center, vel, type, dmg, kb, Main.myPlayer);

        if (slot is not < 0 and not >= Main.maxProjectiles)
        {
            if (type > 0) dp.SyncProj((short)slot, plr.position, vel, type, dmg, kb);

            if (wpn.magic || wpn.ranged)
            {
                // Примечание.
                MyProj.Add(new ProjUpSt
                {
                    fake = dp,
                    Owner = dp.PlayerSlot,
                    Idx = slot,
                    Generation = Projectile.slotGenerations[slot],
                    Dmg = dmg,
                    Kb = kb,
                    UpList = null,
                    CurUp = 0,
                    NextUp = DateTime.MaxValue
                });
            }
            else
                // Примечание.
                dp.StrikeNPC(npc, dmg, kb, crit);
        }
    }
    #endregion

    #region GetAtkRange - wuqigongjifanwei（xiangsu）
    /// <summary>
/// </summary>
    /// Примечание.
    public static float GetAtkRange(Item wpn, NPC target)
    {
        // Примечание.
        if (AutoAttack.BindMap.ContainsKey(wpn.type))
            return Config.RangeRng * 16 * Config.AtkDistMul;

        // Примечание.
        if (wpn.melee || (wpn.summon && !wpn.noMelee))
        {
            float scale = 1.0f;                     // Примечание.
            int baseW = (int)(32 * scale);
            int baseH = (int)(32 * scale);
            // Примечание.
            int dir = 1;
            Rectangle rect = new Rectangle(0, 0, baseW, baseH);
            if (dir == -1)
                rect.X -= rect.Width;

            // Примечание.
            if (wpn.useStyle == 1)      // Примечание.
            {
                if (dir == -1)
                    rect.X -= (int)(rect.Width * 0.2);
                rect.Width = (int)(rect.Width * 2);
                rect.Height = (int)(rect.Height * 1.4);
            }
            else if (wpn.useStyle == 3) // Примечание.
            {
                if (dir == -1)
                    rect.X -= (int)(rect.Width * 0.4);
                rect.Width = (int)(rect.Width * 1.4);
                rect.Height = (int)(rect.Height * 0.6);
            }
            // Примечание.
            float baseRange = (dir == 1) ? rect.Right : (rect.Left + rect.Width);
            float npcHalf = target.width / 2f;
            float range = baseRange + npcHalf;

            // Примечание.
            return Math.Min(range, 20 * 16);
        }

        // Примечание.
        return Config.RangeRng * 16 * Config.AtkDistMul;
    }
    #endregion

    #region FindTar - chazhaozuijindediduiNPC
    /// <summary>
/// </summary>
    /// Примечание.
    /// Примечание.
    /// Примечание.
    /// Примечание.
    internal static NPC? FindTar(Player plr, float range)
    {
        NPC? best = null;
        float bestDist = range;
        var npcs = ActiveNPCs;
        for (int i = npcs.Count - 1; i >= 0; i--)
        {
            NPC? n = npcs[i];
            if (n == null || !n.active) { npcs.RemoveAt(i); continue; }

            if (!PxUtil.InWorldBounds(n.Center, 200f)) continue;

            float d = n.Distance(plr.Center);
            // Примечание.
            bool canSee = !Config.CanSeeNpc || Collision.CanHitLine(plr.Center, 1, 1, n.Center, 1, 1);
            if (d < bestDist && canSee)
            {
                bestDist = d;
                best = n;
            }
        }
        return best;
    }
    #endregion

    #region Fire - fashezidingyidanmu
    /// Примечание.
    private static void Fire(DummyPlayer dp, Player plr, ProjSpawnCfg s, Vector2 baseVel, int shoot, int wpnDmg, float wpnKb, NPC? npc = null)
    {
        // Примечание.
        int type = s.Type > 0 ? s.Type : shoot;
        int dmg = s.Dmg >= 0 ? s.Dmg : wpnDmg;
        float kb = s.Kb >= 0 ? s.Kb : wpnKb;

        // Примечание.
        Vector2 off = PxUtil.GetRngVec(s.OffXY, Main.rand);
        Vector2 cen;
        if (s.NpcCenter && npc != null && npc.active)
            cen = npc.Center + PxUtil.ToPx(off);
        else
            cen = plr.Center + PxUtil.ToPx(off);

        // Примечание.
        float angDeg = PxUtil.GetRngFloat(s.Ang, Main.rand);
        Vector2 dir = baseVel.SafeNormalize(Vector2.Zero);
        if (dir == Vector2.Zero) dir = Vector2.UnitX;
        dir = dir.RotatedBy(angDeg * Math.PI / 180);

        // Примечание.
        Vector2 vel = PxUtil.GetRngVec(s.VelXY, Main.rand);
        float spd = s.Spd > 0 ? s.Spd : baseVel.Length();
        if (vel != Vector2.Zero)
            vel = PxUtil.ToPx(vel);
        else
            vel = dir * spd;

        // Примечание.
        var (stack, p1, p2) = PxUtil.GetMode(s.ModeArgs);
        List<Vector2> vels = new();    // Примечание.
        List<Vector2> poses = new();   // Примечание.

        // Примечание.
        switch (s.Mode)
        {
            case "pingxing": // Примечание.
                float step = p1;
                int start = -(stack - 1) / 2;
                for (int i = 0; i < stack; i++)
                    vels.Add(dir.RotatedBy((start + i) * step) * spd);
                break;
            case "sanshe": // Примечание.
                float total = p1 * (stack - 1);
                float angStart = -total / 2;
                for (int i = 0; i < stack; i++)
                    vels.Add(dir.RotatedBy(angStart + i * p1) * spd);
                break;
            case "yuanxing": // Примечание.
                for (int i = 0; i < stack; i++)
                {
                    float ang = MathHelper.TwoPi / stack * i;
                    vels.Add(new Vector2((float)Math.Cos(ang), (float)Math.Sin(ang)) * spd);
                }
                break;
            case "xialuo":
                float h = p1;
                for (int i = 0; i < stack; i++)
                {
                    float offX = Main.rand.Next(-(int)h, (int)h + 1);
                    Vector2 pos = new(cen.X + offX, cen.Y - h);
                    Vector2 tar;
                    if (npc != null && npc.active)
                    {
                        // Примечание.
                        tar = npc.Center + new Vector2(offX, 0) - pos;
                        if (tar != Vector2.Zero) tar.Normalize();
                    }
                    else
                    {
                        // Примечание.
                        tar = plr.Center + new Vector2(offX, 0) - pos;
                        if (tar != Vector2.Zero) tar.Normalize();
                    }
                    vels.Add(tar * spd);
                    poses.Add(pos);
                }
                break;
            case "xianxing":
                float stepX = p1, stepY = p2; // Примечание.
                for (int i = 0; i < stack; i++)
                {
                    Vector2 pos = cen + new Vector2(stepX * i, stepY * i) * 16f;
                    poses.Add(pos);
                    vels.Add(dir * spd);
                }
                break;
            default: // Примечание.
                vels.Add(dir * spd);
                break;
        }

        // Примечание.
        if (poses.Count == 0)
            for (int i = 0; i < vels.Count; i++) poses.Add(cen);

        // Примечание.
        for (int i = 0; i < vels.Count; i++)
        {
            // Примечание.
            var slot = Projectile.NewProjectile(plr.GetProjectileSource_Item(plr.inventory[Math.Clamp(dp.WeaponSlot, 0, plr.inventory.Length - 1)]),
                poses[i], vels[i], type, 0, kb, Main.myPlayer);
            if (slot < 0 || slot >= Main.maxProjectiles) continue;

            var proj = Main.projectile[slot];
            proj.timeLeft = s.Life;     // Примечание.
            proj.friendly = true;       // Примечание.

            // Примечание.
            dp.SyncProj((short)slot, proj.position, proj.velocity, type, 0, kb);

            // Примечание.
            List<ProjUpdCfg>? upList = null;
            if (s.UpList != null)
            {
                foreach (var upName in s.UpList)
                {
                    var list = LoadUpd(upName);
                    if (list != null)
                    {
                        if (upList == null) upList = new();
                        upList.AddRange(list);
                    }
                }
            }

            // Примечание.
            MyProj.Add(new ProjUpSt
            {
                fake = dp,
                Owner = dp.PlayerSlot,
                Idx = slot,
                Generation = Projectile.slotGenerations[slot],
                Dmg = dmg,
                Kb = kb,
                UpList = upList,
                CurUp = 0,
                NextUp = DateTime.UtcNow
            });
        }
    }

    /// Примечание.
    internal static bool TryShoot(DummyPlayer dp, NPC npc, Player plr, Item wpn, Vector2 aim, int wpnDmg, float wpnKb)
    {
        // Примечание.
        if (dp.ProjCycleIdx == null) dp.ProjCycleIdx = new Dictionary<int, int>();
        // Примечание.
        if (!BindMap.TryGetValue(wpn.type, out var names) || names.Count == 0) return false;

        // Примечание.
        int idx = dp.ProjCycleIdx.GetValueOrDefault(wpn.type);
        string projName = names[idx % names.Count];
        dp.ProjCycleIdx[wpn.type] = idx + 1;

        // Примечание.
        var spawn = LoadSpawn(projName);
        if (spawn == null) return false;

        // Примечание.
        Fire(dp, plr, spawn, aim, wpn.shoot, wpnDmg, wpnKb, npc);
        return true;
    }
    #endregion

    #region UpdateProj - danmugengxinshijian（pengzhuang+jieduangengxin）
    /// Примечание.
    public static void UpdateProj(ProjectileAiUpdateEventArgs args)
    {
        var proj = args.Projectile;
        if (proj == null || !proj.active) return;

        // Примечание.
        MyProj.RemoveAll(rec => rec.Idx == proj.whoAmI && (rec.fake == null || !rec.fake.Active));

        // Примечание.
        var rec = MyProj.FirstOrDefault(p => p != null
            && p.Idx == proj.whoAmI
            && p.Generation == Projectile.slotGenerations[proj.whoAmI]);
        if (rec == null) return;

        // Примечание.
        if (!proj.active)
        {
            MyProj.Remove(rec);
            return;
        }

        var dp = rec.fake;
        if (dp == null || !dp.Active)
        {
            MyProj.Remove(rec);   // Примечание.
            return;
        }

        // Примечание.
        var box = proj.Hitbox;
        box.Inflate(32, 32);       // Примечание.
        for (int i = 0; i < ActiveNPCs.Count; i++)
        {
            var n = ActiveNPCs[i];
            if (n == null || !n.active || n.life <= 0)
            {
                ActiveNPCs.RemoveAt(i);      // Примечание.
                continue;
            }

            if (!n.Hitbox.Intersects(box)) continue;
            int dmg = rec.Dmg > 0 ? rec.Dmg : 30;   // Примечание.
            dp.StrikeNPC(n, dmg, rec.Kb);           // Примечание.
            dp.KillProj((short)proj.whoAmI);        // Примечание.
            MyProj.Remove(rec);                     // Примечание.
            return;
        }

        // Примечание.
        if (rec.UpList != null && rec.CurUp < rec.UpList.Count && DateTime.UtcNow >= rec.NextUp)
        {
            var up = rec.UpList[rec.CurUp];
            bool changed = false;     // Примечание.

            // Примечание.
            if (up.NewId != 0 && up.NewId != proj.type)
            {
                proj.type = up.NewId;
                changed = true;
            }
            // ewaizengjiachixushijian
            if (up.PlusLife != 0)
            {
                proj.timeLeft += up.PlusLife;
                changed = true;
            }
            // Примечание.
            if (up.Spd > 0f && proj.velocity != Vector2.Zero)
            {
                proj.velocity = proj.velocity.SafeNormalize(Vector2.Zero) * up.Spd;
                changed = true;
            }
            // Примечание.
            if (!string.IsNullOrEmpty(up.VelXY) && up.VelXY != "0,0")
            {
                var v = PxUtil.ToVec(up.VelXY);
                if (v != Vector2.Zero) { proj.velocity = v; changed = true; }
            }

            // Примечание.
            if (up.TrkEn)
            {
                NPC? target = null;
                float bestSq = up.TrkRng * up.TrkRng * 256f; // Примечание.
                for (int i = 0; i < ActiveNPCs.Count; i++)
                {
                    var n = ActiveNPCs[i];
                    if (!n.active || n.life <= 0) continue;
                    float dSq = Vector2.DistanceSquared(proj.Center, n.Center);
                    if (dSq < bestSq)
                    {
                        bestSq = dSq;
                        target = n;
                    }
                }
                if (target != null)
                {
                    Vector2 toTar = target.Center - proj.Center;
                    if (toTar != Vector2.Zero) toTar.Normalize();
                    float curAng = (float)Math.Atan2(proj.velocity.Y, proj.velocity.X);
                    float tarAng = (float)Math.Atan2(toTar.Y, toTar.X);
                    float delta = PxUtil.NormAng(tarAng - curAng);        // Примечание.
                    float maxDelta = MathHelper.ToRadians(up.MaxAng);     // Примечание.
                    delta = MathHelper.Clamp(delta, -maxDelta, maxDelta);
                    float newAng = curAng + delta * up.TrkStr;            // Примечание.
                    Vector2 newVel = new Vector2((float)Math.Cos(newAng), (float)Math.Sin(newAng)) * proj.velocity.Length();
                    if (newVel != proj.velocity)
                    {
                        proj.velocity = newVel;
                        changed = true;
                    }
                }
            }

            // Примечание.
            if (up.Rot != 0f)
            {
                proj.velocity = proj.velocity.RotatedBy(up.Rot * Math.PI / 180);
                changed = true;
            }
            // weizhipianyi
            if (!string.IsNullOrEmpty(up.OffXY) && up.OffXY != "0,0")
            {
                proj.position += PxUtil.ToVec(up.OffXY);
                changed = true;
            }
            // Примечание.
            if (up.Rad > 0f)
            {
                float ang = (float)(DateTime.UtcNow.Ticks % 360) * MathHelper.Pi / 180;
                proj.position += new Vector2((float)Math.Cos(ang), (float)Math.Sin(ang)) * up.Rad * 16f;
                changed = true;
            }
            // Примечание.
            foreach (var kv in up.AI)
                if (kv.Key < proj.ai.Length) { proj.ai[kv.Key] = kv.Value; changed = true; }

            // Примечание.
            if (up.Dmg != 0) { rec.Dmg = up.Dmg; changed = true; }
            if (up.Kb != 0f) { rec.Kb = up.Kb; changed = true; }

            // Примечание.
            if (changed)
                dp.SyncProj((short)rec.Idx, proj.position, proj.velocity, proj.type, 0, rec.Kb);

            // Примечание.
            rec.CurUp++;
            rec.NextUp = DateTime.UtcNow.AddMilliseconds(up.Intvl);
        }
    }
    #endregion

    #region wuqibangdingguanli
    /// Примечание.
    private static List<ProjWeaponBind> LoadBinds()
    {
        if (!File.Exists(BindFile)) return new();                     // Примечание.zefanhuikongliebiao
        var json = File.ReadAllText(BindFile);                        // Примечание.
        return JsonConvert.DeserializeObject<List<ProjWeaponBind>>(json) ?? new(); // Примечание.
    }

    /// Примечание.
    private static void SaveBinds(List<ProjWeaponBind> binds)
    {
        var json = JsonConvert.SerializeObject(binds, Formatting.Indented); // Примечание.
        File.WriteAllText(BindFile, json);                                 // Примечание.
    }

    /// Примечание.
    public static void RefreshMap()
    {
        BindMap.Clear();                                          // Примечание.
        var binds = LoadBinds();                                  // Примечание.
        foreach (var b in binds)
        {
            if (string.IsNullOrWhiteSpace(b.Ids)) continue;       // Примечание.
            var ids = b.Ids.Split(',', StringSplitOptions.RemoveEmptyEntries); // Примечание.
            foreach (var idStr in ids)
            {
                if (!int.TryParse(idStr.Trim(), out int id)) continue; // Примечание.
                if (!BindMap.ContainsKey(id)) BindMap[id] = new List<string>(); // Примечание.

                // Примечание.
                foreach (var name in b.Names)
                    if (!BindMap[id].Contains(name))
                        BindMap[id].Add(name);
            }
        }
    }

    /// Примечание.
    public static void SetDefBind()
    {
        if (File.Exists(BindFile)) return;                        // Примечание.
        var def = new List<ProjWeaponBind>                        // Примечание.
        {
            new() { Ids = $"{ItemID.Tsunami}", Names = new() { "lingyejian" } },
            new() { Ids = $"{ItemID.DaedalusStormbow}", Names = new() { "shengjian", "luoxing" } },
            new() { Ids = $"{ItemID.StarWrath}", Names = new() { "kuangxingzhinu" } },
            new() { Ids = $"{ItemID.BubbleGun}", Names = new() { "paopaoqiang" } }
        };
        SaveBinds(def);                                            // Примечание.
    }
    #endregion

    #region danmushengchengpeizhiguanli
    /// Примечание.
    private static string SpawnPath(string name) => Path.Combine(CfgDir, name + ".json");

    /// Примечание.
    public static void SaveSpawn(string name, ProjSpawnCfg cfg)
    {
        var json = JsonConvert.SerializeObject(cfg, Formatting.Indented);
        File.WriteAllText(SpawnPath(name), json);
        SpawnCache[name] = cfg;  // Примечание.
    }

    /// Примечание.
    public static ProjSpawnCfg? LoadSpawn(string name)
    {
        if (SpawnCache.TryGetValue(name, out var cfg)) return cfg;   // Примечание.
        var path = SpawnPath(name);
        if (!File.Exists(path)) return null;                         // wenjianbucunzai
        cfg = JsonConvert.DeserializeObject<ProjSpawnCfg>(File.ReadAllText(path));
        if (cfg != null) SpawnCache[name] = cfg;                     // Примечание.
        return cfg;
    }

    /// Примечание.
    public static void SetDefault()
    {
        var defaults = new Dictionary<string, ProjSpawnCfg>          // Примечание.
        {
            ["lingyejian"] = new() { Type = ProjectileID.IchorArrow, Life = 180, Mode = "sanshe", ModeArgs = "5,0.1" },
            ["shengjian"] = new() { Type = ProjectileID.HolyArrow, Life = 240, Mode = "xialuo", ModeArgs = "6,400" },
            ["luoxing"] = new() { Type = ProjectileID.HallowStar, Life = 240, Mode = "yuanxing", ModeArgs = "6,400" },
            ["kuangxingzhinu"] = new() { Type = ProjectileID.StarWrath, Life = 180, Mode = "xialuo", ModeArgs = "5,400,600" },
            ["paopaoqiang"] = new() { Type = ProjectileID.Bubble, Life = 120, Mode = "sanshe", ModeArgs = "3,0.1" }
        };

        foreach (var kv in defaults)
            if (!File.Exists(SpawnPath(kv.Key)))                     // Примечание.
                SaveSpawn(kv.Key, kv.Value);
    }
    #endregion

    #region danmugengxinpeizhiguanli
    /// Примечание.
    private static string UpdPath(string name) => Path.Combine(UpdDir, name + ".json");

    /// Примечание.
    public static void SaveUpd(string name, List<ProjUpdCfg> list)
    {
        var json = JsonConvert.SerializeObject(list, Formatting.Indented);
        File.WriteAllText(UpdPath(name), json);
        UpdCache[name] = list;                                      // Примечание.
    }

    /// Примечание.
    public static List<ProjUpdCfg>? LoadUpd(string name)
    {
        if (UpdCache.TryGetValue(name, out var list)) return list;
        var path = UpdPath(name);
        if (!File.Exists(path)) return null;
        list = JsonConvert.DeserializeObject<List<ProjUpdCfg>>(File.ReadAllText(path));
        if (list != null) UpdCache[name] = list;
        return list;
    }

    /// Примечание.
    public static void SetDefUpd()
    {
        var defs = new Dictionary<string, List<ProjUpdCfg>>
        {
            ["zhuizong"] = new() { new() { Intvl = 300, Homing = 0.08f, Spd = 12 }, new() { Intvl = 400, Homing = 0.12f, Spd = 16 } },
            ["jiasu"] = new() { new() { Intvl = 200, Spd = 18 }, new() { Intvl = 200, Spd = 24 } },
            ["fenlie"] = new() { new() { Intvl = 100, NewId = ProjectileID.Bullet, Spd = 10 } },
            ["xuanzhuan"] = new() { new() { Intvl = 100, Rot = 15f, Rad = 1f } },
            ["qiangzhuizong"] = new() { new() { Intvl = 150, TrkEn = true, TrkStr = 0.15f, TrkRng = 200, MaxAng = 30, Spd = 20 } },
            ["bianshanghai"] = new() {
            new() { Intvl = 300, Dmg = 50, Kb = 8f },
            new() { Intvl = 300, Dmg = 80, Kb = 12f },
            new() { Intvl = 300, Dmg = 120, Kb = 15f }},
            ["bianAI"] = new() {
            new() { Intvl = 200, AI = new Dictionary<int, float> { { 0, 100f } } },
            new() { Intvl = 200, AI = new Dictionary<int, float> { { 0, 200f }, { 1, 50f } } }},
            ["bianxiangliang"] = new() {
            new() { Intvl = 300, VelXY = "5,0", Spd = 0 },
            new() { Intvl = 300, VelXY = "-5,0" },
            new() { Intvl = 300, VelXY = "0,8" }},
            ["yanchang"] = new() {
            new() { Intvl = 500, PlusLife = 60 },
            new() { Intvl = 500, PlusLife = 60 }},
            ["zhendang"] = new() {
            new() { Intvl = 200, VelXY = "-8,0" },
            new() { Intvl = 200, VelXY = "8,0" },
            new() { Intvl = 200, VelXY = "-8,0" }},
            ["biansu"] = new() {
            new() { Intvl = 300, Spd = 20 },
            new() { Intvl = 300, Spd = 8 },
            new() { Intvl = 300, Spd = 20 }},
            ["zhuizongfenlie"] = new() {
            new() { Intvl = 600, TrkEn = true, TrkStr = 0.05f, Spd = 8 },
            new() { NewId = ProjectileID.Bullet, Spd = 12, Dmg = 30 }},
        };
        foreach (var kv in defs)
            if (!File.Exists(UpdPath(kv.Key)))
                SaveUpd(kv.Key, kv.Value);
    }
    #endregion

    #region chushihuayuzhongzai
    /// Примечание.
    public static void Init()
    {
        if (!Directory.Exists(CfgDir)) Directory.CreateDirectory(CfgDir); // Примечание.
        if (!Directory.Exists(UpdDir)) Directory.CreateDirectory(UpdDir); // Примечание.
        SetDefBind();       // Примечание.
        SetDefault();      // Примечание.
        SetDefUpd();        // Примечание.
        // Примечание.
        if (!File.Exists(HelpFile)) CreateHelp();
    }

    /// Примечание.
    public static void Reload()
    {
        SpawnCache.Clear(); // Примечание.
        UpdCache.Clear();   // Примечание.
        BindMap.Clear();    // Примечание.

        WeaponName();       // Примечание.
        ProjName();         // Примечание.
        RefreshMap();       // Примечание.
    }
    #endregion

    #region zidongbuquanmingchengheshuoming
    /// Примечание.
    public static void WeaponName()
    {
        if (!File.Exists(BindFile)) return;
        var binds = LoadBinds();
        bool changed = false;
        foreach (var b in binds)
        {
            b.Name = string.Empty;
            if (string.IsNullOrEmpty(b.Name))
            {
                // Примечание.
                var first = b.Ids.Split(',')[0].Trim();
                if (int.TryParse(first, out int id))
                    b.Name = Lang.GetItemNameValue(id);    // Примечание.
                else
                    b.Name = "weizhi";
                changed = true;
            }
        }
        if (changed) SaveBinds(binds);                    // Примечание.
    }

    /// Примечание.
    public static void ProjName()
    {
        // Примечание.
        var files = Directory.GetFiles(CfgDir, "*.json");
        foreach (var file in files)
        {
            var json = File.ReadAllText(file);
            var cfg = JsonConvert.DeserializeObject<ProjSpawnCfg>(json);
            if (cfg == null) continue;

            string name = Path.GetFileNameWithoutExtension(file);
            SpawnCache[name] = cfg;

            // Примечание.
            cfg.Name = string.Empty;
            cfg.Desc = string.Empty;
            bool needSave = false;

            if (string.IsNullOrEmpty(cfg.Name))
            {
                cfg.Name = cfg.Type > 0 ? Lang.GetProjectileName(cfg.Type).Value : "jichengwuqi";
                needSave = true;
            }
            if (string.IsNullOrEmpty(cfg.Desc))
            {
                cfg.Desc = SpawnDesc(cfg);
                needSave = true;
            }

            if (needSave)
                File.WriteAllText(file, JsonConvert.SerializeObject(cfg, Formatting.Indented));
        }

        // Примечание.
        if (!Directory.Exists(UpdDir)) return;
        var updFiles = Directory.GetFiles(UpdDir, "*.json");
        foreach (var file in updFiles)
        {
            var json = File.ReadAllText(file);
            var list = JsonConvert.DeserializeObject<List<ProjUpdCfg>>(json);
            if (list == null) continue;

            string upName = Path.GetFileNameWithoutExtension(file);
            UpdCache[upName] = list;

            bool needSave = false;
            foreach (var up in list)
            {
                // Примечание.
                up.Name = string.Empty;
                up.Desc = string.Empty;

                if (string.IsNullOrEmpty(up.Name))
                {
                    up.Name = up.NewId > 0 ? Lang.GetProjectileName(up.NewId).Value : "jichengwuqi";
                    needSave = true;
                }

                if (string.IsNullOrEmpty(up.Desc))
                {
                    up.Desc = UpdDesc(up);
                    needSave = true;
                }
            }
            if (needSave)
                File.WriteAllText(file, JsonConvert.SerializeObject(list, Formatting.Indented));
        }
    }
    /// Примечание.
    private static string SpawnDesc(ProjSpawnCfg s)
    {
        var (cnt, p1, p2) = PxUtil.GetMode(s.ModeArgs);
        string baseName = !string.IsNullOrEmpty(s.Name) ? s.Name : (s.Type > 0 ? $"ID{s.Type}" : "jichengwuqi");
        // Примечание.
        string mode = s.Mode switch
        {
            "danfa" => $"danfa {baseName}",
            "pingxing" => cnt == 1 ? $"danfa {baseName}" : $"pingxing {cnt}mei{baseName}，jiange{p1 * 57.3:F1}°",
            "sanshe" => cnt == 1 ? $"danfa {baseName}" : $"shanxing {cnt}mei{baseName}，zong{(cnt - 1) * p1 * 57.3:F1}°",
            "yuanxing" => $"yuanxing {cnt}mei{baseName}",
            "xialuo" => $"xialuo {cnt}mei{baseName}，gaodu{p1:F0}",
            "xianxing" => cnt == 1 ? $"danfa {baseName}" : $"xianxing {cnt}mei{baseName}，pianyi({p1:F1},{p2:F1})ge/mei",
            _ => $"fashe {baseName}"
        };
        // Примечание.
        string dmg = s.Dmg >= 0 ? $"shanghai{s.Dmg}" : "shanghaijichengwuqi";
        string kb = s.Kb >= 0 ? $"jitui{s.Kb:F1}" : "jituijichengwuqi";
        string spd = s.Spd > 0 ? $"sudu{s.Spd}xiangsu/zhen" : "sudujichengwuqi";
        string life = $"chixu{s.Life}zhen";
        string upd = (s.UpList != null && s.UpList.Count > 0) ? $"gengxin:{string.Join(",", s.UpList)}" : "";
        return $"{mode}；{dmg}；{kb}；{spd}；{life}。{upd}".TrimEnd('。');
    }

    /// Примечание.
    private static string UpdDesc(ProjUpdCfg u)
    {
        var parts = new List<string>();
        string name = !string.IsNullOrEmpty(u.Name) ? u.Name : $"ID{u.NewId}";
        if (u.NewId != 0) parts.Add($"bian{name}");
        if (u.Dmg != 0) parts.Add($"shanghai{u.Dmg}");
        if (u.Kb != 0) parts.Add($"jitui{u.Kb:F1}");
        if (u.Spd != 0) parts.Add($"sudu{u.Spd:F1}");
        if (!string.IsNullOrEmpty(u.VelXY) && u.VelXY != "0,0") parts.Add($"fangxiang{u.VelXY}");
        if (u.PlusLife != 0) parts.Add($"jiashi{u.PlusLife}");
        if (u.Rot != 0) parts.Add($"xuan{u.Rot * 60 / 360:F1}quan/miao");
        if (u.Rad != 0) parts.Add($"banjing{u.Rad}ge");
        if (u.Homing > 0) parts.Add($"jiuzhuizong{u.Homing * 100:F0}%");
        if (u.AI.Count > 0) parts.Add($"AI:{string.Join(",", u.AI.Select(kv => $"ai[{kv.Key}]={kv.Value}"))}");
        if (u.TrkEn) parts.Add($"zhuizong({u.TrkRng}ge,{u.TrkStr * 100:F0}%,{u.MaxAng}°/zhen)");
        if (parts.Count == 0) return "wubianhua";
        return $"mei{u.Intvl}haomiao，" + string.Join("，", parts);
    }
    #endregion

    #region shengchengshiyongshuomingwenjian
    /// Примечание.
    public static void CreateHelp()
    {
        if (File.Exists(HelpFile)) return; // Примечание.

        var sb = new StringBuilder();
        sb.AppendLine("═════════════════════════════════");
        sb.AppendLine("                    jiarenchajian - danmuxitongshiyongshuoming");
        sb.AppendLine("═════════════════════════════════");
        sb.AppendLine();
        sb.AppendLine("【yi、mulujiegou】");
        sb.AppendLine($"  danmukugenmulu：{AutoAttack.CfgDir}");
        sb.AppendLine("  ├─ wuqibangding.json          ← wuqiID → danmupeizhimingyingshe");
        sb.AppendLine("  ├─ danmupeizhiming.json        ← danmushengchengpeizhi（duoge）");
        sb.AppendLine("  └─ gengxindanmu/                  ← danmugengxinjieduanpeizhi（zimulu）");
        sb.AppendLine();
        sb.AppendLine("【er、wuqibangdingpeizhi（wuqibangding.json）】");
        sb.AppendLine("  geshishili：");
        sb.AppendLine("  [");
        sb.AppendLine("    {");
        sb.AppendLine("      \"wupinming\": \"haixiao\",         // kexuan，zidongbuquan");
        sb.AppendLine("      \"wupinID\": \"2623\",        // zhichiduogeID，yongdouhaofenge，ru \"2623,2624\"");
        sb.AppendLine("      \"danmuliebiao\": [\"lingyejian\"]    // danmupeizhiwenjianming（buhan.json），keduoge，yicixunhuan");
        sb.AppendLine("    }");
        sb.AppendLine("  ]");
        sb.AppendLine();
        sb.AppendLine("【san、danmushengchengpeizhi（*.json）】");
        sb.AppendLine("  ziduanshuoming：");
        sb.AppendLine("  - danmuming ---- xianshimingcheng，zidongbuquan");
        sb.AppendLine("  - danmuID ---- danmuleixing，tian 0 huofushuzejichengwuqiyuanyoudanmu");
        sb.AppendLine("  - shanghai / jitui ---- -1 biaoshijichengwuqishuxing，>=0 qiangzhishiyongpeizhizhi");
        sb.AppendLine("  - chixushijianzhen ---- danmucunzaishijian（1miao=60zhen）");
        sb.AppendLine("  - fashesudu ---- 0zejichengwuqisudu（xiangsu/zhen）");
        sb.AppendLine("  - suduxiangliangXY/ge ---- gudingsuduxiangliang，ru \"10,0\"；huosuijifanwei \"xMin,xMax,yMin,yMax\"，ru \"5,10,0,5");
        sb.AppendLine("  - fashepianyiXY/ge ---- gudingpianyi，ru \"2,0\"；huosuijifanwei \"xMin,xMax,yMin,yMax\"，ru \"-5,5,0,0");
        sb.AppendLine("  - fashejiaodu ---- gudingjiaodu（du），ru \"30\"；huosuijifanwei \"min,max\"，ru \"-15,15");
        sb.AppendLine("  - moshi ---- danfa / pingxing / sanshe / yuanxing / xialuo / xianxing");
        sb.AppendLine("  - moshicanshu ---- geshi \"shuliang,canshu1,canshu2\"");
        sb.AppendLine("      - pingxing：canshu1 = xianglindanmujiaoduzengliang（hudu），ru \"5,0.1\" biaoshi5zhi，jiange5.73°");
        sb.AppendLine("      - sanshe：canshu1 = xianglindanmujiaoduzengliang（hudu），ru \"5,0.2\" biaoshi5zhi，zongjiaoduyue45.8°");
        sb.AppendLine("      - yuanxing：zhixushuliang，ru \"8\" biaoshi8zhijunyunyiquan");
        sb.AppendLine("      - xialuo：canshu1 = xialuogaodu（xiangsu），ru \"6,400\" biaoshi6zhijian，cong400xiangsugaosuijilaxia");
        sb.AppendLine("      - xianxing：canshu1 = Xfangxiangpianyi（ge），canshu2 = Yfangxiangpianyi（ge），ru \"5,2,1\" biaoshi5meidanmu，meimeixiangyoupianyi2ge、xiangxiapianyi1ge");
        sb.AppendLine("      - danfa：moshicanshuwuxiao，zhifashe1mei");
        sb.AppendLine("  - gengxinliebiao ---- gengxinpeizhiwenjianmingshuzu（buhan.json），anshunxuzhixing");
        sb.AppendLine();
        sb.AppendLine("【si、danmugengxinpeizhi（gengxindanmu/*.json）】");
        sb.AppendLine("  shiyigeJSONshuzu，meigeyuansudaibiaoyigegengxinjieduan：");
        sb.AppendLine("  [");
        sb.AppendLine("    {");
        sb.AppendLine("      \"danmuming\": \"zhuizongdanmu\",");
        sb.AppendLine("      \"xindanmuID\": 0,              // 0buxiugai，>0zegenghuan（qingwushiyongfushu）");
        sb.AppendLine("      \"shanghai\": 40,                 // 0buxiugai");
        sb.AppendLine("      \"jitui\": 5.0,");
        sb.AppendLine("      \"gengxinjiangehaomiao\": 500,        // jieduanchixushijian");
        sb.AppendLine("      \"jiashizhen\": 0,                // danmuzongcunzaishijianzengjia");
        sb.AppendLine("      \"xinsudu\": 12.0,             // fashesudu");
        sb.AppendLine("      \"xinsuduxiangliang\": \"0,0\",        // suduxiangliang（youxianjigaoyubiaoliang）");
        sb.AppendLine("      \"weizhipianyi\": \"0,0\",          // meicigengxinshiweizhipianyi（ge）");
        sb.AppendLine("      \"xuanzhuanjiaodu\": 15.0,           // meijieduanxuanzhuanjiaodu（du）");
        sb.AppendLine("      \"banjingpianyi\": 1.0,            // yuanzhouyundongbanjing（ge）");
        sb.AppendLine("      \"qiyongzhuizong\": true,           // shifouzhuizongzuijindiduiNPC");
        sb.AppendLine("      \"zhuizongqiangdu\": 0.08,           // meizhenzhuanxiangqiangdu（0~1）");
        sb.AppendLine("      \"zhuizongfanweige\": 120,          // zhuizongyouxiaofanwei");
        sb.AppendLine("      \"zuidazhuanxiangdu\": 15,           // meizhenzuidazhuanxiangjiaodu（du）");
        sb.AppendLine("      \"AIfuzhi\": {}               // xiugaidanmudeai[0~3]shuzu");
        sb.AppendLine("    }");
        sb.AppendLine("  ]");
        sb.AppendLine();
        sb.AppendLine("【wu、zhuyishixiang】");
        sb.AppendLine("  1. suoyouwenjianbianmajunwei UTF-8，zhichizhongwen。");
        sb.AppendLine("  2. danmushengchengshishanghaigudingwei0，shijishanghaiyou“shanghai”ziduanjueding（pengzhuangshiyoujiarenzaocheng）。");
        sb.AppendLine("  3. gengxinjieduananshunxuzhixing，wanchenghoujinruxiayijieduan，quanbuwanchenghoubuzaigengxin。");
        sb.AppendLine("  4. zhuizonggongnengmeizhenzhuanxiang，qiangduguogaohuidaozhidanmudoudong，jianyi0.05~0.15。");
        sb.AppendLine("  5. zhongzaimingling：/reload");
        sb.AppendLine("═════════════════════════════════");

        File.WriteAllText(HelpFile, sb.ToString(), Encoding.UTF8);
        TShock.Log.ConsoleInfo($"[{PluginName}] yichuangjiandanmuxitongshiyongshuoming：{HelpFile}");
    }
    #endregion
}
#endregion

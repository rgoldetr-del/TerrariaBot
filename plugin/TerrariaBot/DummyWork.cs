extern alias TrAlias;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using TShockAPI;
using TrAlias.TrProtocol.NetPackets;
using static FakePlayer.Plugin;
using static FakePlayer.PxUtil;
using Color = Microsoft.Xna.Framework.Color;
using PlayerControlData = TrAlias.TrProtocol.Models.PlayerControlData;
using PlayerControls = TrAlias.TrProtocol.NetPackets.PlayerControls;
using PlayerMiscData1 = TrAlias.TrProtocol.Models.PlayerMiscData1;
using PlayerMiscData2 = TrAlias.TrProtocol.Models.PlayerMiscData2;
using PlayerMiscData3 = TrAlias.TrProtocol.Models.PlayerMiscData3;
using DoorAction = TrAlias.TrProtocol.Models.DoorAction;
using Point = Microsoft.Xna.Framework.Point;
using SyncEquipment = TrAlias.TrProtocol.NetPackets.SyncEquipment;
using TrColor = TrAlias.Microsoft.Xna.Framework.Color;
using TrVector2 = TrAlias.Microsoft.Xna.Framework.Vector2;
using Point16 = TrAlias.Terraria.DataStructures.Point16;
using Vector2 = Microsoft.Xna.Framework.Vector2;

namespace FakePlayer;
using static FakePlayer.TileUtil;

/// <summary>
/// jiarenxingdongluoji（yidong、gongji、tugejiaohu、paichideng）
/// </summary>
internal static class DummyWork
{
    #region DoWork - zhuxingweirukou
    /// <summary>
    /// jiarenmeizhendezhuxingweirukou（yidong、gongji、gongzuo、chuansong）
    /// </summary>
    /// <param name="dp">yaokongzhidejiarenwanjiashili</param>
    public static void DoWork(DummyPlayer dp)
    {
        // huoqujiarenduiyingde Terraria wanjiaduixiang
        var plr = dp.TSPlayer.TPlayer;
        if (plr == null) return;

        // Смертность и респаун: без босса — мгновенно, при боссе — ждём таймер.
        if (plr.dead) { HandleDead(dp, plr); return; }
        SimulateIncomingDamage(dp, plr);
        if (plr.dead) { HandleDead(dp, plr); return; }

        // Отложенная проверка применения роли (сервер применяет SyncEquipment из сети с задержкой).
        if (dp.VerifyEquipTicks > 0 && --dp.VerifyEquipTicks == 0)
        {
            string role = dp.VerifyEquipRole ?? "";
            string server0 = "(air)";
            if (plr.inventory != null && plr.inventory.Length > 0 && !plr.inventory[0].IsAir)
                server0 = $"{plr.inventory[0].type}x{plr.inventory[0].stack}(dmg={plr.inventory[0].damage})";
            var chosen = plr.inventory != null && dp.WeaponSlot >= 0 && dp.WeaponSlot < plr.inventory.Length
                ? plr.inventory[dp.WeaponSlot] : null;
            string chosenDesc = chosen != null && !chosen.IsAir
                ? $"{chosen.type}x{chosen.stack}(dmg={chosen.damage})" : "(air)";
            Plugin.Log($"[bt] equip-verify slot={dp.PlayerSlot} name='{dp.TSPlayer?.Name}' role='{role}' " +
                       $"serverItem0={server0} selected={plr.selectedItem} chosenSlot={dp.WeaponSlot} chosenItem={chosenDesc}");
            dp.VerifyEquipRole = null;
        }

        // Копка инструментом (задача 3): прогресс/завершение тайла (дроп спавнится в TileDigger).
        TileDigger.Tick(dp, plr);

        // Получить цель следования (может быть null)
        var plr2 = dp.Follow;

        // Если Follow нет — сбрасываем путь (он был для follow), но не трогаем путь автономной цели.
        if (plr2 == null && !GoalDriver.IsActive(dp) && PathExecutor.HasActivePath(dp))
            PathExecutor.ClearPath(dp);

        // 1. quedingyidongmubiaodianhegongjimubiao NPC
        Vector2 tarPos; NPC? npc;
        GetTaget(dp, plr, plr2, out tarPos, out npc);

        // Режим удержания позиции: стоим на месте, но отбиваемся от врагов.
        bool hold = dp.HoldPosition;
        if (hold)
        {
            tarPos = plr.position;
            // npc НЕ обнуляем — бот должен защищаться, даже стоя на месте.
            if (PathExecutor.HasActivePath(dp)) PathExecutor.ClearPath(dp);
        }



        // Явный прыжок по команде (JUMP): удерживаем прыжок несколько вызовов.
        bool jumpNow = dp.JumpFrames > 0;

        // 2. yidongkasijiance（ruguokazhubingchuansongchenggong，zetiaoguobenciyidong）
        bool proceed = Stuck(dp, plr, hold ? null : plr2, npc, ref tarPos);
        if (!proceed && !jumpNow) return;

        // 3. goujianwanjiakongzhishujubaosuoxudejiegou
        var ctrl = new PlayerControlData();   // jichukongzhi（zuoyou、tiaoyue、shiyongwupindeng）
        var misc1 = new PlayerMiscData1();    // zaxiangshuju1（rushifouyousudu）
        var misc2 = new PlayerMiscData2();    // zaxiangshuju2（xuanting、tiaoyuexiangguan）
        var misc3 = new PlayerMiscData3();    // zaxiangshuju3（zidonglianfa、shangcishiyongwupinchenggongdeng）

        // danmuduobi（yingxiangyidongmubiaodianhekongzhibiaozhi）
        Dodge(dp, plr, npc, ref tarPos, ref ctrl, ref misc2);

        // jichenggensuimubiaodesudu（rangjiarendeyidonggengpinghua）
        var vel = plr2?.TPlayer?.velocity ?? plr.velocity;
        if (vel.LengthSquared() > 0.01f) misc1.HasVelocity = true;

        // yidongjuece（shuipingyidong、tiaoyue、feixing）
        ApplyMove(dp, plr, tarPos, ref vel, ref ctrl, ref misc1, ref misc2);

        // Явный прыжок по команде (JUMP): перекрываем управление и держим прыжок.
        if (jumpNow)
        {
            dp.JumpFrames--;
            Jump(plr, ref ctrl, ref misc2);
            ctrl.ControlDown = false;
            misc2.TryHoveringDown = false;
        }


        // gongjifenzhi（cunzaididui NPC qiekeyigongji） / копка (задача 3): анимация и запрет движения.
        bool digging = TileDigger.Active(dp);
        byte SelSlot = (byte)Math.Clamp(digging && dp.DigToolSlot >= 0 ? dp.DigToolSlot : dp.WeaponSlot, 0, plr.inventory.Length - 1);
        if (digging)
        {
            // Во время копки стоим на месте и «машем» инструментом в сторону тайла.
            ctrl.ControlLeft = ctrl.ControlRight = false;
            ctrl.ControlJump = ctrl.ControlUp = false;
            dp.BlockedTimer = 0;
            bool faceRight = (dp.DigX * 16 + 8) > plr.Center.X;
            ctrl.FaceDirection = faceRight;
            plr.ChangeDir(faceRight ? 1 : -1);
            Vector2 aim = new Vector2(dp.DigX * 16 + 8, dp.DigY * 16 + 8) - plr.Center;
            plr.itemRotation = (float)Math.Atan2(aim.Y * plr.direction, aim.X * plr.direction);
            ctrl.IsUsingItem = true;
            misc3.AutoReuseAllWeapons = true;
            misc3.LastItemUseAttemptSuccess = true;
            if (dp.DigSwingCD <= 0)
            {
                var tool = plr.inventory[Math.Clamp(dp.DigToolSlot, 0, plr.inventory.Length - 1)];
                int swing = Math.Max(1, tool.useAnimation);   // ванильный темп замаха
                plr.itemAnimation = swing;
                plr.itemTime = Math.Max(1, tool.useTime);
                dp.DigSwingCD = swing;
                dp.SendPacket(new ItemAnimation
                {
                    PlayerSlot = dp.PlayerSlot,
                    Animation = (short)plr.itemAnimation,
                    Rotation = plr.itemRotation
                });
                dp.SendPacket(new ItemUseSound { PlayerSlot = dp.PlayerSlot });
                dp.SendPacket(new SyncTilePicking
                {
                    PlayerSlot = dp.PlayerSlot,
                    Position = new Point16((short)dp.DigX, (short)dp.DigY),
                    Damage = (byte)Math.Min(255, dp.DigPower),
                });
            }
        }
        else if (npc != null && AutoAttack.TryAtk(dp, npc))
        {
            ctrl.IsUsingItem = true;
            misc3.AutoReuseAllWeapons = true;
            misc3.LastItemUseAttemptSuccess = true;

            bool faceRight = npc.Center.X > plr.Center.X;
            ctrl.FaceDirection = faceRight;
            plr.ChangeDir(faceRight ? 1 : -1);

            Vector2 aimDir = npc.Center - plr.Center;
            plr.itemRotation = (float)Math.Atan2(aimDir.Y * plr.direction, aimDir.X * plr.direction);

            var wpn = plr.inventory[plr.selectedItem];
            if (wpn != null && !wpn.IsAir)
                plr.itemAnimation = wpn.useAnimation;

            dp.SendPacket(new ItemAnimation
            {
                PlayerSlot = dp.PlayerSlot,
                Animation = (short)plr.itemAnimation,
                Rotation = plr.itemRotation
            });
            dp.SendPacket(new ItemUseSound { PlayerSlot = dp.PlayerSlot });
        }

        // tongyifasongwanjiakongzhibao（baohanwupinshiyongbiaozhi）
        dp.SendPacket(new PlayerControls
        {
            PlayerSlot = dp.PlayerSlot,
            Position = new TrVector2(plr.position.X, plr.position.Y),
            Velocity = new TrVector2(vel.X,vel.Y),
            SelectedItem = SelSlot,
            PlayerControlData = ctrl,
            PlayerMiscData1 = misc1,
            PlayerMiscData2 = misc2,
            PlayerMiscData3 = misc3,
        });
    }

    #endregion

    #region GetTaget - huoquxingdongmubiao
    private static void GetTaget(DummyPlayer dp, Player p, TSPlayer? p2, out Vector2 tarPos, out NPC? npc)
    {
        // Автономная цель (GATHER / FIGHT / EXPLORE) имеет приоритет над follow/roam.
        if (GoalDriver.IsActive(dp))
        {
            tarPos = p.Center;
            npc = null;
            GoalDriver.Drive(dp, p, ref tarPos, ref npc);
            return;
        }

        // ----- yidongmubiao -----
        // Если идём за игроком:
        //   - далеко от него (> 12 тайлов) — сначала догоняем, мобов игнорируем
        //   - близко — можно отбиваться, но только в радиусе ~16 тайлов от бота
        NPC? candidate = null;
        if (p2?.TPlayer != null)
        {
            float distToP2 = Vector2.Distance(p.Center, p2.TPlayer.Center) / 16f;
            if (distToP2 > Math.Max(12f, Config.StopDist * 2f))
            {
                candidate = null;
            }
            else
            {
                float combatRangePx = Math.Min(Math.Max(Config.NpcRange, 8), 16) * 16f;
                candidate = AutoAttack.FindTar(p, combatRangePx);
            }
        }
        else
        {
            candidate = Config.RoamAttack ? AutoAttack.FindTar(p, Config.NpcRange * 16f) : null;
        }
        npc = candidate;

        if (npc != null && npc.active)
        {
            // xianjiancha NPC zhongxinshifouzaishijienei（liu 100 gehuanchong）
            int tileX = (int)(npc.Center.X / 16);
            int tileY = (int)(npc.Center.Y / 16);
            if (!WorldGen.InWorld(tileX, tileY, 100) || IsSky(npc) || IsBanNpc(npc))
            {
                // ruguo NPC chaochushijie，bukezuoweimubiao
                tarPos = p.Center;
                npc = null;
            }
            else if (npc.boss)
            {
                // shiboss baochigongjijuli
                tarPos = BoxEdge(npc, p.Center, Config.StopDist);
            }
            else
            {
                // bushiboss zhijietieliangan
                tarPos = npc.Center;
            }
        }
        else if (p2 != null)
        {
            var tPlayer = p2.TPlayer;
            int tx = (int)(tPlayer.Center.X / 16f);
            int ty = (int)(tPlayer.Center.Y / 16f);
            var targetPt = new Point(tx, ty);

            bool targetMoved = Math.Abs(dp.PathTargetPoint.X - tx) > 3 || Math.Abs(dp.PathTargetPoint.Y - ty) > 3;
            bool needRecalc = !PathExecutor.HasActivePath(dp)
                              || targetMoved
                              || Plugin.Tick - dp.PathStartedTick > 90;

            if (needRecalc && Plugin.Tick - dp.PathStartedTick > 15)
            {
                var path = PathFinder.FindPath(p, tx, ty);
                if (path != null)
                {
                    PathExecutor.SetPath(dp, path);
                    dp.PathTargetPoint = targetPt;
                    Plugin.Log($"[path] follow recalc: {path.Count} steps to ({tx},{ty})");
                }
                else
                {
                    // путь не найден — сбрасываем, чтобы не крутить A* каждый тик
                    PathExecutor.ClearPath(dp);
                    dp.PathStartedTick = Plugin.Tick;
                    Plugin.Log($"[path] follow: no path to ({tx},{ty})");
                }
            }

            PathExecutor.Tick(dp, p);
            var nextPt = PathExecutor.CurrentTarget(dp);
            if (nextPt.HasValue)
            {
                tarPos = nextPt.Value;
                npc = null;   // идём по пути, врагов игнорируем
            }
            else
            {
                // путь завершён (или не найден) — идём прямо к игроку
                tarPos = BoxEdge(tPlayer, p.Center, Config.StopDist);
                if (Config.RoamAttack)
                    npc = AutoAttack.FindTar(p, Math.Min(Math.Max(Config.NpcRange, 8), 16) * 16f);
            }
        }
        else
        {
            var now = DateTime.UtcNow;
            int moveDir = (dp.TSPlayer.TPlayer.velocity.X > 0) ? 1 : (dp.TSPlayer.TPlayer.velocity.X < 0 ? -1 : 0);
            // manyoumoshi
            if (GenRoam(p, moveDir, out Vector2 newPos))
            {
                dp.RoamPos = newPos;
                dp.NextRoamTime = now + TimeSpan.FromSeconds(Main.rand.Next(5, 10));
            }
            else
            {
                dp.RoamPos = p.Center;
                dp.NextRoamTime = now + TimeSpan.FromSeconds(1);
            }
            tarPos = dp.RoamPos;
        }
    }
    #endregion

    #region Stuck - chuliyidongshibeikazhuweizhifangfa（zhonggou）
    private static bool Stuck(DummyPlayer dp, Player plr, TSPlayer? plr2, NPC? npc, ref Vector2 tarPos)
    {
        // shouzu >3 zhen в режимеmanyou (без follow/цели) — перегенерировать точкуmanyou.
        // Важно: при активной автономной цели (GATHER/FIGHT/EXPLORE) tarPos — это путь/цель,
        // его нельзя подменять на RoamPos, иначе бот топчется на месте и никогда не доходит.
        if (!dp.HoldPosition && dp.BlockedTimer > 3 && dp.Follow == null && npc == null && !GoalDriver.IsActive(dp))
        {
            ResetRoam(dp, plr);
            dp.BlockedTimer = 0;
            tarPos = dp.RoamPos;
        }

        float diffX = Math.Abs(tarPos.X - plr.position.X);
        float diffY = Math.Abs(tarPos.Y - plr.position.Y);
        if (diffX <= Config.StopDist * 16 && diffY <= Config.StopDist * 16)
        {
            return true; // yidaodamubiao，wuxuchulikazhu
        }

        // Телепорт полностью удалён. Если застряли — просто продолжаем попытки движения/прыжков.
        return true;
    }
    #endregion

    #region ApplyMove - yidongjuece（shuipingyidong、tiaoyue、feixing）
    private static float Speed => Config.MoveSpeed * 16f / 60f;
    private static void ApplyMove(DummyPlayer dp, Player plr, Vector2 tarPos,
        ref Vector2 vel, ref PlayerControlData ctrl, ref PlayerMiscData1 misc1, ref PlayerMiscData2 misc2)
    {
        // Задача 3: пока идёт копка — стоим и не дёргаемся.
        if (TileDigger.Active(dp))
        {
            ctrl.ControlLeft = ctrl.ControlRight = false;
            ctrl.ControlJump = ctrl.ControlUp = false;
            return;
        }

        // meizhengengxin doorHelper（zidongchulikaimenheguanmen）
        plr.doorHelper.Update(plr);
        plr.doorHelper.AllowOpeningDoorsByVelocityAloneForATime(20); // yunxuyongsudukaimendeshijian

        Vector2 myPos = plr.position;
        // [move] диагностика режима: jump / fall / door / walk
        int myTx = (int)(plr.Center.X / 16f), myTy = (int)(plr.Center.Y / 16f);
        int tarTx = (int)(tarPos.X / 16f), tarTy = (int)(tarPos.Y / 16f);
        string mode = "walk";
        if (tarTy < myTy) mode = "jump";
        else if (tarTy > myTy + 1) mode = "fall";
        else if (WorldGen.InWorld(tarTx, tarTy, 1) && Main.tile[tarTx, tarTy] != null && TileID.Sets.ForAdvancedCollision.ClosedDoors[Main.tile[tarTx, tarTy].type])
            mode = "door";
        PathExecutor.LogMode(dp, mode, tarPos);
        ctrl.FaceDirection = tarPos.X > myPos.X;
        float dif = tarPos.Y - myPos.Y;
        float hopeX = (ctrl.FaceDirection ? 1f : -1f) * Speed;

        // shuipingyidong
        if (Math.Abs(tarPos.X - myPos.X) > Config.StopDist * 16)
        {
            ctrl.ControlRight = hopeX > 0;
            ctrl.ControlLeft = hopeX < 0;
        }

        // jianceshifoushouzu（shiyongzidingyihulvebanzhuan/xiepodepengzhuang）
        float realMoveX = MoveIgnore(myPos, hopeX, plr.width, plr.height);
        bool blocked = !dp.HoldPosition && Math.Abs(realMoveX) < Math.Abs(hopeX) * 0.2f;
        dp.BlockedTimer = blocked ? dp.BlockedTimer + 1 : 0;

        if (blocked)
        {
            Point badTile = new Point((int)(plr.Center.X / 16), (int)(plr.Center.Y / 16));
            AddBadSpot(badTile);

            // Авто-копка: упёрлись >8 вызовов DoWork (~0.5 с) — копаем блок по направлению
            if (dp.BlockedTimer > 8 && TryDigBlockingTile(dp, plr, tarPos))
                dp.BlockedTimer = 0;
        }

        // ---- chuizhiyidong ----
        // Держим прыжок, пока цель выше (>1 тайла) или упёрлись.
        // Убрали !plr.controlJump и CanJump: они обрывали прыжок через 4 тика.
        if (blocked || dif < -16)
        {
            Jump(plr, ref ctrl, ref misc2);
        }
        else if (dif > 32 || plr.ZoneSkyHeight)
        {
            // xialuo
            ctrl.ControlUp = ctrl.ControlJump = misc2.TryHoveringUp = false;
            plr.releaseJump = ctrl.ControlDown = misc2.TryHoveringDown = true;
        }
    }
    #endregion



    #region Jump - tiaoyue
    private static void Jump(Player plr,
    ref PlayerControlData ctrl,
    ref PlayerMiscData2 misc2, bool skip = false)
    {
        if (skip) plr.jump += 1;
        ctrl.ControlUp = ctrl.ControlJump = misc2.TryHoveringUp = true;
    }
    private static bool CanJump(DummyPlayer dp)
    {
        if (Tick - dp.LastJump < 10 ||
            dp.TSPlayer.TPlayer.ZoneSkyHeight) return false;
        dp.LastJump = Tick; return true;
    }
    #endregion

    #region IsSky + IsBanNpc jinzhikaojindeNPC
    private static bool IsSky(NPC npc) =>
    npc.active && (npc.Center.Y / 16f) <= Main.worldSurface * 0.35f;
    private static bool IsBanNpc(NPC npc) =>
    npc?.active == true && Config.BlockNpc.Contains(npc.type);
    #endregion

    #region RepelFake - jiarenzhijiandepaichi（fangchongdie）
    public static void RepelFake(DummyPlayer dp)
    {
        if (!dp.Active || !dp.IsPlaying || Fakes is null) return;

        var p1 = dp.TSPlayer.TPlayer;
        // kuodajiarenpengzhuangxiang (lirukuoda 8 xiangsu, yue 0.5 ge)
        int expand = 8;
        Rectangle rect1 = p1.Hitbox;
        rect1.Inflate(expand, expand);
        for (int i = 0; i < Fakes.Length; i++)
        {
            var f = Fakes[i];
            if (f == null || !f.Active || !f.IsPlaying || f == dp) continue;
            var p2 = f.TSPlayer.TPlayer;
            if (p2 == null) continue;

            Rectangle rect2 = p2.Hitbox;
            rect2.Inflate(expand, expand);
            if (!rect1.Intersects(rect2)) continue;

            // jisuanfantanfangxiang
            Vector2 dir = p1.Center - p2.Center;
            if (dir != Vector2.Zero) dir.Normalize();
            p1.velocity += dir * 2f;
            p2.velocity -= dir * 2f;
            SendRepel(dp, true);
        }
    }
    #endregion

    #region RepelNpc - jiarenyuguaiwuzhijiandepaichi
    /// <summary>
    /// dangjiarenyuguaiwupengzhuangxiangchongdieshi，kuaisudankai
    /// </summary>
    public static void RepelNpc(DummyPlayer dp)
    {
        if (!dp.Active || !dp.IsPlaying || !Config.RepelNpc) return;

        var plr = dp.TSPlayer.TPlayer;

        // kuodajiarendepengzhuangxiang
        Rectangle rect = plr.Hitbox;
        rect.Inflate(16, 16);
        for (int i = 0; i < ActiveNPCs.Count; i++)
        {
            NPC npc = ActiveNPCs[i];
            if (npc == null || !npc.active) continue;
            if (npc.friendly || npc.townNPC) continue;
            if (!rect.Intersects(npc.Hitbox)) continue;

            Vector2 dir = plr.Center - npc.Center;
            if (dir != Vector2.Zero) dir.Normalize();
            float force = Config.RepelNpcForce;
            plr.velocity = dir * force;

            SendRepel(dp);
            dp.SendPacket(new Dodge { PlayerSlot = dp.PlayerSlot, DodgeType = 2 });
            break;
        }
    }
    #endregion

    #region SendRepel - fasongpaichiyidongbao
    /// <summary>
    /// xiangfuwuqifasongjiarendeyidongshuju，yongyushixianpaichishidetiaoyue/yidong。
    /// </summary>
    /// <param name="dp">jiarenshili</param>
    /// <param name="jump">shifoutongshichufatiaoyue</param>
    public static void SendRepel(DummyPlayer dp, bool jump = false)
    {
        var c = new PlayerControlData();
        var m = new PlayerMiscData2();
        if (jump) Jump(dp.TSPlayer.TPlayer, ref c, ref m);
        SendRepel(dp, c, m);  // diaoyongxiamiandezhongzai
    }

    // zhongzai：chuanrukongzhishuju
    public static void SendRepel(DummyPlayer dp, PlayerControlData c, PlayerMiscData2 m)
    {
        var plr = dp.TSPlayer.TPlayer;
        dp.SendPacket(new PlayerControls
        {
            PlayerSlot = dp.PlayerSlot,
            Position = new TrVector2(plr.position.X, plr.position.Y),
            Velocity = new TrVector2(plr.velocity.X, plr.velocity.Y),
            PlayerControlData = c,
            PlayerMiscData2 = m
        });
    }
    #endregion

    #region Dodge - danmuduobi
    private static void Dodge(DummyPlayer dp, Player plr, NPC? npc,
        ref Vector2 tarPos, ref PlayerControlData ctrl, ref PlayerMiscData2 misc2)
    {
        // lengquezhong yupeizhikaiqi buchuli
        if (dp.DodgeCD > 0 || !Config.DodgeProj) return;

        // jianceshifouyouweixiandedanmu
        bool danger = NeedDg(plr, out Vector2 dd);
        if (!danger) return;
        dp.DodgeCount++;
        Plugin.Log($"[combat] {dp.TSPlayer?.Name} dodge #{dp.DodgeCount} dir=({dd.X:0.00},{dd.Y:0.00}) pos=({plr.Center.X:0},{plr.Center.Y:0})");

        // 2. gouzaolixiangdian（wanjiazhongxin + fangxiang * 80xiangsu）
        Vector2 ideal = plr.Center + dd * 80f;

        // 3. xunzhaozuijindeanquandian
        var spot = SafeSpot(plr, ideal);
        if (spot.HasValue)
        {
            tarPos = spot.Value;
            Jump(plr, ref ctrl, ref misc2);
        }
        else if (!plr.controlJump && CanJump(dp))
        {
            // meiyouanquandianjiutiao
            Jump(plr, ref ctrl, ref misc2, true);
            // fasongshanbibao
            dp.SendPacket(new Dodge { PlayerSlot = dp.PlayerSlot, DodgeType = 2 });
        }
        else
        {
            // tiaowanjiuxiajiang
            ctrl.ControlUp = ctrl.ControlJump = misc2.TryHoveringUp = false;
            plr.releaseJump = ctrl.ControlDown = misc2.TryHoveringDown = true;
            // fasongshanbibao
            dp.SendPacket(new Dodge { PlayerSlot = dp.PlayerSlot, DodgeType = 2 });
        }

        dp.DodgeCD = Config.DodgeCool;
    }

    private static bool NeedDg(Player plr, out Vector2 dangerDir)
    {
        dangerDir = Vector2.Zero;
        float closest = float.MaxValue;
        bool found = false;

        // kuodahoudewanjiayujingpengzhuangxiang
        int expand = (int)((Config.DodgeRange + Config.DgExpand) * 16f);
        Rectangle plrBox = plr.Hitbox;
        plrBox.Inflate(expand, expand);

        for (int i = 0; i < Main.maxProjectiles; i++)
        {
            Projectile p = Main.projectile[i];
            if (!p.active || !p.hostile || p.damage <= 0)
                continue;

            // yuceweilaipengzhuangxiang
            Vector2 fut = PredictPos(p.Center, p.velocity, Config.DodgeLook);
            Rectangle futBox = new Rectangle(
                (int)(fut.X - p.width / 2f),
                (int)(fut.Y - p.height / 2f),
                p.width,
                p.height
            );

            if (!plrBox.Intersects(futBox))
                continue;

            // huoqufangxiang：congdanmuweilaizhongxinzhixiangwanjiazhongxin
            Vector2 dir = plr.Center - fut;
            float dist = dir.LengthSquared();
            if (dist < closest)
            {
                closest = dist;
                if (dir != Vector2.Zero) dir.Normalize();
                dangerDir = dir;
                found = true;
            }
        }

        return found;
    }
    #endregion

    #region EmptyDire - huoqukongfangxiang（yongyuduobidanmu）
    private static Vector2? SafeSpot(Player plr, Vector2 prefer)
    {
        float rad = Config.DodgeCheckRadius;
        Vector2? best = null;
        float bestDist = float.MaxValue;
        int w = plr.width;
        int h = plr.height;
        for (int dx = -(int)rad; dx <= (int)rad; dx++)
        {
            for (int dy = -(int)rad; dy <= (int)rad; dy++)
            {
                int tx = (int)(plr.Center.X / 16) + dx;
                int ty = (int)(plr.Center.Y / 16) + dy;
                if (!WorldGen.InWorld(tx, ty, 2)) continue;

                // wanjiazuoshangjiao
                Vector2 pos = new Vector2(tx * 16 + 8 - w / 2, ty * 16 + 8 - h / 2);
                if (Collision.SolidCollision(pos, w, h)) continue;

                Vector2 spot = new Vector2(tx * 16 + 8, ty * 16 + 8);
                float dSq = Vector2.DistanceSquared(spot, prefer);
                if (dSq < bestDist)
                {
                    bestDist = dSq;
                    best = spot;
                }
            }
        }
        return best;
    }
    #endregion

    #region BoxEdge - panduanpengzhuangxiangbianyuan
    internal static Vector2 BoxEdge(Entity e, Vector2 from, float range)
    {
        Rectangle box = e.Hitbox;
        float cx = Math.Clamp(from.X, box.Left, box.Right);
        float cy = Math.Clamp(from.Y, box.Top, box.Bottom);
        Vector2 close = new Vector2(cx, cy);
        Vector2 dir = from - close;
        if (dir == Vector2.Zero)
            dir = new Vector2(e.direction, 0);
        else
            dir.Normalize();
        return close + dir * (range * 16f);
    }
    #endregion

    #region MoveIgnore - shuipingyidongpengzhuangjiance
    /// <summary>
    /// /// shuipingyidongpengzhuangjiance，hulveyixiadixing：
    /// - banzhuan (halfBrick)
    /// - xiepo (slope != 0)
    /// - beizhidongdezhuankuai (inActive)
    /// - guanbidemen (ClosedDoors)
    /// - pingtai (Main.tileSolidTop)
    ///
    /// tongshibaochiyuyuan TileCollision xiangtongdezhuxiangsubujinfangshi，
    /// qiewanquanbuyingxiangchuizhifangxiang（Y zhoubudong，jintiaozheng X）
    /// </summary>
    /// <param name="pos">shitidangqianweizhi（zuoshangjiao）</param>
    /// <param name="velX">qiwangdeshuipingyidongsudu（zhengzhixiangyou，fuzhixiangzuo）</param>
    /// <param name="w">shitikuandu</param>
    /// <param name="h">shitigaodu</param>
    /// <returns>shijikexingdeshuipingweiyi（daifuhao）</returns>
    public static float MoveIgnore(Vector2 pos, float velX, int w, int h)
    {
        if (velX == 0f) return 0f;

        int dir = velX > 0 ? 1 : -1;
        float remain = Math.Abs(velX);
        float moved = 0f;

        // quedingpengzhuangjiancefanwei（shaoweikuoda）
        int startX = (int)(pos.X / 16f) - 1;
        int endX = (int)((pos.X + w) / 16f) + 2;
        int startY = (int)(pos.Y / 16f) - 1;
        int endY = (int)((pos.Y + h) / 16f) + 2;

        startX = Math.Max(0, startX);
        endX = Math.Min(Main.maxTilesX - 1, endX);
        startY = Math.Max(0, startY);
        endY = Math.Min(Main.maxTilesY - 40, endY);

        // zhuxiangsuyidong，meicizuiduo 1 xiangsu
        while (remain > 0f)
        {
            float step = Math.Min(1f, remain);
            float newX = pos.X + (dir * step);
            Rectangle rect = new Rectangle((int)newX, (int)pos.Y, w, h);
            bool blocked = false;

            for (int i = startX; i <= endX && !blocked; i++)
            {
                for (int j = startY; j <= endY && !blocked; j++)
                {
                    ITile tile = Main.tile[i, j];
                    if (tile == null) continue;
                    if (!tile.active() || tile.inActive()) continue;     // hulvebeizhidongdezhuankuai
                    if (tile.halfBrick()) continue;                     // hulvebanzhuan
                    if (tile.slope() != 0) continue;                    // hulvexiepo
                    if (TileID.Sets.ForAdvancedCollision.ClosedDoors[tile.type]) continue; // hulveguanbidemen
                    if (!Main.tileSolid[tile.type] || Main.tileSolidTop[tile.type]) continue; // hulvepingtaijifeishixinkuai

                    // gulidangejiance（shiyong WorldGen.SolidTile）
                    bool leftSolid = i - 1 >= 0 && WorldGen.SolidTile(i - 1, j);
                    bool rightSolid = i + 1 < Main.maxTilesX && WorldGen.SolidTile(i + 1, j);
                    if (!leftSolid && !rightSolid) continue; // gulidange，hulvezudang

                    Rectangle tileRect = new Rectangle(i * 16, j * 16, 16, 16);
                    if (rect.Intersects(tileRect))
                    {
                        blocked = true;
                        break;
                    }
                }
            }

            if (blocked) break;

            remain -= step;
            moved += step;
            pos.X = newX;
        }

        return velX > 0 ? moved : -moved;
    }
    #endregion

    #region GenRoam - shengchengsuijimanyoudian
    /// <summary>shengchengsuijimanyoudian,youxianxuanzeyudangqianyidongfangxiangyizhidedian，chenggongfanhui true</summary>
    private static bool GenRoam(Player plr, int dir, out Vector2 pos)
    {
        int rad = Config.RoamDist;
        int cx = (int)(plr.Center.X / 16);
        int cy = (int)(plr.Center.Y / 16);
        int minX = Math.Max(100, cx - rad);
        int maxX = Math.Min(Main.maxTilesX - 100, cx + rad);
        int minY = Math.Max(100, cy - (int)(rad * Config.RoamVert));
        int maxY = Math.Min(Main.maxTilesY - 100, cy + (int)(rad * Config.RoamVert));

        // changshi5ci，youxianchangshiyu dir tongcededian
        for (int i = 0; i < 5; i++)
        {
            int offX = Main.rand.Next(-rad, rad + 1);

            // changshiqian2cidangqianyidongfangxiangyizhidefangxiangdian
            if (dir != 0 && i < 2)
                offX = Math.Abs(offX) * dir;

            int offY = (int)Main.rand.Next(-(int)(rad * Config.RoamVert), (int)(rad * Config.RoamVert) + 1);
            int nx = Math.Clamp(cx + offX, minX, maxX);
            int ny = Math.Clamp(cy + offY, minY, maxY);
            Point p = new Point(nx, ny);

            if (!BadSpots.Contains(p) && WorldGen.InWorld(nx, ny, 100))
            {
                if (Math.Abs(nx - cx) < 3 && Math.Abs(ny - cy) < 3) continue;
                pos = new Vector2(nx * 16, ny * 16);
                return true;
            }
        }
        pos = plr.Center;
        return false;
    }
    #endregion

    #region ResetRoamPoint - zhongzhimanyoudianfangfa
    private static void ResetRoam(DummyPlayer dp, Player plr)
    {
        int moveDir = (plr.velocity.X > 0) ? 1 : (plr.velocity.X < 0 ? -1 : 0);
        if (GenRoam(plr, moveDir, out Vector2 newPos))
        {
            dp.RoamPos = newPos;
            dp.NextRoamTime = DateTime.UtcNow + TimeSpan.FromSeconds(Main.rand.Next(5, 15));
        }
        else
        {
            dp.RoamPos = plr.Center;
            dp.NextRoamTime = DateTime.UtcNow + TimeSpan.FromSeconds(1);
        }
    }
    #endregion

    #region SetNoPick - geijiarentianjiafuzhongshifangzhishiqu
    /// <summary>
    /// jianchajiarenbeibaozhongshifouyoufuzhongshi，ruguomeiyouzezaibeibaozuihouyigecaoweitianjiayige。
    /// fuzhongshikeyifangzhijiarenzidongshiquwupin。
    /// </summary>
    /// <param name="dp">jiarenshili</param>
    public static void SetNoPick(DummyPlayer dp)
    {
        var plr = dp.TSPlayer.TPlayer;
        if (plr.HasItem(ItemID.EncumberingStone)) return;
        int slot = NetItem.InventoryIndex.Item1 + 49;
        dp.SendPacket(new SyncEquipment
        {
            PlayerSlot = dp.PlayerSlot,
            ItemSlot = (byte)slot,
            Stack = 1,
            Prefix = 0,
            ItemType = ItemID.EncumberingStone
        });
    }
    #endregion

    #region GetV2 - xiangliangzhuanhuanfuzhufangfa
    /// <summary>
    /// jiang TrProtocol shiyongde Color zhuanhuanwei XNA Color。
    /// </summary>
    // === Смертность бота: серверный расчёт урона и правила респауна ===
    private static bool BossAlive()
    {
        for (int i = 0; i < Main.npc.Length; i++)
        {
            var n = Main.npc[i];
            if (n != null && n.active && n.boss) return true;
        }
        return false;
    }

    internal static void SimulateIncomingDamage(DummyPlayer dp, Player plr)
    {
        if (plr.dead || plr.immuneTime > 0) return;
        var pr = new Rectangle((int)plr.position.X, (int)plr.position.Y, plr.width, plr.height);
        for (int i = 0; i < Main.npc.Length; i++)
        {
            var n = Main.npc[i];
            if (n == null || !n.active || n.friendly || n.townNPC || n.damage <= 0) continue;
            var nr = new Rectangle((int)n.position.X, (int)n.position.Y, n.width, n.height);
            if (!pr.Intersects(nr)) continue;

            // Hurt() сам применяет защиту по сложности мира (classic ×0.5, expert ×0.75, master ×1.0).
            // Раньше мы вычитали защиту здесь И в Hurt — двойное вычитание, бот получал на 30–50% меньше.
            int dmg = n.damage;
            int dir = n.Center.X > plr.Center.X ? -1 : 1;

            plr.Hurt(Terraria.DataStructures.PlayerDeathReason.ByNPC(n.whoAmI), dmg, dir);
            plr.immune = true;
            plr.immuneTime = 40;   // 0.67 с, как у обычного игрока после удара

            dp.SendPacket(new PlayerHealth { StatLife = (short)plr.statLife, StatLifeMax = (short)plr.statLifeMax });

            if (plr.statLife <= 0 && !plr.dead)
                plr.KillMe(Terraria.DataStructures.PlayerDeathReason.ByNPC(n.whoAmI), dmg, dir, false);

            dp.RegisterHurt(dmg);
            Plugin.Log($"[combat] {dp.TSPlayer?.Name} hurt dmg={dmg} npc={n.type} hp={plr.statLife}/{plr.statLifeMax} dead={plr.dead}");

            if (plr.dead)
            {
                dp.RegisterDeath();
                Plugin.Log($"[combat] {dp.TSPlayer?.Name} died by npc={n.type} deaths={dp.DeathCount}");
            }
            break;
        }
        // Вражеские снаряды: в ваниле урон считает клиент, у бота клиента нет — считаем сами.
        if (!plr.dead && plr.immuneTime <= 0)
        {
            var box = new Rectangle((int)plr.position.X, (int)plr.position.Y, plr.width, plr.height);
            for (int i = 0; i < Main.maxProjectiles; i++)
            {
                var p = Main.projectile[i];
                if (p == null || !p.active || !p.hostile || p.damage <= 0) continue;
                if (!box.Intersects(new Rectangle((int)p.position.X, (int)p.position.Y, p.width, p.height))) continue;
                int pd = p.damage, pdir = p.Center.X > plr.Center.X ? -1 : 1;
                var reason = Terraria.DataStructures.PlayerDeathReason.ByProjectile(plr.whoAmI, p.whoAmI);
                plr.Hurt(reason, pd, pdir);
                plr.immune = true; plr.immuneTime = 40;
                dp.SendPacket(new PlayerHealth { StatLife = (short)plr.statLife, StatLifeMax = (short)plr.statLifeMax });
                if (plr.statLife <= 0 && !plr.dead) plr.KillMe(reason, pd, pdir, false);
                dp.RegisterHurt(pd);
                p.Kill();
                break;
            }
        }
    }

    private static void HandleDead(DummyPlayer dp, Player plr)
    {
        // 6b: смерть во время цели — сбрасываем цель («не могу продолжить»), LLM получит
        // проактивное событие failed/dead (OnGoalFinished) и решит, что делать дальше.
        if (GoalDriver.IsActive(dp))
            GoalDriver.Finish(dp, "Погиб — цель сброшена.", "dead");
        if (!BossAlive()) { RespawnNow(dp, plr, false); return; }
        if (dp.RespawnWaitTicks <= 0) dp.RespawnWaitTicks = 900; // 15 с при боссе
        dp.RespawnWaitTicks -= Math.Max(1, Config.UpdateTime);
        if (dp.RespawnWaitTicks <= 0) RespawnNow(dp, plr, true);
    }

    private static void RespawnNow(DummyPlayer dp, Player plr, bool afterTimer)
    {
        dp.RespawnWaitTicks = 0;
        plr.dead = false;
        plr.statLife = plr.statLifeMax;
        plr.respawnTimer = 0;

        // Кровать (SpawnX/SpawnY) — int, если не поставлена = -1 → world spawn.
        int sx = plr.SpawnX;
        int sy = plr.SpawnY;
        if (sx < 0 || sy < 0)
        {
            sx = Main.spawnTileX;
            sy = Main.spawnTileY;
        }

        dp.SendPacket(new PlayerHealth { StatLife = (short)plr.statLifeMax, StatLifeMax = (short)plr.statLifeMax });
        dp.SendPacket(new PlayerHealth { StatLife = (short)plr.statLife, StatLifeMax = (short)plr.statLifeMax });
        dp.Spawn((short)sx, (short)sy);

        // Grace 2 секунды после респавна, чтобы не умереть в тот же тик.
        plr.immune = true;
        plr.immuneTime = 120;

        Plugin.Log($"[combat] {dp.TSPlayer?.Name} respawned tile=({sx},{sy}) afterTimer={afterTimer}");
    }
        public static Color GetColor(TrColor c) => new Color(r: c.R, g: c.G, b: c.B, a: c.A);
        #endregion
    #region TryDigBlockingTile - авто-копка при застревании (задача 3: через TileDigger с прогрессом и дропом)

    private static bool TryDigBlockingTile(DummyPlayer dp, Player plr, Vector2 tarPos)
    {
        if (dp.HoldPosition) return false;
        if (TileDigger.Active(dp)) return true;

        int cx = (int)(plr.Center.X / 16f);
        int cy = (int)(plr.Center.Y / 16f);
        int dir = tarPos.X > plr.Center.X ? 1 : -1;

        // Кандидаты в порядке приоритета:
        // 1. блок на уровне ног впереди (основной случай холма/ступеньки)
        // 2. блок на уровне корпуса впереди (стена)
        // 3. блок над корпусом впереди
        // 4. низкий потолок над головой
        // Center игрока — примерно середина тела; ноги на cy+1, голова на cy-1.
        (int x, int y)[] candidates =
        {
            (cx + dir, cy + 1),
            (cx + dir, cy),
            (cx + dir, cy - 1),
            (cx + dir, cy - 2),
            (cx, cy - 2),
        };

        foreach (var (tx, ty) in candidates)
        {
            if (!WorldGen.InWorld(tx, ty, 1)) continue;
            var t = Main.tile[tx, ty];
            if (t == null || !t.active()) continue;
            if (t.liquid > 8 && t.liquidType() == 1) continue; // лава — не трогаем
            if (TileID.Sets.ForAdvancedCollision.ClosedDoors[t.type]) continue;      // двери открываются сами
            if (!Main.tileSolid[t.type] || Main.tileSolidTop[t.type]) continue; // платформы/верёвки не копаем

            if (TileDigger.Start(dp, plr, tx, ty, out string err))
            {
                Plugin.Log($"[path] auto-dig start ({tx},{ty}) oldType={t.type} dir={dir}");
                return true;
            }
            Plugin.Log($"[path] auto-dig denied ({tx},{ty}) oldType={t.type} err={err}");
            return false;
        }
        return false;
    }

    #endregion
}
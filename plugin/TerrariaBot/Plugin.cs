extern alias TrAlias;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using TerrariaApi.Server;
using TShockAPI;
using TShockAPI.DB;
using TShockAPI.Hooks;
using static FakePlayer.Utils;

namespace FakePlayer;

[ApiVersion(2, 1)]
public class Plugin(Main game) : TerrariaPlugin(game)
{
    #region chajianxinxi
    public static string PluginName => "TerrariaBot";
    public override string Name => PluginName;
    public override string Author => "TerrariaBot contributors (based on FakePlayer by shaosiming、yuxue)";
    public override Version Version => new(0, 1, 0);
    public override string Description => "AI-driven fake player for Terraria 1.4.6.2 (TShock).";
    #endregion

    #region zhuceyushifang
    public override void Initialize()
    {
        LoadConfig();
        // NOTE: start the server with the -forceupdate flag so the world keeps ticking
        // even when no human players are online (needed for the bot).
        GeneralHooks.ReloadEvent += ReloadConfig;
        ServerApi.Hooks.ServerJoin.Register(this, OnServerJoin);
        ServerApi.Hooks.GameUpdate.Register(this, OnGameUpdate);
        ServerApi.Hooks.ServerLeave.Register(this, OnLeave);
        ServerApi.Hooks.NpcSpawn.Register(this, OnNpcSpawn);
        ServerApi.Hooks.NpcKilled.Register(this, OnNpcKilled);
        ServerApi.Hooks.ProjectileAIUpdate.Register(this, AutoAttack.UpdateProj);
        Commands.ChatCommands.Add(new Command(MyCmd.prem, MyCmd.MainCmd, MyCmd.cmd, "f"));
        Commands.ChatCommands.Add(new Command(new List<string> { BtCmd.PermUse, BtCmd.PermAdmin }, BtCmd.MainCmd, BtCmd.cmd));
        Commands.ChatCommands.Add(new Command(BotCmd.Perm, BotCmd.MainCmd, BotCmd.cmd));
        BrainHttp.Start(Config.BrainPort);
        BotBridge.Init();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            GeneralHooks.ReloadEvent -= ReloadConfig;
            ServerApi.Hooks.ServerJoin.Deregister(this, OnServerJoin);
            ServerApi.Hooks.GameUpdate.Deregister(this, OnGameUpdate);
            ServerApi.Hooks.ServerLeave.Deregister(this, OnLeave);
            ServerApi.Hooks.NpcSpawn.Deregister(this, OnNpcSpawn);
            ServerApi.Hooks.NpcKilled.Deregister(this, OnNpcKilled);
            ServerApi.Hooks.ProjectileAIUpdate.Deregister(this, AutoAttack.UpdateProj);
            Commands.ChatCommands.RemoveAll(static x =>
                x.CommandDelegate == MyCmd.MainCmd || x.CommandDelegate == BtCmd.MainCmd || x.CommandDelegate == BotCmd.MainCmd);
            BotBridge.Shutdown();
            BotCmd.StopAllBodies();

            // 1. duankaisuoyoujiarenlianjiebingqingkongshuzu
            for (int i = 0; i < Fakes.Length; i++)
            {
                if (Fakes[i] != null)
                {
                    Fakes[i]?.Close();
                    Fakes[i] = null;
                }
            }

        }
        base.Dispose(disposing);
        BrainHttp.Stop();
    }
    #endregion

    #region peizhizhongzaiduquyuxierufangfa
    internal static Configuration Config = new();
    private static int _packetLogCount;
    internal static void Log(string message) => TShock.Log.ConsoleInfo($"[TerrariaBot] {message}");
    internal static void LogError(string message, Exception? ex = null) =>
        TShock.Log.ConsoleError($"[TerrariaBot] {message}{(ex != null ? ": " + ex : "")}");
    internal static void LogPacket(string message)
    {
        if (!Config.DebugPackets || Interlocked.Increment(ref _packetLogCount) > 5000) return;
        TShock.Log.ConsoleInfo($"[TerrariaBot] {message}");
    }
    private static void ReloadConfig(ReloadEventArgs args)
    {
        LoadConfig();
        args.Player.SendMessage($"[{PluginName}]chongxinjiazaipeizhiwanbi。", color);
    }
    private static void LoadConfig()
    {
        try
        {
            RoleMgr.Init();
            AutoAttack.Init();     // neibuyibaohan：muluchuangjian、morenpeizhishengcheng、mingchengbuquan、bangdingjiazai
            AutoAttack.Reload();   // qingkonghuancun，chongxinjiazaibangding（buchongfuchuangjianwenjian）
            RoleMgr.SetDefaultRoles();
            RoleMgr.SaveAll();
            // 6c: Config.Read() ДО DummyInfo.SetDefault() (шаблоны зависят от конфига).
            Config = Configuration.Read();
            Config.Write();
            DummyInfo.Init();
            DummyInfo.SetDefault();
            DummyInfo.SaveAll();
        }
        catch (Exception ex)
        {
            TShock.Log.ConsoleError($"[{PluginName}] peizhiwenjianjiazaishibai：\n{ex.Message}");
        }
    }
    #endregion

    #region jiarufuwuqishijian（zhiduijiarenzidongzhuce，youxianshiyongwenjianzidaimima）
    private void OnServerJoin(JoinEventArgs args)
    {
        // meikaiqizidongzhuce buchuli
        if (!Config.AutoRegister) return;

        var plr = TShock.Players[args.Who];
        if (plr is null) return;

        // zhiduimingziyi"jiaren"kaitoudewanjiajinxingzidongzhuce
        if (!plr.Name.StartsWith(Config.Names.TrimEnd() + " ", StringComparison.Ordinal)) return;

        // jiazaisuoyoujiarenpeizhi，chazhaotongmingjiaren
        var all = DummyInfo.LoadAll();
        var info = all.FirstOrDefault(f => f.Name == plr.Name);

        // jianchashifouyicunzaizhanghao
        var user = TShock.UserAccounts.GetUserAccountByName(plr.Name);
        if (user is not null)
        {
            var team = info?.Team ?? Config.DefTeam;
            plr.SetTeam(team);
            return;
        }

        // mimayouxianji：wenjianzhongdemima > morenmima "123456"
        string password = info?.Password ?? Config.DefPass;
        var group = TShock.Config.Settings.DefaultRegistrationGroupName;
        var newUser = new UserAccount(plr.Name, password, plr.UUID, group,
                                      DateTime.UtcNow.ToString("s"),
                                      DateTime.UtcNow.ToString("s"), "");
        try
        {
            newUser.CreateBCryptHash(password);
            TShock.UserAccounts.AddUserAccount(newUser);
            TShock.Log.ConsoleInfo($"[{PluginName}] {plr.Name}: аккаунт зарегистрирован (пароль сохранён в профиле бота)");
            var team = info?.Team ?? Config.DefTeam;
            plr.SetTeam(team);
        }
        catch (Exception ex)
        {
            TShock.Log.ConsoleError($"[{PluginName}] {plr.Name} zidongzhuceshibai: {ex.Message}");
        }
    }
    #endregion

    #region wanjialikaifuwuqiqinglishujufangfa
    internal static void OnLeave(LeaveEventArgs args)
    {
        // qinglidanmumingzhongshuju
        AutoAttack.MyProj.RemoveAll(p => p != null && p.Owner == args.Who);

        if (Fakes != null && Fakes.Length != 0)
        {
            for (int i = 0; i < Fakes.Length; i++)
            {
                var f = Fakes[i];
                if (f == null) continue;

                if (f.PlayerSlot == args.Who)
                {
                    f.Close();
                    Fakes[i] = null;
                    continue;
                }

                if (f.Follow?.Index == args.Who)
                {
                    f.Follow = null;
                }
            }
        }
    }
    #endregion

    #region NPCshengcheng、siwangshijian
    internal static List<NPC> ActiveNPCs = new();
    private void OnNpcSpawn(NpcSpawnEventArgs args)
    {
        var npc = Main.npc[args.NpcId];
        if (npc == null) return;
        if (npc.friendly || npc.townNPC || npc.catchItem > 0) return;
        if (npc.type == NPCID.TargetDummy || npc.SpawnedFromStatue) return;

        AddActiveNPC(npc);
    }

    private void OnNpcKilled(NpcKilledEventArgs args)
    {
        if (ActiveNPCs.Contains(args.npc) && args.npc.boss)
        {
            // 1. huoqusuoyoujuesemuban
            var allRoles = new List<(string name, FakeRole role)>();
            foreach (var name in RoleMgr.ListNames())
            {
                var role = RoleMgr.Load(name);
                if (role != null)
                    allRoles.Add((name, role));
            }

            // 2. shaixuanjindutiaojianmanzudemuban，bingan Tier jiangxupaixu
            // 6c: CheckConds с игроком (бот) — проверки прогресса/биома от имени бота.
            var botWho = Fakes.FirstOrDefault(f => f != null && f.Active && f.TSPlayer?.TPlayer != null)?.TSPlayer?.TPlayer;
            var matched = allRoles.Where(x => Utils.CheckConds(x.role.Limit, botWho)).
                          OrderByDescending(x => x.role.Tier).ToList();

            if (matched.Count == 0) return;

            // 3. qudiyige（Tier zuidade）
            var sel = matched.First();
            var roleName = sel.name;
            var data = sel.role;

            // 4. yingyongdaosuoyouhuoyuejiaren
            int apCout = 0;
            for (int i = 0; i < Fakes.Length; i++)
            {
                var dp = Fakes[i];
                if (dp != null && dp.Active && dp.IsPlaying &&
                   (data.Tier > dp.RoleTier) && !dp.RoleLocked)
                {
                    MyCmd.ApplyRole(dp, data.Items);
                    dp.RoleTier = data.Tier;
                    apCout++;
                }
            }

            if (apCout > 0)
            {
                var text = $"yiwei {apCout} gejiarenjiazaijuese「{roleName}」";
                TSPlayer.All.SendMessage(Utils.TextGrad(text), Utils.color);
            }
        }

        ActiveNPCs.RemoveAll(n => n == args.npc);
    }
    #endregion

    #region youxigengxin(xingweichufaqi)
    public static long Tick = 0;
    internal static readonly List<Point> BadSpots = new();
    internal static readonly DummyPlayer?[] Fakes = new DummyPlayer[Main.maxPlayers];
    private static bool _autoStartDone = false;
    private void OnGameUpdate(EventArgs args)
    {
        Tick++;
        BotBridge.Update();
        if (Tick == 1 || Tick == 301)
            TShock.Log.ConsoleInfo($"[TerrariaBot] tick={Tick} world='{Main.worldName}' autostart={Config.AutoStart}");

        // Auto-start one fake player after the world is loaded.
        if (Config.AutoStart && !_autoStartDone && Tick > 300 && !string.IsNullOrEmpty(Main.worldName))
        {
            _autoStartDone = true;
            try
            {
                TShock.Log.ConsoleInfo("[TerrariaBot] Auto-starting fake player...");
                MyCmd.CreateOne();
                TShock.Log.ConsoleInfo("[TerrariaBot] Auto-start call finished.");
            }
            catch (Exception ex)
            {
                TShock.Log.ConsoleError($"[TerrariaBot] Auto-start failed: {ex}");
            }
        }

        // mei10miaoqinglidanmujilu
        if (Tick % 600 == 0)
        {
            ClearProj();
        }

        for (int i = 0; i < Fakes.Length; i++)
        {
            var dp = Fakes[i];
            if (dp == null || !dp.Active || !dp.IsPlaying || dp.TSPlayer == null || !dp.TSPlayer.Active) continue;

            if (Config.HybridMode)
                continue;

            // dijianwuqilengque
            if (dp.UseTime > 0) dp.UseTime--;

            if (dp.DigSwingCD > 0) dp.DigSwingCD--;

            // duobilengque
            if (dp.DodgeCD > 0) dp.DodgeCD--;

            // вход в аккаунт: ожидание ответа и fallback на DefPass
            dp.TickLogin();

            // урон считаем на 60 Гц, иначе контакт проскакивает между DoWork
            var pl0 = dp.TSPlayer.TPlayer;
            if (pl0 != null && !pl0.dead) DummyWork.LegacySimulateIncomingDamage(dp, pl0);

            // 6b: стадия развития (wood_age → copper_age → iron_age → hardmode).
            if (Tick % 30 == 0)
            {
                try
                {
                    var pl = dp.TSPlayer.TPlayer;
                    var st = BotMemory.Get(dp.TSPlayer.Name);
                    if (StageManager.UpdateState(st, pl))
                    {
                        BotMemory.AddDiary(dp.TSPlayer.Name, "stage", $"{st.CurrentStage} ({StageManager.StageTitle(st.CurrentStage)})");
                        BotMemory.Save(dp.TSPlayer.Name);
                        BotBridge.OnStageChanged(st.CurrentStage);
                    }
                }
                catch (Exception ex) { Plugin.LogError("[stage] update failed", ex); }
            }

            // Задача 5: при простое детерминированный слой выбирает следующую цель
            // (лечение/отступление, авто-экипировка, стадии/станции, доступные цели).
            try { NeedsDriver.Tick(dp); }
            catch (Exception ex) { Plugin.LogError("[needs] tick failed", ex); }

            // fangdou：kongzhigengxinpinlv
            if (Tick - dp.LastAction < Config.UpdateTime) continue;

            if (!dp.HoldPosition)
            {
                DummyWork.LegacyRepelFake(dp);   // только совместимый фейк-режим
            }
            DummyWork.DoWork(dp);      // kaishigongzuo

            dp.LastAction = Tick;
        }
    }
    #endregion

    #region xianzhijingtailiebiaodaxiao
    public static void AddBadSpot(Point p)
    {
        // bimianchongfutianjia
        if (BadSpots.Contains(p)) return;
        BadSpots.Add(p);

        // yichuzuizaotianjiadehuaidian
        while (BadSpots.Count > 50)
            BadSpots.RemoveAt(0);
    }

    public static void AddActiveNPC(NPC npc)
    {
        // 6c: чистка протухших записей (мертвые/неактивные NPC).
        ActiveNPCs.RemoveAll(n => n == null || !n.active || n.life <= 0);
        // bimianchongfutianjia
        if (ActiveNPCs.Contains(npc)) return;
        ActiveNPCs.Add(npc);

        // chaoguo 50 geshi，yichuzuizaotianjiadenpc
        while (ActiveNPCs.Count > 50)
            ActiveNPCs.RemoveAt(0);
    }

    public static void ClearProj()
    {
        AutoAttack.MyProj.RemoveAll(rec =>
        {
            if (rec == null) return true;
            // huoqudanmu
            if (rec.Idx < 0 || rec.Idx >= Main.maxProjectiles) return true;
            var proj = Main.projectile[rec.Idx];

            // danmubucunzai、buhuoyue、huosuoyouzhebupipei -> qingli
            if (proj == null || !proj.active || proj.owner != rec.Owner) return true;
            // danmubucunzai、buhuoyue, или слот переиспользован (generation) -> qingli
            if (proj == null || !proj.active || rec.Generation != Projectile.slotGenerations[rec.Idx]) return true;

            return false;
        });
    }
    #endregion
}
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
    #region 插件信息
    public static string PluginName => "TerrariaBot";
    public override string Name => PluginName;
    public override string Author => "TerrariaBot contributors (based on FakePlayer by 少司命、羽学)";
    public override Version Version => new(0, 1, 0);
    public override string Description => "AI-driven fake player for Terraria 1.4.6.2 (TShock).";
    #endregion

    #region 注册与释放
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
        Commands.ChatCommands.Add(new Command(MyCmd.prem, BtCmd.MainCmd, BtCmd.cmd));
        Commands.ChatCommands.Add(new Command(BotCmd.Perm, BotCmd.MainCmd, BotCmd.cmd));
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

            // 1. 断开所有假人连接并清空数组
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
    }
    #endregion

    #region 配置重载读取与写入方法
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
        args.Player.SendMessage($"[{PluginName}]重新加载配置完毕。", color);
    }
    private static void LoadConfig()
    {
        try
        {
            RoleMgr.Init();
            AutoAttack.Init();     // 内部已包含：目录创建、默认配置生成、名称补全、绑定加载
            AutoAttack.Reload();   // 清空缓存，重新加载绑定（不重复创建文件）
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
            TShock.Log.ConsoleError($"[{PluginName}] 配置文件加载失败：\n{ex.Message}");
        }
    }
    #endregion

    #region 加入服务器事件（只对假人自动注册，优先使用文件自带密码）
    private void OnServerJoin(JoinEventArgs args)
    {
        // 没开启自动注册 不处理
        if (!Config.AutoRegister) return;

        var plr = TShock.Players[args.Who];
        if (plr is null) return;

        // 只对名字以"假人"开头的玩家进行自动注册
        if (!plr.Name.StartsWith(Config.Names.TrimEnd() + " ", StringComparison.Ordinal)) return;

        // 加载所有假人配置，查找同名假人
        var all = DummyInfo.LoadAll();
        var info = all.FirstOrDefault(f => f.Name == plr.Name);

        // 检查是否已存在账号
        var user = TShock.UserAccounts.GetUserAccountByName(plr.Name);
        if (user is not null)
        {
            var team = info?.Team ?? Config.DefTeam;
            plr.SetTeam(team);
            return;
        }

        // 密码优先级：文件中的密码 > 默认密码 "123456"
        string password = info?.Password ?? Config.DefPass;
        var group = TShock.Config.Settings.DefaultRegistrationGroupName;
        var newUser = new UserAccount(plr.Name, password, plr.UUID, group,
                                      DateTime.UtcNow.ToString("s"),
                                      DateTime.UtcNow.ToString("s"), "");
        try
        {
            newUser.CreateBCryptHash(password);
            TShock.UserAccounts.AddUserAccount(newUser);
            TShock.Log.ConsoleInfo($"{plr.Name} 注册密码: {password}");
            var team = info?.Team ?? Config.DefTeam;
            plr.SetTeam(team);
        }
        catch (Exception ex)
        {
            TShock.Log.ConsoleError($"[{PluginName}] {plr.Name} 自动注册失败: {ex.Message}");
        }
    }
    #endregion

    #region 玩家离开服务器清理数据方法
    internal static void OnLeave(LeaveEventArgs args)
    {
        // 清理弹幕命中数据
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

    #region NPC生成、死亡事件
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
            // 1. 获取所有角色模板
            var allRoles = new List<(string name, FakeRole role)>();
            foreach (var name in RoleMgr.ListNames())
            {
                var role = RoleMgr.Load(name);
                if (role != null)
                    allRoles.Add((name, role));
            }

            // 2. 筛选进度条件满足的模板，并按 Tier 降序排序
            // 6c: CheckConds с игроком (бот) — проверки прогресса/биома от имени бота.
            var botWho = Fakes.FirstOrDefault(f => f != null && f.Active && f.TSPlayer?.TPlayer != null)?.TSPlayer?.TPlayer;
            var matched = allRoles.Where(x => Utils.CheckConds(x.role.Limit, botWho)).
                          OrderByDescending(x => x.role.Tier).ToList();

            if (matched.Count == 0) return;

            // 3. 取第一个（Tier 最大的）
            var sel = matched.First();
            var roleName = sel.name;
            var data = sel.role;

            // 4. 应用到所有活跃假人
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
                var text = $"已为 {apCout} 个假人加载角色「{roleName}」";
                TSPlayer.All.SendMessage(Utils.TextGrad(text), Utils.color);
            }
        }

        ActiveNPCs.RemoveAll(n => n == args.npc);
    }
    #endregion

    #region 游戏更新(行为触发器)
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

        // 每10秒清理弹幕记录
        if (Tick % 600 == 0)
        {
            ClearProj();
        }

        for (int i = 0; i < Fakes.Length; i++)
        {
            var dp = Fakes[i];
            if (dp == null || !dp.Active || !dp.IsPlaying || dp.TSPlayer == null || !dp.TSPlayer.Active) continue;

            // 递减武器冷却
            if (dp.UseTime > 0) dp.UseTime--;

            // 躲避冷却
            if (dp.DodgeCD > 0) dp.DodgeCD--;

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

            // 防抖：控制更新频率
            if (Tick - dp.LastAction < Config.UpdateTime) continue;

            if (!dp.HoldPosition)
            {
                DummyWork.RepelFake(dp);   // 排斥其他假人
                DummyWork.RepelNpc(dp);    // 排斥npc
            }
            DummyWork.DoWork(dp);      // 开始工作

            dp.LastAction = Tick;
        }
    }
    #endregion

    #region 限制静态列表大小
    public static void AddBadSpot(Point p)
    {
        // 避免重复添加
        if (BadSpots.Contains(p)) return;
        BadSpots.Add(p);

        // 移除最早添加的坏点
        while (BadSpots.Count > 50)
            BadSpots.RemoveAt(0);
    }

    public static void AddActiveNPC(NPC npc)
    {
        // 6c: чистка протухших записей (мертвые/неактивные NPC).
        ActiveNPCs.RemoveAll(n => n == null || !n.active || n.life <= 0);
        // 避免重复添加
        if (ActiveNPCs.Contains(npc)) return;
        ActiveNPCs.Add(npc);

        // 超过 50 个时，移除最早添加的npc
        while (ActiveNPCs.Count > 50)
            ActiveNPCs.RemoveAt(0);
    }

    public static void ClearProj()
    {
        AutoAttack.MyProj.RemoveAll(rec =>
        {
            if (rec == null) return true;
            // 获取弹幕
            if (rec.Idx < 0 || rec.Idx >= Main.maxProjectiles) return true;
            var proj = Main.projectile[rec.Idx];

            // 弹幕不存在、不活跃、或所有者不匹配 -> 清理
            if (proj == null || !proj.active || proj.owner != rec.Owner) return true;
            // 弹幕不存在、不活跃, или слот переиспользован (generation) -> 清理
            if (proj == null || !proj.active || rec.Generation != Projectile.slotGenerations[rec.Idx]) return true;

            return false;
        });
    }
    #endregion
}
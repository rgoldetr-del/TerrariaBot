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
    #region Примечание
    public static string PluginName => "TerrariaBot";
    public override string Name => PluginName;
    public override string Author => "TerrariaBot contributors (based on FakePlayer by shaosiming、yuxue)";
    public override Version Version => new(0, 1, 0);
    public override string Description => "AI-driven fake player for Terraria 1.4.6.2 (TShock).";
    #endregion

    #region Примечание
    public override void Initialize()
    {
        Configuration? loadedConfig = null;
        try
        {
            loadedConfig = Configuration.Read();
        }
        catch (Exception ex)
        {
            LogError("[config] initial read failed; using the normal guarded loader", ex);
        }

        if (loadedConfig?.OracleMode == true)
        {
            Config = loadedConfig;
            Directory.CreateDirectory(Path.GetDirectoryName(Configuration.CfgPath)!);
            Config.Write();
            EngineOracleHost.Configure(Config.OraclePipeName, Config.OracleWorldName);
            ServerApi.Hooks.GameUpdate.Register(this, OnOracleGameUpdate);
            Log($"[engine-oracle] OracleMode enabled; awaiting dedicated server guard for world '{Config.OracleWorldName}'.");
            return;
        }

        LoadConfig(loadedConfig);
        NavigationLearning.Initialize(Path.Combine(TShock.SavePath, PluginName, "navigation"));
        // Примечание.
        // Примечание.
        GeneralHooks.ReloadEvent += ReloadConfig;
        ServerApi.Hooks.ServerJoin.Register(this, OnServerJoin);
        ServerApi.Hooks.GameUpdate.Register(this, OnGameUpdate);
        ServerApi.Hooks.ServerLeave.Register(this, OnLeave);
        ServerApi.Hooks.NpcSpawn.Register(this, OnNpcSpawn);
        ServerApi.Hooks.NpcKilled.Register(this, OnNpcKilled);
        Commands.ChatCommands.Add(new Command(MyCmd.prem, MyCmd.MainCmd, MyCmd.cmd, "f"));
        Commands.ChatCommands.Add(new Command(new List<string> { BtCmd.PermUse, BtCmd.PermAdmin }, BtCmd.MainCmd, BtCmd.cmd));
        Commands.ChatCommands.Add(new Command(BotCmd.Perm, BotCmd.MainCmd, BotCmd.cmd));
        BrainHttp.Start(Config.BrainPort);
        BotBridge.Init();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && Config.OracleMode)
        {
            try { EngineOracleHost.Stop(); }
            catch (Exception ex) { LogError($"[engine-oracle] cleanup during plugin unload failed: {ex}"); }
            ServerApi.Hooks.GameUpdate.Deregister(this, OnOracleGameUpdate);
        }
        else if (disposing)
        {
            try { NavigationLearning.SaveAll(); }
            catch (Exception ex) { Log($"[navigation-memory] flush during plugin unload failed: {ex}"); }
            try { MobilityTestRunner.Shutdown(); }
            catch (Exception ex) { Log($"[mobility-test] cleanup during plugin unload failed: {ex}"); }
            try { ManualRouteRunner.Shutdown(); }
            catch (Exception ex) { Log($"[manual-route] cleanup during plugin unload failed: {ex}"); }
            GeneralHooks.ReloadEvent -= ReloadConfig;
            ServerApi.Hooks.ServerJoin.Deregister(this, OnServerJoin);
            ServerApi.Hooks.GameUpdate.Deregister(this, OnGameUpdate);
            ServerApi.Hooks.ServerLeave.Deregister(this, OnLeave);
            ServerApi.Hooks.NpcSpawn.Deregister(this, OnNpcSpawn);
            ServerApi.Hooks.NpcKilled.Deregister(this, OnNpcKilled);
            Commands.ChatCommands.RemoveAll(static x =>
                x.CommandDelegate == MyCmd.MainCmd || x.CommandDelegate == BtCmd.MainCmd || x.CommandDelegate == BotCmd.MainCmd);
            BotBridge.Shutdown();
            BotCmd.StopAllBodies();
            foreach (string pendingName in HybridBodies.Names.ToArray())
            {
                HybridBodies.Remove(pendingName);
                BotCmd.StopBodyFor(pendingName);
            }

            // Примечание.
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
        if (!Config.OracleMode)
            BrainHttp.Stop();
    }
    #endregion

    #region Примечание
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
        int runningBrainPort = Config.BrainPort;
        string runningLauncherPath = Config.GenuineClientLauncherPath;
        string runningGameDirectory = Config.GenuineClientGameDirectory;

        LoadConfig();

        bool restartRequired = Config.BrainPort != runningBrainPort ||
                               !string.Equals(Config.GenuineClientLauncherPath, runningLauncherPath, StringComparison.OrdinalIgnoreCase) ||
                               !string.Equals(Config.GenuineClientGameDirectory, runningGameDirectory, StringComparison.OrdinalIgnoreCase);
        if (restartRequired)
        {
            Config.BrainPort = runningBrainPort;
            Config.GenuineClientLauncherPath = runningLauncherPath;
            Config.GenuineClientGameDirectory = runningGameDirectory;
            Config.UseGenuineClient = true;
            Config.HybridMode = true;
            try { Config.Write(); }
            catch (Exception ex) { LogError("failed to restore restart-only config values", ex); }

            args.Player.SendMessage(
                $"[{PluginName}] BrainPort и пути настоящего клиента применяются только после полного перезапуска сервера; прежние значения восстановлены.",
                255, 190, 90);
            Log($"[config] restart-only change rejected: BrainPort={runningBrainPort}");
            return;
        }

        args.Player.SendMessage($"[{PluginName}]chongxinjiazaipeizhiwanbi。", color);
    }
    private static void LoadConfig(Configuration? loadedConfig = null)
    {
        try
        {
            RoleMgr.Init();
            RoleMgr.SetDefaultRoles();
            RoleMgr.SaveAll();
            // 6c: Config.Read() ДО DummyInfo.SetDefault() (шаблоны зависят от конфига).
            Config = loadedConfig ?? Configuration.Read();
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

    #region Примечание
    private void OnServerJoin(JoinEventArgs args)
    {
        // Примечание.
        if (!Config.AutoRegister) return;

        var plr = TShock.Players[args.Who];
        if (plr is null) return;

        // Bot profiles are authoritative: register an existing saved bot even if
        // Config.Names was changed after that profile had been created.
        var all = DummyInfo.LoadAll();
        var info = all.FirstOrDefault(f =>
            string.Equals(f.Name, plr.Name, StringComparison.OrdinalIgnoreCase));
        bool generatedBotName = plr.Name.StartsWith(
            Config.Names.TrimEnd() + " ",
            StringComparison.Ordinal);
        if (info == null && !generatedBotName) return;

        // Примечание.
        var user = TShock.UserAccounts.GetUserAccountByName(plr.Name);
        if (user is not null)
        {
            var team = info?.Team ?? Config.DefTeam;
            plr.SetTeam(team);
            return;
        }

        // Примечание.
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

    #region Примечание
    internal static void OnLeave(LeaveEventArgs args)
    {
        // Примечание.
        if (Fakes != null && Fakes.Length != 0)
        {
            for (int i = 0; i < Fakes.Length; i++)
            {
                var f = Fakes[i];
                if (f == null) continue;

                if (f.PlayerSlot == args.Who)
                {
                    BotCmd.StopBodyFor(f.Name);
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

    #region Примечание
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
            // Примечание.
            var allRoles = new List<(string name, FakeRole role)>();
            foreach (var name in RoleMgr.ListNames())
            {
                var role = RoleMgr.Load(name);
                if (role != null)
                    allRoles.Add((name, role));
            }

            // Примечание.
            // 6c: CheckConds с игроком (бот) — проверки прогресса/биома от имени бота.
            var botWho = Fakes.FirstOrDefault(f => f != null && f.Active && f.TSPlayer?.TPlayer != null)?.TSPlayer?.TPlayer;
            var matched = allRoles.Where(x => Utils.CheckConds(x.role.Limit, botWho)).
                          OrderByDescending(x => x.role.Tier).ToList();

            if (matched.Count == 0) return;

            // Примечание.
            var sel = matched.First();
            var roleName = sel.name;
            var data = sel.role;

            // Примечание.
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

    #region Примечание
    public static long Tick = 0;
    internal static readonly List<Point> BadSpots = new();
    internal static readonly DummyPlayer?[] Fakes = new DummyPlayer[Main.maxPlayers];
    private static bool _autoStartDone = false;
    private void OnOracleGameUpdate(EventArgs args)
    {
        EngineOracleHost.Update();
    }

    private void OnGameUpdate(EventArgs args)
    {
        Tick++;
        if (Tick % 300 == 0)
            NavigationLearning.SaveAll();
        if (Tick % 3 == 0)
            BrainHttp.RefreshNpcMetadata();
        BotBridge.Update();
        BotCmd.UpdateBodies();
        HybridBodies.Update();
        MobilityTestRunner.Update();
        if (Tick == 1 || Tick == 301)
            TShock.Log.ConsoleInfo($"[TerrariaBot] tick={Tick} world='{Main.worldName}' autostart={Config.AutoStart}");

        // Примечание.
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

        // DummyPlayer is only the server-side identity/state wrapper.
        // It never integrates movement. Real input and physical simulation happen
        // exclusively inside the genuine Terraria.exe process.
        for (int i = 0; i < Fakes.Length; i++)
        {
            var dp = Fakes[i];
            if (dp == null || !dp.Active || !dp.IsPlaying || dp.TSPlayer == null || !dp.TSPlayer.Active)
                continue;

            try
            {
                NeedsDriver.HybridTick(dp);
                dp.SyncExternalHealth();
            }
            catch (Exception ex) { NeedsDriver.LogHybridFailure(dp, ex); }
        }

        GenuineClientManager.Drive();
        ManualRouteRunner.Update();
    }
    #endregion

    #region Примечание
    public static void AddBadSpot(Point p)
    {
        // Примечание.
        if (BadSpots.Contains(p)) return;
        BadSpots.Add(p);

        // Примечание.
        while (BadSpots.Count > 50)
            BadSpots.RemoveAt(0);
    }

    public static void AddActiveNPC(NPC npc)
    {
        // 6c: чистка протухших записей (мертвые/неактивные NPC).
        ActiveNPCs.RemoveAll(n => n == null || !n.active || n.life <= 0);
        // Примечание.
        if (ActiveNPCs.Contains(npc)) return;
        ActiveNPCs.Add(npc);

        // Примечание.
        while (ActiveNPCs.Count > 50)
            ActiveNPCs.RemoveAt(0);
    }

    #endregion
}

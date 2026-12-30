using System.Diagnostics;
using System;
using System.IO;
using System.Reflection;
using System.Threading;

namespace TerrariaBot.ClientAdapter
{
    /// <summary>
    /// Entry point loaded by ClientLauncher inside the genuine Terraria client process.
    /// Game state is touched only from the game main thread (event callbacks).
    /// </summary>
    public static class AdapterHost
    {
        private const string AdapterVersion = "0.1.0-poc";

        private static AdapterConfig _config;
        private static GameRefs _game;
        private static PipeTransport _pipe;
        private static WorldObserver _worldObserver;
        private static string _sessionId;
        private static bool _postUpdatePending;
        private static string _pendingStatus;
        private static string _pendingReason;
        private static string _pendingApplied;
        private static int _pendingHotbar;

        private static long _tick;
        private static long _eventSeq;
        private static long _telemetrySeq;
        private static bool _firstTickLogged;
        private static bool _lastConnected;
        private static bool _bootstrapDone;
        private static bool _characterPrepared;
        private static int _loginEligibleTicks;
        private static bool _loginCommandHandled;
        private static bool _loginApiFailureLogged;
        private static bool _loginWrongCharacterLogged;
        private const int AutoLoginDelayTicks = 90;
        // Give Terraria's menu/content initialization time to finish before using
        // UICharacterCreation and Item.SetDefaults through its native UI path.
        private const int CharacterCreationWarmupCallbacks = 300;
        private static int _menuCallbacks;
        private static int _bootstrapErrorCount;
        private static volatile bool _engineLoaded;

        private static InputKeysDto _activeKeys;
        private static long _activeCommandId;
        private static long _activeAimX = -1;
        private static long _activeAimY = -1;
        private static DateTime _commandReceivedUtc;
        private static DateTime _commandExpiresUtc;
        private static int _hotbarPulse;

        private static string _lastStatus;
        private static string _lastReason;

        /// <summary>Called by ClientLauncher after the Terraria assembly is loaded and before WindowsLaunch.Main.</summary>
        public static void Start(Assembly gameAssembly, string configPath)
        {
            if (gameAssembly == null) throw new ArgumentNullException("gameAssembly");
            if (string.IsNullOrEmpty(configPath)) throw new ArgumentNullException("configPath");

            string attemptId = Path.GetFileName(Path.GetDirectoryName(configPath));
            string bootstrapLogPath = Path.Combine(
                Path.GetTempPath(), "TerrariaBot-" + attemptId + ".adapter-bootstrap.log");
            Log.Init(bootstrapLogPath);
            Log.Write("adapter_bootstrap_entered configExists=" + File.Exists(configPath) +
                      " processId=" + Process.GetCurrentProcess().Id +
                      " is64BitProcess=" + Environment.Is64BitProcess);
            try
            {
                _config = LoadConfig(configPath);
            }
            catch (Exception ex)
            {
                Log.Write("adapter_config_load_failed " + ex);
                throw;
            }
            ApplyDefaults(_config);
            _sessionId = _config.SessionId;

            Log.Init(_config.LogPath);
            Log.Write("adapter_start version=" + AdapterVersion + " session=" + _sessionId +
                      " processId=" + Process.GetCurrentProcess().Id +
                      " is64BitProcess=" + Environment.Is64BitProcess +
                      " clr=" + Environment.Version +
                      " os=" + Environment.OSVersion.VersionString);
            Log.Write("config " + configPath + " pipe=" + _config.PipeName +
                      " autoJoinEnabled=" + _config.AutoJoinEnabled +
                      " host=" + _config.AutoJoinHost + " port=" + _config.AutoJoinPort +
                      " character=" + _config.CharacterName + " createCharacter=" + _config.CreateCharacter +
                      " recreateCharacterOnFirstLaunch=" + _config.RecreateCharacterOnFirstLaunch +
                      " accountPasswordConfigured=" + !string.IsNullOrEmpty(_config.AccountPassword) +
                      " ttlMs=" + _config.CommandTtlMs + " telemetryEveryTicks=" + _config.TelemetryEveryTicks);

            _game = new GameRefs(gameAssembly);
            Log.Write("game_assembly location=" + gameAssembly.Location + " version=" + _game.GameVersion);
            try
            {
                _worldObserver = new WorldObserver(gameAssembly);
                Log.Write("world_observer_initialized");
            }
            catch (Exception ex)
            {
                Log.Write("world_observer_init_failed: " + ex.GetType().Name + ": " + ex.Message);
            }

            // Terraria initializes Program.SavePath inside Program.LaunchGame before
            // constructing Terraria.Main. Touching Main's static events any earlier
            // triggers its type initializer with an unset save path. Wait for an embedded
            // dependency loaded during the game's own bootstrap, then hook OnEngineLoad.
            AppDomain.CurrentDomain.AssemblyLoad += OnGameAssemblyLoad;
            Log.Write("waiting_for_game_dependency name=Newtonsoft.Json");

            _pipe = new PipeTransport(_config.PipeName);
            _pipe.Start();
            Log.Write("pipe_listening pipe=" + _config.PipeName);
        }

        private static AdapterConfig LoadConfig(string path)
        {
            byte[] bytes = File.ReadAllBytes(path);
            AdapterConfig config = JsonCodec.Deserialize<AdapterConfig>(bytes);
            if (config == null)
            {
                throw new InvalidDataException("Failed to parse adapter config: " + path);
            }
            return config;
        }

        private static void ApplyDefaults(AdapterConfig config)
        {
            if (string.IsNullOrEmpty(config.SessionId))
            {
                config.SessionId = Guid.NewGuid().ToString("N");
            }
            if (string.IsNullOrEmpty(config.PipeName))
            {
                config.PipeName = "TerrariaBot.Adapter." + Process.GetCurrentProcess().Id;
            }
            if (string.IsNullOrEmpty(config.LogPath))
            {
                config.LogPath = Path.Combine(Path.GetTempPath(), "terrariabot-adapter.log");
            }
            if (config.CharacterInitializationMarkerPath == null)
            {
                config.CharacterInitializationMarkerPath = string.Empty;
            }
            if (config.CharacterBackupDirectory == null)
            {
                config.CharacterBackupDirectory = string.Empty;
            }
            if (config.CommandTtlMs <= 0)
            {
                config.CommandTtlMs = 750;
            }
            if (config.TelemetryEveryTicks <= 0)
            {
                config.TelemetryEveryTicks = 5;
            }
            if (config.AutoJoinPort <= 0)
            {
                config.AutoJoinPort = 7777;
            }
        }

        private static void SubscribeEvent(EventInfo eventInfo, string methodName)
        {
            MethodInfo method = typeof(AdapterHost).GetMethod(methodName, BindingFlags.Static | BindingFlags.NonPublic);
            if (method == null)
            {
                throw new MissingMethodException(typeof(AdapterHost).FullName, methodName);
            }
            Delegate handler = Delegate.CreateDelegate(eventInfo.EventHandlerType, method);
            eventInfo.AddEventHandler(null, handler);
        }

        private static int _bootstrapDependencyObserved;
        private static int _tickHooksInstalled;

        private static void OnGameAssemblyLoad(object sender, AssemblyLoadEventArgs args)
        {
            Assembly loaded = args == null ? null : args.LoadedAssembly;
            if (loaded == null)
            {
                return;
            }

            string name;
            try
            {
                name = loaded.GetName().Name;
            }
            catch (Exception ex)
            {
                Log.Write("assembly_load_name_failed: " + ex.GetType().Name + ": " + ex.Message);
                return;
            }

            if (!string.Equals(name, "Newtonsoft.Json", StringComparison.OrdinalIgnoreCase) ||
                Interlocked.Exchange(ref _bootstrapDependencyObserved, 1) != 0)
            {
                return;
            }

            AppDomain.CurrentDomain.AssemblyLoad -= OnGameAssemblyLoad;
            Log.Write("game_bootstrap_dependency_loaded name=" + name + " location=" + loaded.Location);

            try
            {
                // This callback runs during Terraria's own launch sequence, after
                // Program.LaunchGame has prepared the save path. The Main event can now
                // be accessed without running its static constructor too early.
                SubscribeEvent(_game.OnEngineLoad, "OnEngineLoad");
                Log.Write("event_hook_installed name=OnEngineLoad");
            }
            catch (Exception ex)
            {
                Log.Write("engine_load_hook_failed: " + ex);
            }
        }

        private static void OnEngineLoad()
        {
            try
            {
                if (Interlocked.Exchange(ref _tickHooksInstalled, 1) != 0)
                {
                    return;
                }

                // Install per-tick callbacks only after Terraria has completed its
                // engine-load phase and Main's static initialization has succeeded.
                SubscribeEvent(_game.OnTickInternal, "OnInternalTick");
                SubscribeEvent(_game.OnTickThirdParty, "OnThirdPartyTick");
                _engineLoaded = true;
                Log.Write("events_subscribed internal=OnTickForInternalCodeOnly thirdParty=OnTickForThirdPartySoftwareOnly");
                Log.Write("event_engine_load");
            }
            catch (Exception ex)
            {
                _engineLoaded = false;
                Log.Write("tick_event_subscribe_failed: " + ex);
            }
        }

        private static void OnThirdPartyTick()
        {
            UpdateIpcConnectionState(_pipe != null && _pipe.IsConnected);
            try
            {
                BootstrapAutoJoin();
            }
            catch (Exception ex)
            {
                _bootstrapDone = true;
                Log.Write("autojoin_exception: " + ex);
            }

            // Main raises this event once before input and once after world simulation.
            // OnInternalTick marks the pending frame; this callback flushes only the
            // post-simulation observation, avoiding the early callback.
            if (_postUpdatePending)
            {
                _postUpdatePending = false;
                try
                {
                    FlushPostUpdateObservation();
                }
                catch (Exception ex)
                {
                    Log.Write("post_update_observation_exception tick=" + _tick + " " +
                              ex.GetType().Name + ": " + ex.Message);
                }
            }
        }

        private static void UpdateIpcConnectionState(bool connected)
        {
            if (connected == _lastConnected)
            {
                return;
            }

            _lastConnected = connected;
            int connections = _pipe == null ? 0 : _pipe.ConnectionCount;
            Log.Write("ipc_state connected=" + connected + " connections=" + connections + " tick=" + _tick);
            if (_worldObserver != null)
            {
                _worldObserver.Reset();
            }

            if (connected)
            {
                var hello = new HelloDto
                {
                    ProtocolVersion = Protocol.Version,
                    SessionId = _sessionId,
                    AdapterVersion = AdapterVersion,
                    GameVersion = _game.GameVersion,
                    ProcessId = Process.GetCurrentProcess().Id,
                    Is64BitProcess = Environment.Is64BitProcess
                };
                _pipe.EnqueueJson(Protocol.FrameHello, hello);
                EmitEvent("IpcConnected", "connections=" + connections);
            }
            else
            {
                _activeKeys = null;
                _activeAimX = -1;
                _activeAimY = -1;
                _hotbarPulse = 0;
                _commandExpiresUtc = DateTime.MinValue;
                EmitEvent("IpcDisconnected", "tick=" + _tick);
            }
        }

        private static void BootstrapAutoJoin()
        {
            if (_bootstrapDone || !_config.AutoJoinEnabled || !_engineLoaded || _game == null)
            {
                return;
            }
            if (_game.MainInstance == null || !_game.GameMenu)
            {
                _menuCallbacks = 0;
                return;
            }

            _menuCallbacks++;
            if (_menuCallbacks < CharacterCreationWarmupCallbacks)
            {
                if (_menuCallbacks == 1 || _menuCallbacks % 60 == 0)
                {
                    Log.Write("autojoin_wait menu_stabilizing callbacks=" + _menuCallbacks +
                              " required=" + CharacterCreationWarmupCallbacks);
                }
                return;
            }

            if (string.IsNullOrEmpty(_config.AutoJoinHost) || string.IsNullOrEmpty(_config.CharacterName))
            {
                Log.Write("autojoin_disabled missing host or character");
                _bootstrapDone = true;
                return;
            }

            if (!_characterPrepared)
            {
                try
                {
                    bool exists = _game.CharacterExists(_config.CharacterName);
                    bool markerExists = !string.IsNullOrWhiteSpace(_config.CharacterInitializationMarkerPath) &&
                                        File.Exists(_config.CharacterInitializationMarkerPath);
                    bool resetExisting = _config.RecreateCharacterOnFirstLaunch && !markerExists;
                    Log.Write("character_check name=" + _config.CharacterName +
                              " exists=" + exists +
                              " resetExisting=" + resetExisting +
                              " initializationMarkerExists=" + markerExists);

                    string details;
                    if (exists || _config.CreateCharacter)
                    {
                        bool ready = _game.PrepareCharacter(
                            _config.CharacterName,
                            resetExisting,
                            _config.CharacterBackupDirectory,
                            out details);
                        Log.Write("character_prepare name=" + _config.CharacterName +
                                  " ok=" + ready + " " + details);
                        if (!ready)
                        {
                            _bootstrapDone = true;
                            Log.Write("autojoin_aborted character_preparation_failed");
                            return;
                        }
                    }
                    else
                    {
                        _bootstrapDone = true;
                        Log.Write("autojoin_aborted character_missing_and_creation_disabled");
                        return;
                    }

                    if (resetExisting)
                    {
                        if (string.IsNullOrWhiteSpace(_config.CharacterInitializationMarkerPath))
                            throw new InvalidOperationException("Character initialization marker path is not configured.");

                        string markerDirectory = Path.GetDirectoryName(_config.CharacterInitializationMarkerPath);
                        if (string.IsNullOrWhiteSpace(markerDirectory))
                            throw new InvalidOperationException("Character initialization marker directory is invalid.");
                        Directory.CreateDirectory(markerDirectory);

                        string markerTemp = _config.CharacterInitializationMarkerPath + ".tmp";
                        File.WriteAllText(
                            markerTemp,
                            "Created through Terraria UICharacterCreation for " + _config.CharacterName +
                            " at " + DateTime.UtcNow.ToString("o"),
                            new System.Text.UTF8Encoding(false));
                        if (File.Exists(_config.CharacterInitializationMarkerPath))
                            File.Delete(_config.CharacterInitializationMarkerPath);
                        File.Move(markerTemp, _config.CharacterInitializationMarkerPath);
                        Log.Write("character_initialization_marker_written path=" +
                                  _config.CharacterInitializationMarkerPath);
                    }

                    _characterPrepared = true;
                }
                catch (Exception ex)
                {
                    _bootstrapDone = true;
                    Log.Write("character_prepare_exception " + ex);
                    return;
                }
            }

            string error = _game.AutoJoin(_config.AutoJoinHost, _config.AutoJoinPort, _config.CharacterName);
            if (error == null)
            {
                _bootstrapDone = true;
                string detail = "host=" + _config.AutoJoinHost + " port=" + _config.AutoJoinPort + " character=" + _config.CharacterName;
                Log.Write("autojoin_requested " + detail);
                EmitEvent("AutoJoinRequested", detail);
            }
            else
            {
                _bootstrapErrorCount++;
                if (_bootstrapErrorCount <= 5 || _bootstrapErrorCount % 600 == 0)
                {
                    Log.Write("autojoin_wait " + error + " attempt=" + _bootstrapErrorCount);
                }
                if (_bootstrapErrorCount > 3600)
                {
                    _bootstrapDone = true;
                    Log.Write("autojoin_gave_up attempts=" + _bootstrapErrorCount);
                }
            }
        }

        private static void OnInternalTick()
        {
            try
            {
                TickCore();
            }
            catch (Exception ex)
            {
                try
                {
                    SafeReleaseAll();
                }
                catch
                {
                }
                Log.Write("tick_exception tick=" + _tick + " " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        private static void TickCore()
        {
            _tick++;

            if (!_firstTickLogged)
            {
                _firstTickLogged = true;
                string detail = "tick=1 thread=" + Thread.CurrentThread.ManagedThreadId + " session=" + _sessionId;
                Log.Write("hook_tick_fired " + detail);
                EmitEvent("HookTickFirst", detail);
            }

            bool connected = _pipe != null && _pipe.IsConnected;
            UpdateIpcConnectionState(connected);
            connected = _lastConnected;

            DrainCommands();

            GameSnapshot snap = _game.ReadSnapshot(false);
            TryAutoLogin(snap);
            string status;
            string reason;
            InputKeysDto effective = null;
            int hotbar = 0;

            if (!connected)
            {
                status = "ipc_disconnected";
                reason = "ipc_disconnected";
                _activeKeys = null;
                _activeAimX = -1;
                _activeAimY = -1;
                _hotbarPulse = 0;
                _commandExpiresUtc = DateTime.MinValue;
            }
            else
            {
                string block = GetFullBlockReason(snap);
                if (block != null)
                {
                    status = "blocked";
                    reason = block;
                    // Require a fresh command after UI, chat or another blocked state.
                    _activeKeys = null;
                    _activeAimX = -1;
                    _activeAimY = -1;
                    _hotbarPulse = 0;
                    _commandExpiresUtc = DateTime.MinValue;
                }
                else
                {
                    if (_activeKeys == null)
                    {
                        status = "idle";
                        reason = string.Empty;
                    }
                    else if (DateTime.UtcNow >= _commandExpiresUtc)
                    {
                        status = "command_expired";
                        reason = "command_expired";
                        _activeKeys = null;
                        _activeAimX = -1;
                        _activeAimY = -1;
                    }
                    else
                    {
                        string partial = GetUseBlockReason(snap);
                        effective = _activeKeys;
                        status = "active";
                        reason = string.Empty;
                        if (partial != null && (_activeKeys.UseItem || _activeKeys.UseTile))
                        {
                            effective = CopyWithoutUse(_activeKeys);
                            status = "active_use_blocked";
                            reason = partial;
                        }
                    }

                    // A one-tick hotbar pulse does not depend on a movement command.
                    if (_hotbarPulse >= 1 && _hotbarPulse <= 10)
                    {
                        hotbar = _hotbarPulse;
                        _hotbarPulse = 0;
                        if (status == "idle") status = "active_hotbar";
                    }
                }
            }

            string applied = ApplyInputs(effective, hotbar, status);

            if (status != _lastStatus || reason != _lastReason)
            {
                _lastStatus = status;
                _lastReason = reason;
                string detail = "status=" + status + " reason=" + (reason ?? string.Empty) + " applied=" + applied;
                Log.Write("input_state tick=" + _tick + " " + detail +
                          (snap != null ? " x=" + snap.X.ToString("0.0") + " y=" + snap.Y.ToString("0.0") : string.Empty));
                EmitEvent("InputStateChanged", detail);
            }

            _pendingStatus = status;
            _pendingReason = reason;
            _pendingApplied = applied;
            _pendingHotbar = hotbar;
            _postUpdatePending = true;
        }

        private static void FlushPostUpdateObservation()
        {
            bool connected = _pipe != null && _pipe.IsConnected;
            if (!connected)
            {
                if (_worldObserver != null) _worldObserver.Reset();
                return;
            }

            // This callback runs after DoUpdateInWorld, so these values include the
            // movement/physics result of the command applied in the preceding internal tick.
            GameSnapshot postUpdate = _game.ReadSnapshot();
            if (postUpdate != null && postUpdate.InWorld && postUpdate.PlayerActive)
            {
                if (_worldObserver != null)
                {
                    _worldObserver.Observe(postUpdate, _tick, _sessionId, _pipe);
                }
            }
            else if (_worldObserver != null)
            {
                _worldObserver.Reset();
            }

            if (postUpdate != null && _tick % _config.TelemetryEveryTicks == 0)
            {
                SendTelemetry(postUpdate, _pendingStatus, _pendingReason, _pendingApplied, _pendingHotbar);
            }

            if (postUpdate != null && _tick % 600 == 0)
            {
                Log.Write("heartbeat tick=" + _tick + " status=" + _pendingStatus +
                          " reason=" + _pendingReason +
                          " x=" + postUpdate.X.ToString("0.0") + " y=" + postUpdate.Y.ToString("0.0") +
                          " life=" + postUpdate.Life + " controlRight=" + postUpdate.ControlRight +
                          " applied=" + _pendingApplied + " dropped=" + _pipe.DroppedFrames);
            }
        }


        private static void TryAutoLogin(GameSnapshot snapshot)
        {
            string password = _config == null ? null : _config.AccountPassword;
            if (string.IsNullOrEmpty(password) || _loginCommandHandled)
                return;

            // Bot account passwords are generated without whitespace. Reject control
            // characters and whitespace to prevent a config value from injecting
            // additional chat commands. Never print the credential or command text.
            if (password.Length > 128)
            {
                _loginCommandHandled = true;
                Log.Write("autologin_disabled reason=password_too_long");
                return;
            }
            for (int i = 0; i < password.Length; i++)
            {
                if (char.IsWhiteSpace(password[i]) || char.IsControl(password[i]))
                {
                    _loginCommandHandled = true;
                    Log.Write("autologin_disabled reason=password_contains_whitespace_or_control");
                    return;
                }
            }

            if (snapshot == null || !snapshot.InWorld || !snapshot.PlayerActive)
            {
                _loginEligibleTicks = 0;
                _loginCommandHandled = false;
                _loginWrongCharacterLogged = false;
                return;
            }

            if (!string.Equals(
                    snapshot.PlayerName,
                    _config.CharacterName,
                    StringComparison.OrdinalIgnoreCase))
            {
                _loginEligibleTicks = 0;
                if (!_loginWrongCharacterLogged)
                {
                    Log.Write("autologin_wait reason=player_name_mismatch expected=" +
                              _config.CharacterName + " actual=" + (snapshot.PlayerName ?? string.Empty));
                    _loginWrongCharacterLogged = true;
                }
                return;
            }

            _loginWrongCharacterLogged = false;
            _loginEligibleTicks++;
            if (_loginEligibleTicks < AutoLoginDelayTicks)
                return;

            string error = _game.SendChatCommand("/login " + password);
            _loginCommandHandled = true;
            if (error == null)
            {
                Log.Write("autologin_command_queued password=redacted delayTicks=" + _loginEligibleTicks);
                EmitEvent("AutoLoginCommandQueued", "password=redacted");
            }
            else if (!_loginApiFailureLogged)
            {
                _loginApiFailureLogged = true;
                Log.Write("autologin_unavailable reason=" + error + " password=redacted");
                EmitEvent("AutoLoginUnavailable", error);
            }
        }

        private static void DrainCommands()
        {
            if (_pipe == null)
            {
                return;
            }
            CommandDto command;
            while (_pipe.TryDequeueCommand(out command))
            {
                if (command == null)
                {
                    continue;
                }
                if (command.ProtocolVersion != Protocol.Version)
                {
                    SendAck(command.Id, false, "protocol_version_mismatch");
                    continue;
                }
                if (!string.Equals(command.SessionId, _sessionId, StringComparison.Ordinal))
                {
                    SendAck(command.Id, false, "session_mismatch");
                    continue;
                }

                string type = (command.Type ?? string.Empty).Trim().ToLowerInvariant();
                if (type == "setinput" || type == "input")
                {
                    int ttl = command.TtlMs > 0 ? command.TtlMs : _config.CommandTtlMs;
                    _activeKeys = command.Keys ?? new InputKeysDto();
                    _activeCommandId = command.Id;
                    _commandReceivedUtc = DateTime.UtcNow;
                    _commandExpiresUtc = _commandReceivedUtc.AddMilliseconds(ttl);
                    if (command.AimTileX.HasValue && command.AimTileY.HasValue &&
                        command.AimTileX.Value >= 0 && command.AimTileY.Value >= 0)
                    {
                        _activeAimX = command.AimTileX.Value;
                        _activeAimY = command.AimTileY.Value;
                    }
                    else
                    {
                        _activeAimX = -1;
                        _activeAimY = -1;
                    }
                    if (command.Hotbar >= 1 && command.Hotbar <= 10)
                    {
                        _hotbarPulse = command.Hotbar;
                    }
                    Log.Write("cmd id=" + command.Id + " type=setInput ttlMs=" + ttl +
                              " keys=" + DescribeKeys(_activeKeys) +
                              (command.Hotbar > 0 ? " hotbar=" + command.Hotbar : string.Empty));
                    SendAck(command.Id, true, "accepted");
                }
                else if (type == "releaseall" || type == "release")
                {
                    _activeKeys = null;
                    _activeCommandId = command.Id;
                    _commandExpiresUtc = DateTime.MinValue;
                    _hotbarPulse = 0;
                    Log.Write("cmd id=" + command.Id + " type=releaseAll");
                    SendAck(command.Id, true, "released");
                }
                else if (type == "hotbar")
                {
                    if (command.Hotbar >= 1 && command.Hotbar <= 10)
                    {
                        _hotbarPulse = command.Hotbar;
                        Log.Write("cmd id=" + command.Id + " type=hotbar slot=" + command.Hotbar);
                        SendAck(command.Id, true, "queued_pulse");
                    }
                    else
                    {
                        Log.Write("cmd id=" + command.Id + " type=hotbar invalid_slot=" + command.Hotbar);
                        SendAck(command.Id, false, "invalid_hotbar");
                    }
                }
                else if (type == "ping")
                {
                    SendAck(command.Id, true, "pong");
                }
                else
                {
                    Log.Write("cmd id=" + command.Id + " type=" + type + " rejected=unknown_type");
                    SendAck(command.Id, false, "unknown_type");
                }
            }
        }

        private static string ApplyInputs(InputKeysDto keys, int hotbar, string status)
        {
            // Always clear only the keys owned by the adapter before applying this tick.
            _game.ClearManagedTriggers();
            bool useItem = false;
            bool useTile = false;

            if (keys != null)
            {
                _game.SetTrigger("Left", keys.Left);
                _game.SetTrigger("Right", keys.Right);
                _game.SetTrigger("Up", keys.Up);
                _game.SetTrigger("Down", keys.Down);
                _game.SetTrigger("Jump", keys.Jump);
                useItem = keys.UseItem;
                useTile = keys.UseTile;
                _game.SetTrigger("MouseLeft", useItem);
                _game.SetTrigger("MouseRight", useTile);

                if (_activeAimX >= 0 && _activeAimY >= 0)
                {
                    _game.SetAimTile((int)_activeAimX, (int)_activeAimY);
                }
            }

            if (hotbar >= 1 && hotbar <= 10)
            {
                _game.SetTrigger("Hotbar" + hotbar, true);
            }

            _game.SetMouseButtons(useItem, useTile);
            return DescribeAppliedKeys(keys, hotbar);
        }

        private static void SafeReleaseAll()
        {
            if (_game != null)
            {
                _game.ClearManagedTriggers();
                _game.SetMouseButtons(false, false);
            }
            _activeKeys = null;
            _hotbarPulse = 0;
        }

        private static string GetFullBlockReason(GameSnapshot s)
        {
            if (s == null) return "no_snapshot";
            if (s.GameMenu) return "gameMenu";
            if (s.GamePaused) return "gamePaused";
            if (s.NetMode == 2) return "dedServ";
            if (s.NetMode != 1) return "not_multiplayer_netMode=" + s.NetMode;
            if (!s.InWorld) return "not_in_world";
            if (s.BlockInput) return "blockInput";
            if (s.DrawingPlayerChat) return "drawingPlayerChat";
            if (s.EditSign) return "editSign";
            if (s.EditChest) return "editChest";
            // CopyInto returns before assigning movement controls in these exact states.
            // Release adapter-owned keys instead of repeatedly issuing inputs Terraria ignores.
            if (s.InputMode == 4) return "inputMode_XBoxGamepadUI";
            if (s.CursorIsBusy) return "cursorIsBusy";
            if (s.MapFullscreen) return "mapFullscreen";
            if (s.PlayerInventory) return "playerInventory";
            if (!s.LocalPlayerPresent) return "localPlayer_missing";
            if (!s.PlayerActive) return "player_inactive";
            if (s.PlayerDead) return "player_dead";
            if (s.PlayerGhost) return "player_ghost";
            if (s.PlayerCced) return "player_CCed";
            if (s.Spectating >= 0) return "spectating";
            if (s.IsControlledByFilm) return "isControlledByFilm";
            if (s.IsOperatingAnotherEntity) return "isOperatingAnotherEntity";
            return null;
        }

        private static string GetUseBlockReason(GameSnapshot s)
        {
            if (s.BlockMouse) return "blockMouse";
            if (s.MouseInterface) return "mouseInterface";
            return null;
        }

        private static InputKeysDto CopyWithoutUse(InputKeysDto source)
        {
            return new InputKeysDto
            {
                Left = source.Left,
                Right = source.Right,
                Up = source.Up,
                Down = source.Down,
                Jump = source.Jump,
                UseItem = false,
                UseTile = false
            };
        }

        private static string DescribeKeys(InputKeysDto keys)
        {
            if (keys == null) return "none";
            var parts = new System.Collections.Generic.List<string>();
            if (keys.Left) parts.Add("Left");
            if (keys.Right) parts.Add("Right");
            if (keys.Up) parts.Add("Up");
            if (keys.Down) parts.Add("Down");
            if (keys.Jump) parts.Add("Jump");
            if (keys.UseItem) parts.Add("UseItem");
            if (keys.UseTile) parts.Add("UseTile");
            return parts.Count == 0 ? "none" : string.Join(",", parts);
        }

        private static string DescribeAppliedKeys(InputKeysDto keys, int hotbar)
        {
            string text = DescribeKeys(keys);
            if (hotbar >= 1 && hotbar <= 10)
            {
                text = text == "none" ? "Hotbar" + hotbar : text + ",Hotbar" + hotbar;
            }
            return text;
        }

        private static void SendTelemetry(GameSnapshot s, string status, string reason, string applied, int hotbar)
        {
            _telemetrySeq++;
            long ageMs = 0;
            if (_activeCommandId != 0 && _commandReceivedUtc != default(DateTime))
            {
                ageMs = (long)(DateTime.UtcNow - _commandReceivedUtc).TotalMilliseconds;
            }
            var dto = new TelemetryDto
            {
                ProtocolVersion = Protocol.Version,
                SessionId = _sessionId,
                Seq = _telemetrySeq,
                Tick = _tick,
                TimeUtc = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ"),
                Status = status,
                BlockReason = reason ?? string.Empty,
                InWorld = s.InWorld,
                NetMode = s.NetMode,
                GameMenu = s.GameMenu,
                GamePaused = s.GamePaused,
                PlayerName = s.PlayerName ?? string.Empty,
                X = s.X,
                Y = s.Y,
                Width = s.Width,
                Height = s.Height,
                TileX = (int)Math.Floor(s.X / 16.0),
                TileY = (int)Math.Floor(s.Y / 16.0),
                Vx = s.Vx,
                Vy = s.Vy,
                Life = s.Life,
                MaxLife = s.MaxLife,
                Mana = s.Mana,
                MaxMana = s.MaxMana,
                SelectedSlot = s.SelectedSlot,
                SelectedItemType = s.SelectedItemType,
                PlayerActive = s.PlayerActive,
                Dead = s.PlayerDead,
                AppliedKeys = applied ?? string.Empty,
                ControlRight = s.ControlRight,
                ControlLeft = s.ControlLeft,
                ControlJump = s.ControlJump,
                ControlUseItem = s.ControlUseItem,
                ControlUseTile = s.ControlUseTile,
                IpcConnected = _lastConnected,
                IpcConnections = _pipe.ConnectionCount,
                DroppedFrames = _pipe.DroppedFrames,
                CommandId = _activeCommandId,
                CommandAgeMs = ageMs,
                IsControlledByFilm = s.IsControlledByFilm,
                BlockInput = s.BlockInput,
                DrawingPlayerChat = s.DrawingPlayerChat,
                EditSign = s.EditSign,
                EditChest = s.EditChest,
                MouseInterface = s.MouseInterface,
                BlockMouse = s.BlockMouse,
                InputMode = s.InputMode,
                CursorIsBusy = s.CursorIsBusy,
                TriggerLeft = s.TriggerLeft,
                TriggerRight = s.TriggerRight,
                TriggerJump = s.TriggerJump,
                Gravity = s.Gravity,
                RunAcceleration = s.RunAcceleration,
                RunSlowdown = s.RunSlowdown,
                MaxRunSpeed = s.MaxRunSpeed,
                AccRunSpeed = s.AccRunSpeed,
                JumpSpeed = s.JumpSpeed,
                JumpHeight = s.JumpHeight,
                JumpCounter = s.JumpCounter,
                ReleaseJump = s.ReleaseJump,
                OnWrongGround = s.OnWrongGround,
                Sliding = s.Sliding,
                Wet = s.Wet,
                HoneyWet = s.HoneyWet,
                LavaWet = s.LavaWet,
                GravDir = s.GravDir
            };
            _pipe.EnqueueJson(Protocol.FrameTelemetry, dto);
        }

        private static void SendAck(long id, bool accepted, string reason)
        {
            if (_pipe == null) return;
            _pipe.EnqueueJson(Protocol.FrameAck, new AckDto
            {
                Id = id,
                Accepted = accepted,
                Reason = reason ?? string.Empty,
                Tick = _tick
            });
        }

        private static void EmitEvent(string type, string detail)
        {
            if (_pipe == null) return;
            _eventSeq++;
            _pipe.EnqueueJson(Protocol.FrameEvent, new EventDto
            {
                Seq = _eventSeq,
                TimeUtc = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ"),
                Type = type,
                Detail = detail ?? string.Empty
            });
        }
    }
}

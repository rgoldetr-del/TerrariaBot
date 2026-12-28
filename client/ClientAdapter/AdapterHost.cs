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
        private static string _sessionId;

        private static long _tick;
        private static long _eventSeq;
        private static long _telemetrySeq;
        private static bool _firstTickLogged;
        private static bool _lastConnected;
        private static bool _bootstrapDone;
        private static bool _characterPrepared;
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

            _config = LoadConfig(configPath);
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
                      " ttlMs=" + _config.CommandTtlMs + " telemetryEveryTicks=" + _config.TelemetryEveryTicks);

            _game = new GameRefs(gameAssembly);
            Log.Write("game_assembly location=" + gameAssembly.Location + " version=" + _game.GameVersion);

            // Subscribe synchronously before WindowsLaunch.Main starts the engine.
            SubscribeEvent(_game.OnTickInternal, "OnInternalTick");
            SubscribeEvent(_game.OnTickThirdParty, "OnThirdPartyTick");
            SubscribeEvent(_game.OnEngineLoad, "OnEngineLoad");
            Log.Write("events_subscribed internal=OnTickForInternalCodeOnly thirdParty=OnTickForThirdPartySoftwareOnly engineLoad=OnEngineLoad");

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

        private static void OnEngineLoad()
        {
            try
            {
                _engineLoaded = true;
                Log.Write("event_engine_load");
            }
            catch (Exception ex)
            {
                Log.Write("engine_load_exception: " + ex);
            }
        }

        private static void OnThirdPartyTick()
        {
            try
            {
                BootstrapAutoJoin();
            }
            catch (Exception ex)
            {
                _bootstrapDone = true;
                Log.Write("autojoin_exception: " + ex);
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
                return;
            }

            _menuCallbacks++;
            if (_menuCallbacks < 4)
            {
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
                _characterPrepared = true;
                bool exists = _game.CharacterExists(_config.CharacterName);
                Log.Write("character_check name=" + _config.CharacterName + " exists=" + exists);
                if (!exists && _config.CreateCharacter)
                {
                    bool created = _game.CreateCharacter(_config.CharacterName);
                    Log.Write("character_create name=" + _config.CharacterName + " ok=" + created);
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
            if (connected != _lastConnected)
            {
                _lastConnected = connected;
                Log.Write("ipc_state connected=" + connected + " connections=" + _pipe.ConnectionCount + " tick=" + _tick);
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
                    EmitEvent("IpcConnected", "connections=" + _pipe.ConnectionCount);
                }
                else
                {
                    EmitEvent("IpcDisconnected", "tick=" + _tick);
                }
            }

            DrainCommands();

            GameSnapshot snap = _game.ReadSnapshot();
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

            if (snap != null && _tick % 600 == 0)
            {
                Log.Write("heartbeat tick=" + _tick + " status=" + status + " reason=" + reason +
                          " x=" + snap.X.ToString("0.0") + " y=" + snap.Y.ToString("0.0") +
                          " life=" + snap.Life + " controlRight=" + snap.ControlRight +
                          " applied=" + applied + " dropped=" + _pipe.DroppedFrames);
            }

            if (connected && snap != null && _tick % _config.TelemetryEveryTicks == 0)
            {
                SendTelemetry(snap, status, reason, applied, hotbar);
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
                CommandAgeMs = ageMs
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

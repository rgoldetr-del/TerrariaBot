using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;

namespace TerrariaBot.ClientAdapter
{
    /// <summary>
    /// Reads the live client world on Terraria's main thread. It sends one nearby-world
    /// baseline per IPC session and incremental object/tile deltas afterwards.
    /// Reflection is deliberately tolerant: optional members are omitted rather than
    /// preventing the adapter from loading against a slightly different client build.
    /// </summary>
    internal sealed class WorldObserver
    {
        private const int EntityScanEveryTicks = 6;
        private const int TileScanEveryTicks = 30;
        private const int TileRadiusX = 32;
        private const int TileRadiusY = 20;
        private const float EntityRadiusPixels = 2400f;

        private readonly Type _mainType;
        private readonly FieldInfo _npcArrayField;
        private readonly FieldInfo _itemArrayField;
        private readonly FieldInfo _projectileArrayField;
        private readonly FieldInfo _tileMapField;
        private readonly FieldInfo _maxTilesXField;
        private readonly FieldInfo _maxTilesYField;
        private readonly PropertyInfo _tileIndexer;
        private readonly MethodInfo _tileGetter;
        private readonly Dictionary<string, MemberInfo> _memberCache = new Dictionary<string, MemberInfo>();
        private readonly HashSet<string> _missingMembers = new HashSet<string>();

        private Dictionary<string, WorldObjectDto> _visibleObjects = new Dictionary<string, WorldObjectDto>();
        private Dictionary<long, WorldTileDto> _observedTiles = new Dictionary<long, WorldTileDto>();
        private bool _baselineSent;
        private bool _tileReadingDisabled;
        private long _lastDroppedFrameCount;
        private long _worldSequence;
        private string _playerStateFingerprint;
        private bool _availabilityLogged;

        public WorldObserver(Assembly gameAssembly)
        {
            if (gameAssembly == null) throw new ArgumentNullException("gameAssembly");
            _mainType = gameAssembly.GetType("Terraria.Main", false);
            if (_mainType == null) throw new TypeLoadException("Terraria.Main was not found.");

            _npcArrayField = FindStaticField(_mainType, "npc");
            _itemArrayField = FindStaticField(_mainType, "item");
            _projectileArrayField = FindStaticField(_mainType, "projectile");
            _tileMapField = FindStaticField(_mainType, "tile");
            _maxTilesXField = FindStaticField(_mainType, "maxTilesX");
            _maxTilesYField = FindStaticField(_mainType, "maxTilesY");

            Type tileMapType = _tileMapField == null ? null : _tileMapField.FieldType;
            if (tileMapType != null)
            {
                foreach (PropertyInfo property in tileMapType.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                {
                    ParameterInfo[] parameters = property.GetIndexParameters();
                    if (parameters.Length == 2 &&
                        parameters[0].ParameterType == typeof(int) &&
                        parameters[1].ParameterType == typeof(int) &&
                        property.GetGetMethod(true) != null)
                    {
                        _tileIndexer = property;
                        break;
                    }
                }

                if (_tileIndexer == null)
                {
                    _tileGetter = tileMapType.GetMethod("get_Item",
                        BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                        null, new[] { typeof(int), typeof(int) }, null);
                }
            }
        }

        public void Reset()
        {
            _baselineSent = false;
            _visibleObjects.Clear();
            _observedTiles.Clear();
            _playerStateFingerprint = null;
        }

        public void Observe(GameSnapshot player, long tick, string sessionId, PipeTransport pipe)
        {
            if (player == null || pipe == null || !pipe.IsConnected ||
                !player.InWorld || !player.PlayerActive)
            {
                return;
            }

            if (player.PlayerDead)
            {
                if (_baselineSent)
                {
                    pipe.EnqueueJson(Protocol.FrameWorldDelta, new WorldDeltaDto
                    {
                        ProtocolVersion = Protocol.Version,
                        SessionId = sessionId,
                        Seq = ++_worldSequence,
                        Tick = tick,
                        TimeUtc = UtcNow(),
                        EventType = "PlayerDied"
                    });
                }
                Reset();
                return;
            }

            long dropped = pipe.DroppedFrames;
            if (dropped > _lastDroppedFrameCount)
            {
                _lastDroppedFrameCount = dropped;
                Reset();
                Log.Write("world_resync_required droppedFrames=" + dropped);
            }

            if (_baselineSent)
            {
                EmitPlayerStateIfChanged(player, tick, sessionId, pipe);
            }

            if (tick % EntityScanEveryTicks != 0 && _baselineSent)
            {
                if (!_tileReadingDisabled && tick % TileScanEveryTicks == 0)
                {
                    ScanTiles(player, tick, sessionId, pipe, false);
                }
                return;
            }

            Dictionary<string, WorldObjectDto> currentVisible = new Dictionary<string, WorldObjectDto>();
            HashSet<string> allActiveIds = new HashSet<string>();
            HashSet<string> deadNpcIds = new HashSet<string>();
            ReadEntityArray(_npcArrayField, "npc", player, currentVisible, allActiveIds, deadNpcIds);
            ReadEntityArray(_itemArrayField, "item", player, currentVisible, allActiveIds, deadNpcIds);
            ReadEntityArray(_projectileArrayField, "projectile", player, currentVisible, allActiveIds, deadNpcIds);

            if (!_baselineSent)
            {
                List<WorldTileDto> tiles = ScanTiles(player, tick, sessionId, pipe, true);
                var snapshot = new WorldSnapshotDto
                {
                    ProtocolVersion = Protocol.Version,
                    SessionId = sessionId,
                    Seq = ++_worldSequence,
                    Tick = tick,
                    TimeUtc = UtcNow(),
                    CenterTileX = (int)Math.Floor(player.X / 16.0),
                    CenterTileY = (int)Math.Floor(player.Y / 16.0),
                    TileRadiusX = TileRadiusX,
                    TileRadiusY = TileRadiusY,
                    TileDataAvailable = !_tileReadingDisabled && _tileMapField != null && (_tileIndexer != null || _tileGetter != null),
                    PlayerX = player.X,
                    PlayerY = player.Y,
                    Life = player.Life,
                    MaxLife = player.MaxLife,
                    Mana = player.Mana,
                    MaxMana = player.MaxMana,
                    SelectedSlot = player.SelectedSlot,
                    Inventory = player.Inventory,
                    Armor = player.Armor,
                    Dyes = player.Dyes,
                    MiscEquipment = player.MiscEquipment,
                    MiscDyes = player.MiscDyes,
                    GravDir = player.GravDir,
                    Direction = player.Direction,
                    Wet = player.Wet,
                    HoneyWet = player.HoneyWet,
                    LavaWet = player.LavaWet,
                    Breath = player.Breath,
                    MaxBreath = player.MaxBreath,
                    Buffs = player.Buffs,
                    Npcs = FilterByCategory(currentVisible, "npc"),
                    Items = FilterByCategory(currentVisible, "item"),
                    Projectiles = FilterByCategory(currentVisible, "projectile"),
                    Tiles = tiles ?? new List<WorldTileDto>()
                };
                bool snapshotQueued = pipe.EnqueueJson(Protocol.FrameWorldSnapshot, snapshot);
                if (!snapshotQueued)
                {
                    _baselineSent = false;
                    return;
                }
                _visibleObjects = currentVisible;
                _playerStateFingerprint = BuildPlayerStateFingerprint(player);
                _baselineSent = true;
                _lastDroppedFrameCount = pipe.DroppedFrames;
                Log.Write("world_baseline_sent tick=" + tick +
                          " npcs=" + snapshot.Npcs.Count +
                          " items=" + snapshot.Items.Count +
                          " projectiles=" + snapshot.Projectiles.Count +
                          " tiles=" + snapshot.Tiles.Count +
                          " tileAvailable=" + snapshot.TileDataAvailable);
                return;
            }

            foreach (KeyValuePair<string, WorldObjectDto> pair in currentVisible)
            {
                WorldObjectDto previous;
                if (!_visibleObjects.TryGetValue(pair.Key, out previous))
                {
                    EmitObjectDelta(pipe, tick, sessionId, pair.Value, SpawnEvent(pair.Value.Category));
                    continue;
                }

                if (previous.TypeId != pair.Value.TypeId)
                {
                    EmitObjectDelta(pipe, tick, sessionId, previous, RemovedEvent(previous.Category));
                    EmitObjectDelta(pipe, tick, sessionId, pair.Value, SpawnEvent(pair.Value.Category));
                }
                else if (HasMaterialChange(previous, pair.Value))
                {
                    EmitObjectDelta(pipe, tick, sessionId, pair.Value, ChangedEvent(pair.Value.Category));
                }
            }

            foreach (KeyValuePair<string, WorldObjectDto> pair in _visibleObjects)
            {
                if (currentVisible.ContainsKey(pair.Key))
                {
                    continue;
                }

                WorldObjectDto previous = pair.Value;
                bool stillActive = allActiveIds.Contains(pair.Key);
                string eventType = stillActive
                    ? LeftRangeEvent(previous.Category)
                    : (deadNpcIds.Contains(pair.Key) ? "NpcDied" : RemovedEvent(previous.Category));
                EmitObjectDelta(pipe, tick, sessionId, previous, eventType);
            }

            _visibleObjects = currentVisible;
            if (!_tileReadingDisabled && tick % TileScanEveryTicks == 0)
            {
                ScanTiles(player, tick, sessionId, pipe, false);
            }
        }

        private void EmitPlayerStateIfChanged(GameSnapshot player, long tick, string sessionId, PipeTransport pipe)
        {
            string fingerprint = BuildPlayerStateFingerprint(player);
            if (string.Equals(fingerprint, _playerStateFingerprint, StringComparison.Ordinal))
            {
                return;
            }

            _playerStateFingerprint = fingerprint;
            pipe.EnqueueJson(Protocol.FrameWorldDelta, new WorldDeltaDto
            {
                ProtocolVersion = Protocol.Version,
                SessionId = sessionId,
                Seq = ++_worldSequence,
                Tick = tick,
                TimeUtc = UtcNow(),
                EventType = "PlayerStatusChanged",
                Inventory = player.Inventory,
                Armor = player.Armor,
                Dyes = player.Dyes,
                MiscEquipment = player.MiscEquipment,
                MiscDyes = player.MiscDyes,
                GravDir = player.GravDir,
                Direction = player.Direction,
                Wet = player.Wet,
                HoneyWet = player.HoneyWet,
                LavaWet = player.LavaWet,
                Breath = player.Breath,
                MaxBreath = player.MaxBreath,
                Buffs = player.Buffs
            });
        }

        private static string BuildPlayerStateFingerprint(GameSnapshot player)
        {
            var builder = new StringBuilder();
            AppendItems(builder, "inventory", player.Inventory);
            AppendItems(builder, "armor", player.Armor);
            AppendItems(builder, "dyes", player.Dyes);
            AppendItems(builder, "miscEquipment", player.MiscEquipment);
            AppendItems(builder, "miscDyes", player.MiscDyes);
            builder.Append("gravDir:").Append(player.GravDir.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)).Append('|')
                   .Append("direction:").Append(player.Direction).Append('|')
                   .Append("wet:").Append(player.Wet ? '1' : '0').Append('|')
                   .Append("honeyWet:").Append(player.HoneyWet ? '1' : '0').Append('|')
                   .Append("lavaWet:").Append(player.LavaWet ? '1' : '0').Append('|')
                   .Append("breath:").Append(player.Breath).Append('/')
                   .Append(player.MaxBreath).Append('|');
            if (player.Buffs != null)
            {
                for (int i = 0; i < player.Buffs.Count; i++)
                {
                    PlayerBuffDto buff = player.Buffs[i];
                    // Buff timers tick down continuously; quantize to seconds so this
                    // status event does not flood IPC with one message per game tick.
                    builder.Append(buff.Type).Append(',').Append(buff.Time / 60).Append(';');
                }
            }
            return builder.ToString();
        }

        private static void AppendItems(StringBuilder builder, string category, List<PlayerItemDto> items)
        {
            builder.Append(category).Append(':');
            if (items != null)
            {
                for (int i = 0; i < items.Count; i++)
                {
                    PlayerItemDto item = items[i];
                    builder.Append(item.Slot).Append(',')
                           .Append(item.Type).Append(',')
                           .Append(item.Stack).Append(',')
                           .Append(item.Prefix).Append(',')
                           .Append(item.Favorited ? '1' : '0').Append(';');
                }
            }
            builder.Append('|');
        }

        private void ReadEntityArray(
            FieldInfo arrayField,
            string category,
            GameSnapshot player,
            Dictionary<string, WorldObjectDto> visible,
            HashSet<string> allActiveIds,
            HashSet<string> deadNpcIds)
        {
            if (arrayField == null)
            {
                return;
            }

            Array entities = arrayField.GetValue(null) as Array;
            if (entities == null)
            {
                return;
            }

            float maxDistanceSquared = EntityRadiusPixels * EntityRadiusPixels;
            for (int i = 0; i < entities.Length; i++)
            {
                object entity = entities.GetValue(i);
                if (entity == null)
                {
                    continue;
                }

                string objectId = category + ":" + i;
                bool active = ReadBool(entity, false, "active");
                if (!active)
                {
                    if (category == "npc" &&
                        _visibleObjects.ContainsKey(objectId) &&
                        ReadInt(entity, int.MaxValue, "life") <= 0)
                    {
                        deadNpcIds.Add(objectId);
                    }
                    continue;
                }
                allActiveIds.Add(objectId);
                WorldObjectDto state = ReadEntity(entity, category, i);
                float dx = state.X - player.X;
                float dy = state.Y - player.Y;
                if (dx * dx + dy * dy <= maxDistanceSquared)
                {
                    visible[objectId] = state;
                }
            }
        }

        private WorldObjectDto ReadEntity(object entity, string category, int index)
        {
            object position = ReadMember(entity, "position");
            object velocity = ReadMember(entity, "velocity");
            return new WorldObjectDto
            {
                ObjectId = category + ":" + index,
                Category = category,
                TypeId = ReadInt(entity, 0, "type"),
                X = ReadVector(position, "X", "x"),
                Y = ReadVector(position, "Y", "y"),
                Vx = ReadVector(velocity, "X", "x"),
                Vy = ReadVector(velocity, "Y", "y"),
                Life = ReadInt(entity, 0, "life"),
                LifeMax = ReadInt(entity, 0, "lifeMax", "lifeMax2"),
                Stack = ReadInt(entity, 0, "stack"),
                Owner = ReadInt(entity, -1, "owner"),
                Damage = ReadInt(entity, 0, "damage"),
                TimeLeft = ReadInt(entity, 0, "timeLeft"),
                Target = ReadInt(entity, -1, "target"),
                Direction = ReadInt(entity, 0, "direction"),
                Friendly = ReadBool(entity, false, "friendly"),
                Hostile = ReadBool(entity, false, "hostile"),
                Boss = ReadBool(entity, false, "boss"),
                Chaseable = ReadBool(entity, false, "chaseable"),
                Ai0 = ReadFloatArray(entity, "ai", 0),
                Ai1 = ReadFloatArray(entity, "ai", 1),
                Ai2 = ReadFloatArray(entity, "ai", 2),
                Ai3 = ReadFloatArray(entity, "ai", 3),
                LocalAi0 = ReadFloatArray(entity, "localAI", 0),
                LocalAi1 = ReadFloatArray(entity, "localAI", 1),
                LocalAi2 = ReadFloatArray(entity, "localAI", 2),
                LocalAi3 = ReadFloatArray(entity, "localAI", 3),
                RealLife = ReadInt(entity, -1, "realLife"),
                NetId = ReadInt(entity, 0, "netID", "netId"),
                SpriteDirection = ReadInt(entity, 0, "spriteDirection")
            };
        }

        private static bool HasMaterialChange(WorldObjectDto oldValue, WorldObjectDto newValue)
        {
            float dx = oldValue.X - newValue.X;
            float dy = oldValue.Y - newValue.Y;
            float dvx = oldValue.Vx - newValue.Vx;
            float dvy = oldValue.Vy - newValue.Vy;
            return oldValue.TypeId != newValue.TypeId ||
                   oldValue.Life != newValue.Life ||
                   oldValue.LifeMax != newValue.LifeMax ||
                   oldValue.Stack != newValue.Stack ||
                   oldValue.Owner != newValue.Owner ||
                   oldValue.Damage != newValue.Damage ||
                   oldValue.Target != newValue.Target ||
                   oldValue.Direction != newValue.Direction ||
                   oldValue.Friendly != newValue.Friendly ||
                   oldValue.Hostile != newValue.Hostile ||
                   oldValue.Boss != newValue.Boss ||
                   oldValue.Chaseable != newValue.Chaseable ||
                   oldValue.RealLife != newValue.RealLife ||
                   oldValue.NetId != newValue.NetId ||
                   oldValue.SpriteDirection != newValue.SpriteDirection ||
                   Math.Abs(oldValue.Ai0 - newValue.Ai0) >= 0.25f ||
                   Math.Abs(oldValue.Ai1 - newValue.Ai1) >= 0.25f ||
                   Math.Abs(oldValue.Ai2 - newValue.Ai2) >= 0.25f ||
                   Math.Abs(oldValue.Ai3 - newValue.Ai3) >= 0.25f ||
                   Math.Abs(oldValue.LocalAi0 - newValue.LocalAi0) >= 1f ||
                   Math.Abs(oldValue.LocalAi1 - newValue.LocalAi1) >= 1f ||
                   Math.Abs(oldValue.LocalAi2 - newValue.LocalAi2) >= 1f ||
                   Math.Abs(oldValue.LocalAi3 - newValue.LocalAi3) >= 1f ||
                   dx * dx + dy * dy >= 64f ||
                   dvx * dvx + dvy * dvy >= 0.25f;
        }

        private List<WorldTileDto> ScanTiles(
            GameSnapshot player,
            long tick,
            string sessionId,
            PipeTransport pipe,
            bool baseline)
        {
            var result = new List<WorldTileDto>();
            if (_tileReadingDisabled || _tileMapField == null || (_tileIndexer == null && _tileGetter == null))
            {
                return result;
            }

            try
            {
                object tileMap = _tileMapField.GetValue(null);
                if (tileMap == null)
                {
                    return result;
                }

                int maxX = ReadStaticInt(_maxTilesXField, int.MaxValue);
                int maxY = ReadStaticInt(_maxTilesYField, int.MaxValue);
                int centerX = (int)Math.Floor(player.X / 16.0);
                int centerY = (int)Math.Floor(player.Y / 16.0);
                int minX = Math.Max(1, centerX - TileRadiusX);
                int maxScanX = Math.Min(maxX - 1, centerX + TileRadiusX);
                int minY = Math.Max(1, centerY - TileRadiusY);
                int maxScanY = Math.Min(maxY - 1, centerY + TileRadiusY);
                var current = new Dictionary<long, WorldTileDto>();

                for (int x = minX; x <= maxScanX; x++)
                {
                    for (int y = minY; y <= maxScanY; y++)
                    {
                        object tile = _tileIndexer != null
                            ? _tileIndexer.GetValue(tileMap, new object[] { x, y })
                            : _tileGetter.Invoke(tileMap, new object[] { x, y });
                        if (tile == null)
                        {
                            continue;
                        }

                        var cell = ReadTile(tile, x, y);
                        long key = TileKey(x, y);
                        current[key] = cell;
                        result.Add(cell);
                    }
                }

                if (!baseline)
                {
                    foreach (KeyValuePair<long, WorldTileDto> pair in current)
                    {
                        WorldTileDto oldTile;
                        if (!_observedTiles.TryGetValue(pair.Key, out oldTile))
                        {
                            EmitTileDelta(pipe, tick, sessionId, pair.Value, "TileObserved");
                        }
                        else if (!SameTile(oldTile, pair.Value))
                        {
                            EmitTileDelta(pipe, tick, sessionId, pair.Value, "TileChanged");
                        }
                    }
                }

                _observedTiles = current;
                if (!_availabilityLogged)
                {
                    _availabilityLogged = true;
                    Log.Write("world_tile_observer_available indexed=" + result.Count);
                }
            }
            catch (Exception ex)
            {
                _tileReadingDisabled = true;
                Log.Write("world_tile_observer_disabled: " + ex.GetType().Name + ": " + ex.Message);
                _observedTiles.Clear();
                result.Clear();
            }

            return result;
        }

        private WorldTileDto ReadTile(object tile, int x, int y)
        {
            return new WorldTileDto
            {
                X = x,
                Y = y,
                HasTile = ReadBool(tile, false, "HasTile", "hasTile"),
                TileType = ReadInt(tile, 0, "TileType", "type"),
                WallType = ReadInt(tile, 0, "WallType", "wall"),
                LiquidAmount = ReadInt(tile, 0, "LiquidAmount", "liquid"),
                LiquidType = ReadInt(tile, 0, "LiquidType", "liquidType"),
                Actuated = ReadBool(tile, false, "IsActuated", "isActuated"),
                HalfBlock = ReadBool(tile, false, "IsHalfBlock", "halfBrick"),
                Slope = ReadInt(tile, 0, "Slope", "slope")
            };
        }

        private void EmitObjectDelta(PipeTransport pipe, long tick, string sessionId, WorldObjectDto value, string eventType)
        {
            pipe.EnqueueJson(Protocol.FrameWorldDelta, new WorldDeltaDto
            {
                ProtocolVersion = Protocol.Version,
                SessionId = sessionId,
                Seq = ++_worldSequence,
                Tick = tick,
                TimeUtc = UtcNow(),
                EventType = eventType,
                Object = value
            });
        }

        private void EmitTileDelta(PipeTransport pipe, long tick, string sessionId, WorldTileDto value, string eventType)
        {
            pipe.EnqueueJson(Protocol.FrameWorldDelta, new WorldDeltaDto
            {
                ProtocolVersion = Protocol.Version,
                SessionId = sessionId,
                Seq = ++_worldSequence,
                Tick = tick,
                TimeUtc = UtcNow(),
                EventType = eventType,
                Tile = value
            });
        }

        private static List<WorldObjectDto> FilterByCategory(
            Dictionary<string, WorldObjectDto> values,
            string category)
        {
            var result = new List<WorldObjectDto>();
            foreach (WorldObjectDto value in values.Values)
            {
                if (string.Equals(value.Category, category, StringComparison.Ordinal))
                {
                    result.Add(value);
                }
            }
            return result;
        }

        private static bool SameTile(WorldTileDto a, WorldTileDto b)
        {
            return a.HasTile == b.HasTile &&
                   a.TileType == b.TileType &&
                   a.WallType == b.WallType &&
                   a.LiquidAmount == b.LiquidAmount &&
                   a.LiquidType == b.LiquidType &&
                   a.Actuated == b.Actuated &&
                   a.HalfBlock == b.HalfBlock &&
                   a.Slope == b.Slope;
        }

        private static long TileKey(int x, int y)
        {
            return ((long)x << 32) | (uint)y;
        }

        private static string SpawnEvent(string category)
        {
            if (category == "npc") return "NpcSpawned";
            if (category == "item") return "ItemAppeared";
            return "ProjectileSpawned";
        }

        private static string ChangedEvent(string category)
        {
            if (category == "npc") return "NpcStateChanged";
            if (category == "item") return "ItemStateChanged";
            return "ProjectileStateChanged";
        }

        private static string RemovedEvent(string category)
        {
            if (category == "npc") return "NpcRemoved";
            if (category == "item") return "ItemDespawned";
            return "ProjectileDestroyed";
        }

        private static string LeftRangeEvent(string category)
        {
            if (category == "npc") return "NpcLeftObservationRange";
            if (category == "item") return "ItemLeftObservationRange";
            return "ProjectileLeftObservationRange";
        }

        private static string UtcNow()
        {
            return DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ");
        }

        private static FieldInfo FindStaticField(Type type, string name)
        {
            return type.GetField(name, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
        }

        private int ReadInt(object target, int fallback, params string[] names)
        {
            object value = ReadMember(target, names);
            if (value == null) return fallback;
            try { return Convert.ToInt32(value); } catch { return fallback; }
        }

        private bool ReadBool(object target, bool fallback, params string[] names)
        {
            object value = ReadMember(target, names);
            if (value == null) return fallback;
            try { return Convert.ToBoolean(value); } catch { return fallback; }
        }

        private float ReadVector(object vector, params string[] names)
        {
            object value = ReadMember(vector, names);
            if (value == null) return 0f;
            try { return Convert.ToSingle(value); } catch { return 0f; }
        }

        private float ReadFloatArray(object target, string memberName, int index)
        {
            Array values = ReadMember(target, memberName) as Array;
            if (values == null || index < 0 || index >= values.Length)
            {
                return 0f;
            }
            try { return Convert.ToSingle(values.GetValue(index)); } catch { return 0f; }
        }

        private object ReadMember(object target, params string[] names)
        {
            if (target == null) return null;
            Type type = target.GetType();
            for (int i = 0; i < names.Length; i++)
            {
                string cacheKey = type.FullName + "|" + names[i];
                MemberInfo member;
                if (!_memberCache.TryGetValue(cacheKey, out member))
                {
                    if (_missingMembers.Contains(cacheKey))
                    {
                        continue;
                    }
                    member = (MemberInfo)type.GetField(names[i], BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                        ?? type.GetProperty(names[i], BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    if (member == null)
                    {
                        _missingMembers.Add(cacheKey);
                        continue;
                    }
                    _memberCache[cacheKey] = member;
                }

                try
                {
                    FieldInfo field = member as FieldInfo;
                    if (field != null) return field.GetValue(target);
                    PropertyInfo property = member as PropertyInfo;
                    if (property != null && property.GetIndexParameters().Length == 0)
                        return property.GetValue(target, null);
                }
                catch
                {
                }
            }
            return null;
        }

        private static int ReadStaticInt(FieldInfo field, int fallback)
        {
            if (field == null) return fallback;
            try { return Convert.ToInt32(field.GetValue(null)); } catch { return fallback; }
        }
    }
}

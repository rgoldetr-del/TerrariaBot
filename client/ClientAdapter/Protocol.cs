#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;

namespace TerrariaBot.ClientAdapter
{
    internal static class Protocol
    {
        public const int Version = 2;
        public const byte FrameHello = 1;
        public const byte FrameTelemetry = 2;
        public const byte FrameCommand = 3;
        public const byte FrameEvent = 4;
        public const byte FrameAck = 5;
        public const byte FrameWorldSnapshot = 6;
        public const byte FrameWorldDelta = 7;
        public const int MaxFrameLength = 1024 * 1024;
    }

    [DataContract]
    public sealed class AdapterConfig
    {
        [DataMember(Name = "sessionId")] public string SessionId { get; set; }
        [DataMember(Name = "pipeName")] public string PipeName { get; set; }
        [DataMember(Name = "logPath")] public string LogPath { get; set; }
        [DataMember(Name = "autoJoinHost")] public string AutoJoinHost { get; set; }
        [DataMember(Name = "autoJoinPort")] public int AutoJoinPort { get; set; }
        [DataMember(Name = "characterName")] public string CharacterName { get; set; }
        [DataMember(Name = "accountPassword")] public string AccountPassword { get; set; }
        [DataMember(Name = "createCharacter")] public bool CreateCharacter { get; set; }
        [DataMember(Name = "recreateCharacterOnFirstLaunch")] public bool RecreateCharacterOnFirstLaunch { get; set; }
        [DataMember(Name = "characterInitializationMarkerPath")] public string CharacterInitializationMarkerPath { get; set; }
        [DataMember(Name = "characterBackupDirectory")] public string CharacterBackupDirectory { get; set; }
        [DataMember(Name = "commandTtlMs")] public int CommandTtlMs { get; set; }
        [DataMember(Name = "telemetryEveryTicks")] public int TelemetryEveryTicks { get; set; }
        [DataMember(Name = "autoJoinEnabled")] public bool AutoJoinEnabled { get; set; }
    }

    [DataContract]
    public sealed class InputKeysDto
    {
        [DataMember(Name = "left", Order = 1)] public bool Left { get; set; }
        [DataMember(Name = "right", Order = 2)] public bool Right { get; set; }
        [DataMember(Name = "up", Order = 3)] public bool Up { get; set; }
        [DataMember(Name = "down", Order = 4)] public bool Down { get; set; }
        [DataMember(Name = "jump", Order = 5)] public bool Jump { get; set; }
        [DataMember(Name = "useItem", Order = 6)] public bool UseItem { get; set; }
        [DataMember(Name = "useTile", Order = 7)] public bool UseTile { get; set; }
    }

    [DataContract]
    public sealed class CommandDto
    {
        [DataMember(Name = "protocolVersion", Order = 1)] public int ProtocolVersion { get; set; }
        [DataMember(Name = "sessionId", Order = 2)] public string SessionId { get; set; }
        [DataMember(Name = "id", Order = 3)] public long Id { get; set; }
        [DataMember(Name = "type", Order = 4)] public string Type { get; set; }
        [DataMember(Name = "ttlMs", Order = 5)] public int TtlMs { get; set; }
        [DataMember(Name = "keys", Order = 6)] public InputKeysDto Keys { get; set; }
        [DataMember(Name = "hotbar", Order = 7)] public int Hotbar { get; set; }
        [DataMember(Name = "aimTileX", Order = 8)] public int? AimTileX { get; set; }
        [DataMember(Name = "aimTileY", Order = 9)] public int? AimTileY { get; set; }
    }

    [DataContract]
    public sealed class HelloDto
    {
        [DataMember(Name = "protocolVersion", Order = 1)] public int ProtocolVersion { get; set; }
        [DataMember(Name = "sessionId", Order = 2)] public string SessionId { get; set; }
        [DataMember(Name = "adapterVersion", Order = 3)] public string AdapterVersion { get; set; }
        [DataMember(Name = "gameVersion", Order = 4)] public string GameVersion { get; set; }
        [DataMember(Name = "processId", Order = 5)] public int ProcessId { get; set; }
        [DataMember(Name = "is64BitProcess", Order = 6)] public bool Is64BitProcess { get; set; }
    }

    [DataContract]
    public sealed class EventDto
    {
        [DataMember(Name = "seq", Order = 1)] public long Seq { get; set; }
        [DataMember(Name = "timeUtc", Order = 2)] public string TimeUtc { get; set; }
        [DataMember(Name = "type", Order = 3)] public string Type { get; set; }
        [DataMember(Name = "detail", Order = 4)] public string Detail { get; set; }
    }

    [DataContract]
    public sealed class TelemetryDto
    {
        [DataMember(Name = "protocolVersion", Order = 1)] public int ProtocolVersion { get; set; }
        [DataMember(Name = "sessionId", Order = 2)] public string SessionId { get; set; }
        [DataMember(Name = "seq", Order = 3)] public long Seq { get; set; }
        [DataMember(Name = "tick", Order = 4)] public long Tick { get; set; }
        [DataMember(Name = "timeUtc", Order = 5)] public string TimeUtc { get; set; }
        [DataMember(Name = "status", Order = 6)] public string Status { get; set; }
        [DataMember(Name = "blockReason", Order = 7)] public string BlockReason { get; set; }
        [DataMember(Name = "inWorld", Order = 8)] public bool InWorld { get; set; }
        [DataMember(Name = "netMode", Order = 9)] public int NetMode { get; set; }
        [DataMember(Name = "gameMenu", Order = 10)] public bool GameMenu { get; set; }
        [DataMember(Name = "gamePaused", Order = 11)] public bool GamePaused { get; set; }
        [DataMember(Name = "playerName", Order = 12)] public string PlayerName { get; set; }
        [DataMember(Name = "x", Order = 13)] public float X { get; set; }
        [DataMember(Name = "y", Order = 14)] public float Y { get; set; }
        [DataMember(Name = "tileX", Order = 15)] public int TileX { get; set; }
        [DataMember(Name = "tileY", Order = 16)] public int TileY { get; set; }
        [DataMember(Name = "vx", Order = 17)] public float Vx { get; set; }
        [DataMember(Name = "vy", Order = 18)] public float Vy { get; set; }
        [DataMember(Name = "life", Order = 19)] public int Life { get; set; }
        [DataMember(Name = "maxLife", Order = 20)] public int MaxLife { get; set; }
        [DataMember(Name = "mana", Order = 21)] public int Mana { get; set; }
        [DataMember(Name = "maxMana", Order = 22)] public int MaxMana { get; set; }
        [DataMember(Name = "selectedSlot", Order = 23)] public int SelectedSlot { get; set; }
        [DataMember(Name = "selectedItemType", Order = 24)] public int SelectedItemType { get; set; }
        [DataMember(Name = "playerActive", Order = 25)] public bool PlayerActive { get; set; }
        [DataMember(Name = "dead", Order = 26)] public bool Dead { get; set; }
        [DataMember(Name = "appliedKeys", Order = 27)] public string AppliedKeys { get; set; }
        [DataMember(Name = "controlRight", Order = 28)] public bool ControlRight { get; set; }
        [DataMember(Name = "controlLeft", Order = 29)] public bool ControlLeft { get; set; }
        [DataMember(Name = "controlJump", Order = 30)] public bool ControlJump { get; set; }
        [DataMember(Name = "controlUseItem", Order = 31)] public bool ControlUseItem { get; set; }
        [DataMember(Name = "controlUseTile", Order = 32)] public bool ControlUseTile { get; set; }
        [DataMember(Name = "ipcConnected", Order = 33)] public bool IpcConnected { get; set; }
        [DataMember(Name = "ipcConnections", Order = 34)] public int IpcConnections { get; set; }
        [DataMember(Name = "droppedFrames", Order = 35)] public long DroppedFrames { get; set; }
        [DataMember(Name = "commandId", Order = 36)] public long CommandId { get; set; }
        [DataMember(Name = "commandAgeMs", Order = 37)] public long CommandAgeMs { get; set; }
        [DataMember(Name = "isControlledByFilm", Order = 38)] public bool IsControlledByFilm { get; set; }
        [DataMember(Name = "blockInput", Order = 39)] public bool BlockInput { get; set; }
        [DataMember(Name = "drawingPlayerChat", Order = 40)] public bool DrawingPlayerChat { get; set; }
        [DataMember(Name = "editSign", Order = 41)] public bool EditSign { get; set; }
        [DataMember(Name = "editChest", Order = 42)] public bool EditChest { get; set; }
        [DataMember(Name = "mouseInterface", Order = 43)] public bool MouseInterface { get; set; }
        [DataMember(Name = "blockMouse", Order = 44)] public bool BlockMouse { get; set; }
        [DataMember(Name = "inputMode", Order = 45)] public int InputMode { get; set; }
        [DataMember(Name = "cursorIsBusy", Order = 46)] public bool CursorIsBusy { get; set; }
        [DataMember(Name = "triggerLeft", Order = 47)] public bool TriggerLeft { get; set; }
        [DataMember(Name = "triggerRight", Order = 48)] public bool TriggerRight { get; set; }
        [DataMember(Name = "triggerJump", Order = 49)] public bool TriggerJump { get; set; }
        [DataMember(Name = "gravity", Order = 50)] public float Gravity { get; set; }
        [DataMember(Name = "runAcceleration", Order = 51)] public float RunAcceleration { get; set; }
        [DataMember(Name = "runSlowdown", Order = 52)] public float RunSlowdown { get; set; }
        [DataMember(Name = "maxRunSpeed", Order = 53)] public float MaxRunSpeed { get; set; }
        [DataMember(Name = "accRunSpeed", Order = 54)] public float AccRunSpeed { get; set; }
        [DataMember(Name = "jumpSpeed", Order = 55)] public float JumpSpeed { get; set; }
        [DataMember(Name = "jumpHeight", Order = 56)] public int JumpHeight { get; set; }
        [DataMember(Name = "jumpCounter", Order = 57)] public int JumpCounter { get; set; }
        [DataMember(Name = "releaseJump", Order = 58)] public bool ReleaseJump { get; set; }
        [DataMember(Name = "onWrongGround", Order = 59)] public bool OnWrongGround { get; set; }
        [DataMember(Name = "sliding", Order = 60)] public bool Sliding { get; set; }
        [DataMember(Name = "wet", Order = 61)] public bool Wet { get; set; }
        [DataMember(Name = "honeyWet", Order = 62)] public bool HoneyWet { get; set; }
        [DataMember(Name = "lavaWet", Order = 63)] public bool LavaWet { get; set; }
        [DataMember(Name = "gravDir", Order = 64)] public float GravDir { get; set; }
        [DataMember(Name = "width", Order = 65)] public int Width { get; set; }
        [DataMember(Name = "height", Order = 66)] public int Height { get; set; }
    }

    [DataContract]
    public sealed class AckDto
    {
        [DataMember(Name = "id", Order = 1)] public long Id { get; set; }
        [DataMember(Name = "accepted", Order = 2)] public bool Accepted { get; set; }
        [DataMember(Name = "reason", Order = 3)] public string Reason { get; set; }
        [DataMember(Name = "tick", Order = 4)] public long Tick { get; set; }
    }

    [DataContract]
    public sealed class PlayerItemDto
    {
        [DataMember(Name = "slot", Order = 1)] public int Slot { get; set; }
        [DataMember(Name = "type", Order = 2)] public int Type { get; set; }
        [DataMember(Name = "stack", Order = 3)] public int Stack { get; set; }
        [DataMember(Name = "prefix", Order = 4)] public int Prefix { get; set; }
        [DataMember(Name = "favorited", Order = 5)] public bool Favorited { get; set; }
    }

    [DataContract]
    public sealed class PlayerBuffDto
    {
        [DataMember(Name = "type", Order = 1)] public int Type { get; set; }
        [DataMember(Name = "time", Order = 2)] public int Time { get; set; }
    }

    [DataContract]
    public sealed class WorldObjectDto
    {
        [DataMember(Name = "objectId", Order = 1)] public string ObjectId { get; set; }
        [DataMember(Name = "category", Order = 2)] public string Category { get; set; }
        [DataMember(Name = "typeId", Order = 3)] public int TypeId { get; set; }
        [DataMember(Name = "x", Order = 4)] public float X { get; set; }
        [DataMember(Name = "y", Order = 5)] public float Y { get; set; }
        [DataMember(Name = "vx", Order = 6)] public float Vx { get; set; }
        [DataMember(Name = "vy", Order = 7)] public float Vy { get; set; }
        [DataMember(Name = "life", Order = 8)] public int Life { get; set; }
        [DataMember(Name = "lifeMax", Order = 9)] public int LifeMax { get; set; }
        [DataMember(Name = "stack", Order = 10)] public int Stack { get; set; }
        [DataMember(Name = "owner", Order = 11)] public int Owner { get; set; }
        [DataMember(Name = "damage", Order = 12)] public int Damage { get; set; }
        [DataMember(Name = "timeLeft", Order = 13)] public int TimeLeft { get; set; }
        [DataMember(Name = "target", Order = 14)] public int Target { get; set; }
        [DataMember(Name = "direction", Order = 15)] public int Direction { get; set; }
        [DataMember(Name = "friendly", Order = 16)] public bool Friendly { get; set; }
        [DataMember(Name = "hostile", Order = 17)] public bool Hostile { get; set; }
        [DataMember(Name = "boss", Order = 18)] public bool Boss { get; set; }
        [DataMember(Name = "chaseable", Order = 19)] public bool Chaseable { get; set; }
        [DataMember(Name = "ai0", Order = 20)] public float Ai0 { get; set; }
        [DataMember(Name = "ai1", Order = 21)] public float Ai1 { get; set; }
        [DataMember(Name = "ai2", Order = 22)] public float Ai2 { get; set; }
        [DataMember(Name = "ai3", Order = 23)] public float Ai3 { get; set; }
        [DataMember(Name = "localAi0", Order = 24)] public float LocalAi0 { get; set; }
        [DataMember(Name = "localAi1", Order = 25)] public float LocalAi1 { get; set; }
        [DataMember(Name = "localAi2", Order = 26)] public float LocalAi2 { get; set; }
        [DataMember(Name = "localAi3", Order = 27)] public float LocalAi3 { get; set; }
        [DataMember(Name = "realLife", Order = 28)] public int RealLife { get; set; }
        [DataMember(Name = "netId", Order = 29)] public int NetId { get; set; }
        [DataMember(Name = "spriteDirection", Order = 30)] public int SpriteDirection { get; set; }
    }

    [DataContract]
    public sealed class WorldTileDto
    {
        [DataMember(Name = "x", Order = 1)] public int X { get; set; }
        [DataMember(Name = "y", Order = 2)] public int Y { get; set; }
        [DataMember(Name = "hasTile", Order = 3)] public bool HasTile { get; set; }
        [DataMember(Name = "tileType", Order = 4)] public int TileType { get; set; }
        [DataMember(Name = "wallType", Order = 5)] public int WallType { get; set; }
        [DataMember(Name = "liquidAmount", Order = 6)] public int LiquidAmount { get; set; }
        [DataMember(Name = "liquidType", Order = 7)] public int LiquidType { get; set; }
        [DataMember(Name = "actuated", Order = 8)] public bool Actuated { get; set; }
        [DataMember(Name = "halfBlock", Order = 9)] public bool HalfBlock { get; set; }
        [DataMember(Name = "slope", Order = 10)] public int Slope { get; set; }
    }

    [DataContract]
    public sealed class WorldSnapshotDto
    {
        [DataMember(Name = "protocolVersion", Order = 1)] public int ProtocolVersion { get; set; }
        [DataMember(Name = "sessionId", Order = 2)] public string SessionId { get; set; }
        [DataMember(Name = "seq", Order = 3)] public long Seq { get; set; }
        [DataMember(Name = "tick", Order = 4)] public long Tick { get; set; }
        [DataMember(Name = "timeUtc", Order = 5)] public string TimeUtc { get; set; }
        [DataMember(Name = "centerTileX", Order = 6)] public int CenterTileX { get; set; }
        [DataMember(Name = "centerTileY", Order = 7)] public int CenterTileY { get; set; }
        [DataMember(Name = "tileRadiusX", Order = 8)] public int TileRadiusX { get; set; }
        [DataMember(Name = "tileRadiusY", Order = 9)] public int TileRadiusY { get; set; }
        [DataMember(Name = "tileDataAvailable", Order = 10)] public bool TileDataAvailable { get; set; }
        [DataMember(Name = "npcs", Order = 11)] public List<WorldObjectDto> Npcs { get; set; }
        [DataMember(Name = "items", Order = 12)] public List<WorldObjectDto> Items { get; set; }
        [DataMember(Name = "projectiles", Order = 13)] public List<WorldObjectDto> Projectiles { get; set; }
        [DataMember(Name = "tiles", Order = 14)] public List<WorldTileDto> Tiles { get; set; }
        [DataMember(Name = "playerX", Order = 15)] public float PlayerX { get; set; }
        [DataMember(Name = "playerY", Order = 16)] public float PlayerY { get; set; }
        [DataMember(Name = "life", Order = 17)] public int Life { get; set; }
        [DataMember(Name = "maxLife", Order = 18)] public int MaxLife { get; set; }
        [DataMember(Name = "mana", Order = 19)] public int Mana { get; set; }
        [DataMember(Name = "maxMana", Order = 20)] public int MaxMana { get; set; }
        [DataMember(Name = "selectedSlot", Order = 21)] public int SelectedSlot { get; set; }
        [DataMember(Name = "inventory", Order = 22)] public List<PlayerItemDto> Inventory { get; set; }
        [DataMember(Name = "armor", Order = 23)] public List<PlayerItemDto> Armor { get; set; }
        [DataMember(Name = "dyes", Order = 24)] public List<PlayerItemDto> Dyes { get; set; }
        [DataMember(Name = "miscEquipment", Order = 25)] public List<PlayerItemDto> MiscEquipment { get; set; }
        [DataMember(Name = "miscDyes", Order = 26)] public List<PlayerItemDto> MiscDyes { get; set; }
        [DataMember(Name = "gravDir", Order = 27)] public float GravDir { get; set; }
        [DataMember(Name = "direction", Order = 28)] public int Direction { get; set; }
        [DataMember(Name = "wet", Order = 29)] public bool Wet { get; set; }
        [DataMember(Name = "honeyWet", Order = 30)] public bool HoneyWet { get; set; }
        [DataMember(Name = "lavaWet", Order = 31)] public bool LavaWet { get; set; }
        [DataMember(Name = "breath", Order = 32)] public int Breath { get; set; }
        [DataMember(Name = "maxBreath", Order = 33)] public int MaxBreath { get; set; }
        [DataMember(Name = "buffs", Order = 34)] public List<PlayerBuffDto> Buffs { get; set; }
    }

    [DataContract]
    public sealed class WorldDeltaDto
    {
        [DataMember(Name = "protocolVersion", Order = 1)] public int ProtocolVersion { get; set; }
        [DataMember(Name = "sessionId", Order = 2)] public string SessionId { get; set; }
        [DataMember(Name = "seq", Order = 3)] public long Seq { get; set; }
        [DataMember(Name = "tick", Order = 4)] public long Tick { get; set; }
        [DataMember(Name = "timeUtc", Order = 5)] public string TimeUtc { get; set; }
        [DataMember(Name = "eventType", Order = 6)] public string EventType { get; set; }
        [DataMember(Name = "object", Order = 7, EmitDefaultValue = false)] public WorldObjectDto Object { get; set; }
        [DataMember(Name = "tile", Order = 8, EmitDefaultValue = false)] public WorldTileDto Tile { get; set; }
        [DataMember(Name = "inventory", Order = 9, EmitDefaultValue = false)] public List<PlayerItemDto> Inventory { get; set; }
        [DataMember(Name = "armor", Order = 10, EmitDefaultValue = false)] public List<PlayerItemDto> Armor { get; set; }
        [DataMember(Name = "dyes", Order = 11, EmitDefaultValue = false)] public List<PlayerItemDto> Dyes { get; set; }
        [DataMember(Name = "miscEquipment", Order = 12, EmitDefaultValue = false)] public List<PlayerItemDto> MiscEquipment { get; set; }
        [DataMember(Name = "miscDyes", Order = 13, EmitDefaultValue = false)] public List<PlayerItemDto> MiscDyes { get; set; }
        [DataMember(Name = "gravDir", Order = 14)] public float GravDir { get; set; }
        [DataMember(Name = "direction", Order = 15)] public int Direction { get; set; }
        [DataMember(Name = "wet", Order = 16)] public bool Wet { get; set; }
        [DataMember(Name = "honeyWet", Order = 17)] public bool HoneyWet { get; set; }
        [DataMember(Name = "lavaWet", Order = 18)] public bool LavaWet { get; set; }
        [DataMember(Name = "breath", Order = 19)] public int Breath { get; set; }
        [DataMember(Name = "maxBreath", Order = 20)] public int MaxBreath { get; set; }
        [DataMember(Name = "buffs", Order = 21, EmitDefaultValue = false)] public List<PlayerBuffDto> Buffs { get; set; }
    }

    internal static class JsonCodec
    {
        private static readonly Encoding Utf8NoBom = new UTF8Encoding(false);

        public static byte[] Serialize<T>(T value)
        {
            var serializer = new DataContractJsonSerializer(typeof(T));
            using (var ms = new MemoryStream())
            {
                serializer.WriteObject(ms, value);
                return ms.ToArray();
            }
        }

        public static T Deserialize<T>(byte[] payload) where T : class
        {
            if (payload == null || payload.Length == 0)
            {
                return null;
            }
            var serializer = new DataContractJsonSerializer(typeof(T));
            using (var ms = new MemoryStream(payload))
            {
                return serializer.ReadObject(ms) as T;
            }
        }

        public static string Utf8(byte[] bytes)
        {
            return bytes == null ? string.Empty : Utf8NoBom.GetString(bytes);
        }
    }

    internal static class FrameCodec
    {
        public static byte[] Build(byte kind, byte[] payload)
        {
            int payloadLength = payload == null ? 0 : payload.Length;
            int bodyLength = 1 + payloadLength;
            var frame = new byte[4 + bodyLength];
            frame[0] = (byte)(bodyLength & 0xFF);
            frame[1] = (byte)((bodyLength >> 8) & 0xFF);
            frame[2] = (byte)((bodyLength >> 16) & 0xFF);
            frame[3] = (byte)((bodyLength >> 24) & 0xFF);
            frame[4] = kind;
            if (payloadLength > 0)
            {
                Buffer.BlockCopy(payload, 0, frame, 5, payloadLength);
            }
            return frame;
        }

        public static byte[] BuildJson<T>(byte kind, T value)
        {
            return Build(kind, JsonCodec.Serialize(value));
        }

        /// <summary>Reads one frame. Returns null on clean EOF. Throws on protocol error.</summary>
        public static Frame Read(Stream stream)
        {
            var header = ReadExact(stream, 4);
            if (header == null)
            {
                return null;
            }
            int length = header[0] | (header[1] << 8) | (header[2] << 16) | (header[3] << 24);
            if (length < 1 || length > Protocol.MaxFrameLength)
            {
                throw new InvalidDataException("Invalid frame length: " + length);
            }
            var body = ReadExact(stream, length);
            if (body == null)
            {
                return null;
            }
            var payload = new byte[length - 1];
            if (payload.Length > 0)
            {
                Buffer.BlockCopy(body, 1, payload, 0, payload.Length);
            }
            return new Frame(body[0], payload);
        }

        private static byte[] ReadExact(Stream stream, int count)
        {
            var buffer = new byte[count];
            int offset = 0;
            while (offset < count)
            {
                int read;
                try
                {
                    read = stream.Read(buffer, offset, count - offset);
                }
                catch (IOException)
                {
                    return null;
                }
                if (read <= 0)
                {
                    return null;
                }
                offset += read;
            }
            return buffer;
        }
    }

    internal sealed class Frame
    {
        public Frame(byte kind, byte[] payload)
        {
            Kind = kind;
            Payload = payload;
        }

        public byte Kind { get; private set; }
        public byte[] Payload { get; private set; }
    }
}

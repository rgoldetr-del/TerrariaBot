using System;
using System.Buffers.Binary;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace TerrariaBot.EngineOracle;

/// <summary>
/// Версия отдельного локального протокола между планировщиком и процессом Engine Oracle.
/// Она не связана с версией игрового ClientAdapter.
/// </summary>
public static class EngineOracleProtocol
{
    public const int Version = 1;
    public const int MaxFrameLength = 32 * 1024 * 1024;

    public const string Hello = "hello";
    public const string LoadArena = "loadArena";
    public const string SetState = "setState";
    public const string Rollout = "rollout";
    public const string Benchmark = "benchmark";
    public const string Ping = "ping";
    public const string Status = "status";
    public const string Shutdown = "shutdown";

    internal static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };
}

/// <summary>Единый конверт запросов и ответов Engine Oracle.</summary>
public sealed class EngineOracleFrame
{
    public int ProtocolVersion { get; init; } = EngineOracleProtocol.Version;
    public long RequestId { get; init; }
    public string Operation { get; init; } = string.Empty;
    public bool Success { get; init; } = true;
    public string? Error { get; init; }
    public JsonElement Payload { get; init; }

    public static EngineOracleFrame Request<T>(long requestId, string operation, T payload)
        => new()
        {
            RequestId = requestId,
            Operation = operation,
            Payload = JsonSerializer.SerializeToElement(payload, EngineOracleProtocol.JsonOptions)
        };

    public static EngineOracleFrame Response<T>(
        long requestId,
        string operation,
        T payload,
        bool success = true,
        string? error = null)
        => new()
        {
            RequestId = requestId,
            Operation = operation,
            Success = success,
            Error = error,
            Payload = JsonSerializer.SerializeToElement(payload, EngineOracleProtocol.JsonOptions)
        };

    public T? ReadPayload<T>()
    {
        if (Payload.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
            return default;
        return Payload.Deserialize<T>(EngineOracleProtocol.JsonOptions);
    }
}

/// <summary>Чтение и запись кадров с четырёхбайтовым little-endian префиксом длины.</summary>
public static class EngineOracleFrameCodec
{
    public static async ValueTask<EngineOracleFrame?> ReadAsync(
        Stream stream,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);

        byte[] header = new byte[sizeof(int)];
        int firstRead = await stream.ReadAsync(header.AsMemory(0, header.Length), cancellationToken)
            .ConfigureAwait(false);
        if (firstRead == 0)
            return null;

        await ReadRemainingAsync(stream, header, firstRead, cancellationToken).ConfigureAwait(false);
        int length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length <= 0 || length > EngineOracleProtocol.MaxFrameLength)
            throw new InvalidDataException($"Недопустимый размер кадра Engine Oracle: {length}.");

        byte[] payload = new byte[length];
        await ReadRemainingAsync(stream, payload, 0, cancellationToken).ConfigureAwait(false);
        EngineOracleFrame frame = JsonSerializer.Deserialize<EngineOracleFrame>(
            payload, EngineOracleProtocol.JsonOptions)
            ?? throw new InvalidDataException("Кадр Engine Oracle содержит пустой JSON.");

        if (frame.ProtocolVersion != EngineOracleProtocol.Version)
            throw new InvalidDataException(
                $"Несовместимая версия Engine Oracle: получена {frame.ProtocolVersion}, ожидается {EngineOracleProtocol.Version}.");
        if (frame.RequestId < 0 || string.IsNullOrWhiteSpace(frame.Operation))
            throw new InvalidDataException("Кадр Engine Oracle не содержит корректный requestId/operation.");

        return frame;
    }

    public static async ValueTask WriteAsync(
        Stream stream,
        EngineOracleFrame frame,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(frame);

        if (frame.ProtocolVersion != EngineOracleProtocol.Version)
            throw new InvalidDataException("Нельзя отправить кадр с несовместимой версией Engine Oracle.");
        if (frame.RequestId < 0 || string.IsNullOrWhiteSpace(frame.Operation))
            throw new InvalidDataException("Нельзя отправить кадр без requestId/operation.");

        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(frame, EngineOracleProtocol.JsonOptions);
        if (payload.Length <= 0 || payload.Length > EngineOracleProtocol.MaxFrameLength)
            throw new InvalidDataException($"Размер кадра Engine Oracle вне диапазона: {payload.Length}.");

        byte[] header = new byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(header, payload.Length);
        await stream.WriteAsync(header.AsMemory(), cancellationToken).ConfigureAwait(false);
        await stream.WriteAsync(payload.AsMemory(), cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task ReadRemainingAsync(
        Stream stream,
        byte[] buffer,
        int alreadyRead,
        CancellationToken cancellationToken)
    {
        int offset = alreadyRead;
        while (offset < buffer.Length)
        {
            int count = await stream.ReadAsync(
                buffer.AsMemory(offset, buffer.Length - offset), cancellationToken).ConfigureAwait(false);
            if (count == 0)
                throw new EndOfStreamException("Соединение закрыто посреди кадра Engine Oracle.");
            offset += count;
        }
    }
}

public sealed class EngineOracleHelloRequest
{
    public string ClientName { get; init; } = "TerrariaBot";
    public int RequiredProtocolVersion { get; init; } = EngineOracleProtocol.Version;
}

public sealed class EngineOracleHelloResponse
{
    public int ProtocolVersion { get; init; }
    public bool OracleMode { get; init; }
    public bool DedicatedServer { get; init; }
    public string WorldName { get; init; } = string.Empty;
    public string EngineAssembly { get; init; } = string.Empty;
    public string EngineVersion { get; init; } = string.Empty;
    public string EngineMvid { get; init; } = string.Empty;
}

public sealed class EngineOracleBenchmarkRequest
{
    public int UpdateCalls { get; init; } = 10000;
    public int BatchSize { get; init; } = 100;
    public int WarmupCalls { get; init; } = 1000;
    public int Seed { get; init; } = 1462;
}

public sealed class EngineOracleBenchmarkResponse
{
    public bool Completed { get; init; }
    public int UpdateCalls { get; init; }
    public int WarmupCalls { get; init; }
    public int BatchCount { get; init; }
    public double MedianMicrosecondsPerUpdate { get; init; }
    public double MinimumMicrosecondsPerUpdate { get; init; }
    public double MaximumMicrosecondsPerUpdate { get; init; }
    public double TotalMeasuredMilliseconds { get; init; }
    public string EngineVersion { get; init; } = string.Empty;
}

public sealed class EngineOraclePingResponse
{
    public bool Pong { get; init; }
    public string State { get; init; } = string.Empty;
}

public sealed class EngineOracleStatusResponse
{
    public string State { get; init; } = "starting";
    public bool Connected { get; init; }
    public bool ArenaLoaded { get; init; }
    public bool PlayerStateLoaded { get; init; }
    public bool RolloutActive { get; init; }
    public string WorldName { get; init; } = string.Empty;
    public string EngineVersion { get; init; } = string.Empty;
    public long CompletedRollouts { get; init; }
    public long CompletedEngineTicks { get; init; }
}

public sealed class EngineOracleTileDto
{
    public int X { get; init; }
    public int Y { get; init; }
    public bool Known { get; init; }
    public ushort Type { get; init; }
    public bool Active { get; init; }
    public bool Actuated { get; init; }
    public bool HalfBrick { get; init; }
    public byte Slope { get; init; }
    public byte Liquid { get; init; }
    public byte LiquidType { get; init; }
}

public sealed class EngineOracleArenaDto
{
    public string WorldFingerprint { get; init; } = string.Empty;
    public int MinX { get; init; }
    public int MinY { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    public EngineOracleTileDto[] Tiles { get; init; } = Array.Empty<EngineOracleTileDto>();
}

public sealed class EngineOracleLoadArenaResponse
{
    public bool Loaded { get; init; }
    public string WorldFingerprint { get; init; } = string.Empty;
    public int CellCount { get; init; }
    public int MinX { get; init; }
    public int MinY { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
}

public sealed class EngineOracleSetStateResponse
{
    public bool Accepted { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    public float X { get; init; }
    public float Y { get; init; }
}

public sealed class EngineOraclePlayerStateDto
{
    public float X { get; init; }
    public float Y { get; init; }
    public float VelocityX { get; init; }
    public float VelocityY { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    public int Direction { get; init; } = 1;
    public float GravDir { get; init; } = 1f;
    public bool HasMobilityProfile { get; init; }
    public int Life { get; init; } = 100;
    public int MaxLife { get; init; } = 100;
    public int Mana { get; init; } = 20;
    public int MaxMana { get; init; } = 20;
    public float Gravity { get; init; }
    public float RunAcceleration { get; init; }
    public float RunSlowdown { get; init; }
    public float MaxRunSpeed { get; init; }
    public float AccRunSpeed { get; init; }
    public float JumpSpeed { get; init; }
    public int JumpHeight { get; init; }
    public int JumpCounter { get; init; }
    public bool ReleaseJump { get; init; } = true;
    public bool OnWrongGround { get; init; }
    public bool Sliding { get; init; }
    public bool Wet { get; init; }
    public bool HoneyWet { get; init; }
    public bool LavaWet { get; init; }
}

public sealed class EngineOracleInputSpanDto
{
    public int Ticks { get; init; }
    public bool Left { get; init; }
    public bool Right { get; init; }
    public bool Up { get; init; }
    public bool Down { get; init; }
    public bool Jump { get; init; }
}

public sealed class EngineOracleRolloutRequest
{
    public int Seed { get; init; }
    public int MaxTicks { get; init; }
    public EngineOracleInputSpanDto[] Inputs { get; init; } = Array.Empty<EngineOracleInputSpanDto>();
}

public sealed class EngineOracleFrameSampleDto
{
    public int Tick { get; init; }
    public float X { get; init; }
    public float Y { get; init; }
    public float VelocityX { get; init; }
    public float VelocityY { get; init; }
    public bool GroundedBefore { get; init; }
    public bool GroundedAfter { get; init; }
    public bool LavaWet { get; init; }
    public bool Left { get; init; }
    public bool Right { get; init; }
    public bool Up { get; init; }
    public bool Down { get; init; }
    public bool Jump { get; init; }
}

public sealed class EngineOracleRolloutResponse
{
    public bool Completed { get; init; }
    public string Outcome { get; init; } = string.Empty;
    public int Ticks { get; init; }
    public float EndX { get; init; }
    public float EndY { get; init; }
    public float EndVelocityX { get; init; }
    public float EndVelocityY { get; init; }
    public bool Grounded { get; init; }
    public bool LavaWet { get; init; }
    public EngineOracleFrameSampleDto[] Frames { get; init; } = Array.Empty<EngineOracleFrameSampleDto>();
}

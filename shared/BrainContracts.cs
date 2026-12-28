using System.Text.Json.Serialization;

namespace TerrariaBot.Contracts;

/// <summary>Shared version for the local Brain ↔ BotClient JSON contract.</summary>
public static class BrainContract
{
    public const int CurrentVersion = 1;
}

/// <summary>GET /order response payload.</summary>
public sealed record BrainOrderEnvelope(
    [property: JsonPropertyName("contractVersion")] int ContractVersion,
    [property: JsonPropertyName("seq")] long Seq,
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("x")] int X,
    [property: JsonPropertyName("y")] int Y,
    [property: JsonPropertyName("arg")] string Arg,
    [property: JsonPropertyName("hasTtl")] bool HasTtl,
    [property: JsonPropertyName("ttlTicks")] int TtlTicks);

/// <summary>POST /telemetry request payload.</summary>
public sealed record BrainTelemetryEnvelope(
    [property: JsonPropertyName("contractVersion")] int ContractVersion,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("seq")] long Seq,
    [property: JsonPropertyName("state")] string State,
    [property: JsonPropertyName("action")] string Action,
    [property: JsonPropertyName("done")] bool Done,
    [property: JsonPropertyName("posTile")] int[] PosTile);

/// <summary>GET /tilemeta response payload.</summary>
public sealed record BrainTileMetadataEnvelope(
    [property: JsonPropertyName("contractVersion")] int ContractVersion,
    [property: JsonPropertyName("count")] int Count,
    [property: JsonPropertyName("solid")] bool[] Solid,
    [property: JsonPropertyName("solidTop")] bool[] SolidTop,
    [property: JsonPropertyName("rope")] bool[] Rope,
    [property: JsonPropertyName("closedDoors")] bool[] ClosedDoors);

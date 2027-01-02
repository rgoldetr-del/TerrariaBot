using TerrariaBot.EngineOracle;

static void Require(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

static async Task TestFrameRoundTrip()
{
    var request = EngineOracleFrame.Request(
        17,
        EngineOracleProtocol.LoadArena,
        new EngineOracleArenaDto
        {
            WorldFingerprint = "test-world",
            MinX = 10,
            MinY = 20,
            Width = 2,
            Height = 1,
            Tiles =
            [
                new EngineOracleTileDto { X = 10, Y = 20, Known = true, Type = 1, Active = true },
                new EngineOracleTileDto { X = 11, Y = 20, Known = true }
            ]
        });

    using var stream = new MemoryStream();
    await EngineOracleFrameCodec.WriteAsync(stream, request);
    Require(stream.Length > sizeof(int), "Кадр должен содержать длину и JSON.");

    stream.Position = 0;
    EngineOracleFrame? read = await EngineOracleFrameCodec.ReadAsync(stream);
    Require(read is not null, "Кадр должен быть прочитан.");
    Require(read!.RequestId == 17, "requestId должен сохраниться.");
    Require(read.Operation == EngineOracleProtocol.LoadArena, "Операция должна сохраниться.");
    EngineOracleArenaDto? arena = read.ReadPayload<EngineOracleArenaDto>();
    Require(arena?.WorldFingerprint == "test-world", "Fingerprint мира должен сохраниться.");
    Require(arena.Tiles.Length == 2 && arena.Tiles[0].Active, "Данные тайлов должны сохраниться.");
}

static async Task TestResponseEnvelope()
{
    var response = EngineOracleFrame.Response(
        21,
        EngineOracleProtocol.Rollout,
        new EngineOracleRolloutResponse
        {
            Completed = true,
            Outcome = "landed",
            Ticks = 4,
            Frames = [new EngineOracleFrameSampleDto { Tick = 1, X = 10.5f, GroundedAfter = true }]
        });

    using var stream = new MemoryStream();
    await EngineOracleFrameCodec.WriteAsync(stream, response);
    stream.Position = 0;
    EngineOracleFrame read = (await EngineOracleFrameCodec.ReadAsync(stream))!;
    EngineOracleRolloutResponse payload = read.ReadPayload<EngineOracleRolloutResponse>()!;
    Require(payload.Completed && payload.Ticks == 4 && payload.Frames[0].X == 10.5f,
        "Ответ и покадровая трасса должны сериализоваться без потери значений.");
}

static async Task TestRejectInvalidLength()
{
    using var stream = new MemoryStream(BitConverter.GetBytes(EngineOracleProtocol.MaxFrameLength + 1));
    bool rejected = false;
    try { await EngineOracleFrameCodec.ReadAsync(stream); }
    catch (InvalidDataException) { rejected = true; }
    Require(rejected, "Слишком большой кадр должен быть отвергнут до выделения буфера.");
}

static async Task TestRejectPartialFrame()
{
    using var stream = new MemoryStream([5, 0, 0, 0, (byte)'{']);
    bool rejected = false;
    try { await EngineOracleFrameCodec.ReadAsync(stream); }
    catch (EndOfStreamException) { rejected = true; }
    Require(rejected, "Оборванный кадр должен завершаться понятной ошибкой.");
}

static async Task TestBenchmarkContractRoundTrip()
{
    var request = EngineOracleFrame.Request(
        31,
        EngineOracleProtocol.Benchmark,
        new EngineOracleBenchmarkRequest
        {
            UpdateCalls = 10000,
            BatchSize = 100,
            WarmupCalls = 1000,
            Seed = 1462
        });
    using var stream = new MemoryStream();
    await EngineOracleFrameCodec.WriteAsync(stream, request);
    stream.Position = 0;
    EngineOracleFrame frame = (await EngineOracleFrameCodec.ReadAsync(stream))!;
    EngineOracleBenchmarkRequest payload = frame.ReadPayload<EngineOracleBenchmarkRequest>()!;
    Require(frame.Operation == EngineOracleProtocol.Benchmark, "Операция benchmark должна сохраняться.");
    Require(payload.UpdateCalls == 10000 && payload.BatchSize == 100 && payload.WarmupCalls == 1000,
        "Параметры benchmark должны сериализоваться.");
}


await TestFrameRoundTrip();
await TestResponseEnvelope();
await TestRejectInvalidLength();
await TestRejectPartialFrame();
await TestBenchmarkContractRoundTrip();
Console.WriteLine("Engine Oracle contract tests passed: request/response round-trip, tile snapshot payload, frame bounds and truncated-frame guard.");

static async Task TestNamedPipeClientRoundTrip()
{
    string pipeName = "EngineOracleTests_" + Guid.NewGuid().ToString("N");
    using var server = new System.IO.Pipes.NamedPipeServerStream(
        pipeName,
        System.IO.Pipes.PipeDirection.InOut,
        1,
        System.IO.Pipes.PipeTransmissionMode.Byte,
        System.IO.Pipes.PipeOptions.Asynchronous);

    Task serverTask = Task.Run(async () =>
    {
        await server.WaitForConnectionAsync();
        EngineOracleFrame? request = await EngineOracleFrameCodec.ReadAsync(server);
        Require(request is not null, "Named Pipe должен принять запрос клиента.");
        Require(request!.Operation == EngineOracleProtocol.Hello, "Клиент должен отправить hello.");
        EngineOracleHelloRequest payload = request.ReadPayload<EngineOracleHelloRequest>()!;
        Require(payload.RequiredProtocolVersion == EngineOracleProtocol.Version, "Версия hello должна совпадать.");
        await EngineOracleFrameCodec.WriteAsync(
            server,
            EngineOracleFrame.Response(
                request.RequestId,
                request.Operation,
                new EngineOracleHelloResponse
                {
                    ProtocolVersion = EngineOracleProtocol.Version,
                    OracleMode = true,
                    DedicatedServer = true,
                    WorldName = "TerrariaBotOracle",
                    EngineAssembly = "OTAPI",
                    EngineVersion = "1.4.6.2",
                    EngineMvid = "test-mvid"
                }));
    });

    await using EngineOraclePipeClient client =
        await EngineOraclePipeClient.ConnectAsync(pipeName, TimeSpan.FromSeconds(5));
    EngineOracleHelloResponse response = await client.HelloAsync(TimeSpan.FromSeconds(5));
    await serverTask;

    Require(response.ProtocolVersion == EngineOracleProtocol.Version, "Ответ hello должен содержать версию протокола.");
    Require(response.OracleMode && response.DedicatedServer, "Клиент должен получить признаки изолированного oracle-сервера.");
    Require(response.WorldName == "TerrariaBotOracle", "Клиент должен получить имя одноразового мира.");
    Require(response.EngineMvid == "test-mvid", "Клиент должен получить MVID движковой сборки.");
}

await TestNamedPipeClientRoundTrip();
Console.WriteLine("Engine Oracle named-pipe client round-trip passed.");

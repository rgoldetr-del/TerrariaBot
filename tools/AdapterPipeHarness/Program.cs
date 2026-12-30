using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using TerrariaBot.ClientAdapter;

namespace TerrariaBot.Tools.AdapterPipeHarness;

/// <summary>
/// Minimal net9 test peer for the Named Pipes adapter protocol (prototype).
/// It only speaks framed JSON over the pipe; it never loads Terraria assemblies.
/// </summary>
internal static class Program
{
    private const byte FrameHello = 1;
    private const byte FrameTelemetry = 2;
    private const byte FrameCommand = 3;
    private const byte FrameEvent = 4;
    private const byte FrameAck = 5;
    private const byte FrameWorldSnapshot = 6;
    private const byte FrameWorldDelta = 7;

    private static readonly object OutLock = new();
    private static StreamWriter? _logWriter;
    private static long _commandId;
    private static readonly List<JsonDocument> Telemetry = new();
    private static readonly List<string> Events = new();
    private static readonly List<string> Statuses = new();
    private static readonly List<int> SelectedSlots = new();
    private static readonly List<string> AppliedKeys = new();
    private static readonly List<long> AckIds = new();
    private static int WorldSnapshotCount;
    private static int WorldDeltaCount;
    private static int WorldTileCount;
    private static string? _sessionId;

    private static async Task<int> Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "--selftest")
        {
            return RunProtocolSelfTest();
        }

        string? pipeName = null;
        string? logPath = null;
        string mode = "observe";
        int durationMs = 3000;

        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--pipe": pipeName = args[++i]; break;
                case "--log": logPath = args[++i]; break;
                case "--mode": mode = args[++i]; break;
                case "--duration-ms": durationMs = int.Parse(args[++i], CultureInfo.InvariantCulture); break;
            }
        }

        if (string.IsNullOrEmpty(pipeName))
        {
            Console.Error.WriteLine("Usage: AdapterPipeHarness --pipe <name> [--mode observe|walk|hold-and-drop] [--duration-ms N] [--log path]");
            return 2;
        }
        if (!string.IsNullOrEmpty(logPath))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(logPath))!);
            _logWriter = new StreamWriter(logPath, append: false, new UTF8Encoding(false)) { AutoFlush = true };
        }

        using var cts = new CancellationTokenSource();
        using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        Log("INFO", "connect pipe=" + pipeName + " mode=" + mode);
        try
        {
            await pipe.ConnectAsync(10000, cts.Token);
        }
        catch (Exception ex)
        {
            Log("ERROR", "connect_failed: " + ex.Message);
            Console.Error.WriteLine("connect failed: " + ex.Message);
            return 3;
        }
        Log("INFO", "connected pipe=" + pipeName);

        var readerTask = Task.Run(() => ReadLoopAsync(pipe, cts.Token));
        if (!await WaitForHelloAsync(TimeSpan.FromSeconds(5)))
        {
            Log("ERROR", "hello_timeout: adapter did not send a session handshake");
            cts.Cancel();
            try { pipe.Dispose(); } catch { }
            try { await readerTask.WaitAsync(TimeSpan.FromSeconds(1)); } catch { }
            return 4;
        }
        var sw = Stopwatch.StartNew();

        if (mode == "walk")
        {
            // Hold Right via periodic setInput commands, then release explicitly.
            int moveMs = Math.Min(2500, durationMs);
            while (sw.ElapsedMilliseconds < moveMs)
            {
                await SendCommandAsync(pipe, "setInput", 600, right: true);
                await Task.Delay(100);
            }
            await SendCommandAsync(pipe, "releaseAll", 0);
            await Task.Delay(700);
        }
        else if (mode == "ttl")
        {
            // One short-lived command; no renewal. It must expire on its own and release.
            await SendCommandAsync(pipe, "setInput", 300, right: true);
            await Task.Delay(1800);
        }
        else if (mode == "hotbar")
        {
            // One-tick Hotbar3 pulse, then wait for telemetry to show the selection change.
            await SendCommandAsync(pipe, "hotbar", 0, hotbar: 3);
            await Task.Delay(1000);
        }
        else if (mode == "blocked-walk")
        {
            // Keep Right active for the whole window; external UI opens in the middle (driven by the caller).
            int moveMs = Math.Max(1000, durationMs);
            while (sw.ElapsedMilliseconds < moveMs)
            {
                await SendCommandAsync(pipe, "setInput", 600, right: true);
                await Task.Delay(100);
            }
            await SendCommandAsync(pipe, "releaseAll", 0);
            await Task.Delay(500);
        }
        else if (mode == "hold-and-drop")
        {
            // Send a long-lived Right command and then drop the pipe without releasing.
            await SendCommandAsync(pipe, "setInput", 20000, right: true);
            await Task.Delay(900);
            Log("INFO", "dropping_pipe_without_release");
            cts.Cancel();
            try { pipe.Dispose(); } catch { }
            await Task.Delay(100);
            PrintSummary();
            return 0;
        }
        else
        {
            await Task.Delay(durationMs);
        }

        cts.Cancel();
        try { pipe.Dispose(); } catch { }
        try { await readerTask.WaitAsync(TimeSpan.FromSeconds(1)); } catch { }
        PrintSummary();
        return 0;
    }

    private static async Task ReadLoopAsync(Stream pipe, CancellationToken token)
    {
        var header = new byte[4];
        try
        {
            while (!token.IsCancellationRequested)
            {
                if (!await ReadExactAsync(pipe, header, token)) break;
                int len = header[0] | (header[1] << 8) | (header[2] << 16) | (header[3] << 24);
                if (len < 1 || len > 1024 * 1024) { Log("ERROR", "bad_frame_length " + len); break; }
                var body = new byte[len];
                if (!await ReadExactAsync(pipe, body, token)) break;
                byte kind = body[0];
                var payload = new byte[len - 1];
                if (len > 1) Buffer.BlockCopy(body, 1, payload, 0, len - 1);
                string json = Encoding.UTF8.GetString(payload);
                HandleFrame(kind, json);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Log("INFO", "read_loop_ended: " + ex.GetType().Name + ": " + ex.Message);
        }
    }

    private static void HandleFrame(byte kind, string json)
    {
        string kindName = kind switch
        {
            FrameHello => "hello",
            FrameTelemetry => "telemetry",
            FrameEvent => "event",
            FrameAck => "ack",
            FrameWorldSnapshot => "world_snapshot",
            FrameWorldDelta => "world_delta",
            _ => "unknown_" + kind
        };
        Log(kindName, json);
        try
        {
            using var doc = JsonDocument.Parse(json);
            switch (kind)
            {
                case FrameHello:
                    Volatile.Write(ref _sessionId, doc.RootElement.TryGetProperty("sessionId", out var sid) ? sid.GetString() : null);
                    break;
                case FrameTelemetry:
                    Telemetry.Add(JsonDocument.Parse(json));
                    if (doc.RootElement.TryGetProperty("status", out var st))
                    {
                        string status = st.GetString() ?? "";
                        if (Statuses.Count == 0 || Statuses[^1] != status) Statuses.Add(status);
                    }
                    if (doc.RootElement.TryGetProperty("selectedSlot", out var ss))
                    {
                        int slot = ss.GetInt32();
                        if (SelectedSlots.Count == 0 || SelectedSlots[^1] != slot) SelectedSlots.Add(slot);
                    }
                    if (doc.RootElement.TryGetProperty("appliedKeys", out var ak))
                    {
                        string applied = ak.GetString() ?? "";
                        if (AppliedKeys.Count == 0 || AppliedKeys[^1] != applied) AppliedKeys.Add(applied);
                    }
                    break;
                case FrameEvent:
                    string type = doc.RootElement.TryGetProperty("type", out var t) ? t.GetString() ?? "" : "";
                    string detail = doc.RootElement.TryGetProperty("detail", out var d) ? d.GetString() ?? "" : "";
                    Events.Add(type + ":" + detail);
                    break;
                case FrameAck:
                    if (doc.RootElement.TryGetProperty("id", out var id)) AckIds.Add(id.GetInt64());
                    break;
                case FrameWorldSnapshot:
                    WorldSnapshotCount++;
                    if (doc.RootElement.TryGetProperty("tiles", out var tiles) && tiles.ValueKind == JsonValueKind.Array)
                        WorldTileCount += tiles.GetArrayLength();
                    break;
                case FrameWorldDelta:
                    WorldDeltaCount++;
                    break;
            }
        }
        catch (Exception ex)
        {
            Log("ERROR", "parse_failed: " + ex.Message);
        }
    }

    private static async Task<bool> WaitForHelloAsync(TimeSpan timeout)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < timeout)
        {
            if (!string.IsNullOrEmpty(Volatile.Read(ref _sessionId))) return true;
            await Task.Delay(10);
        }
        return false;
    }

    private static int RunProtocolSelfTest()
    {
        try
        {
            var original = new CommandDto
            {
                ProtocolVersion = Protocol.Version,
                SessionId = "self-test-session",
                Id = 17,
                Type = "setInput",
                TtlMs = 250,
                Keys = new InputKeysDto { Right = true },
                AimTileX = null,
                AimTileY = null
            };

            byte[] bytes = FrameCodec.Build(Protocol.FrameCommand, JsonCodec.Serialize(original));
            Frame frame = FrameCodec.Read(new MemoryStream(bytes));
            if (frame == null || frame.Kind != Protocol.FrameCommand)
                throw new InvalidOperationException("Frame kind did not round-trip.");

            CommandDto decoded = JsonCodec.Deserialize<CommandDto>(frame.Payload);
            if (decoded == null || decoded.ProtocolVersion != Protocol.Version ||
                decoded.SessionId != original.SessionId || decoded.Id != original.Id ||
                decoded.AimTileX.HasValue || decoded.AimTileY.HasValue ||
                decoded.Keys == null || !decoded.Keys.Right)
                throw new InvalidOperationException("Command DTO / nullable aim did not round-trip.");

            original.AimTileX = 123;
            original.AimTileY = 456;
            decoded = JsonCodec.Deserialize<CommandDto>(JsonCodec.Serialize(original));
            if (decoded == null || decoded.AimTileX != 123 || decoded.AimTileY != 456)
                throw new InvalidOperationException("Explicit aim coordinates did not round-trip.");

            var telemetry = new TelemetryDto
            {
                ProtocolVersion = Protocol.Version,
                SessionId = "telemetry-self-test",
                Seq = 9,
                Tick = 120,
                TimeUtc = DateTime.UtcNow.ToString("O"),
                Status = "ready",
                InWorld = true,
                PlayerName = "movement-test",
                X = 100f,
                Y = 200f,
                Vx = 2.56f,
                Vy = -4.61f,
                ControlLeft = true,
                ControlRight = false,
                ControlJump = true,
                InputMode = 3,
                CursorIsBusy = false,
                TriggerLeft = true,
                TriggerRight = false,
                TriggerJump = true,
                Gravity = 0.4f,
                RunAcceleration = 0.08f,
                RunSlowdown = 0.2f,
                MaxRunSpeed = 3.5f,
                AccRunSpeed = 3.5f,
                JumpSpeed = 5.01f,
                JumpHeight = 15,
                JumpCounter = 8,
                ReleaseJump = false,
                OnWrongGround = false,
                Sliding = false,
                Wet = true,
                HoneyWet = false,
                LavaWet = false,
                GravDir = -1f
            };
            TelemetryDto decodedTelemetry = JsonCodec.Deserialize<TelemetryDto>(
                JsonCodec.Serialize(telemetry));
            if (decodedTelemetry == null ||
                decodedTelemetry.InputMode != 3 || decodedTelemetry.CursorIsBusy ||
                !decodedTelemetry.TriggerLeft || decodedTelemetry.TriggerRight ||
                !decodedTelemetry.TriggerJump ||
                !decodedTelemetry.ControlLeft || decodedTelemetry.ControlRight ||
                !decodedTelemetry.ControlJump ||
                Math.Abs(decodedTelemetry.Gravity - 0.4f) > 0.0001f ||
                Math.Abs(decodedTelemetry.RunAcceleration - 0.08f) > 0.0001f ||
                Math.Abs(decodedTelemetry.RunSlowdown - 0.2f) > 0.0001f ||
                Math.Abs(decodedTelemetry.MaxRunSpeed - 3.5f) > 0.0001f ||
                Math.Abs(decodedTelemetry.AccRunSpeed - 3.5f) > 0.0001f ||
                Math.Abs(decodedTelemetry.JumpSpeed - 5.01f) > 0.0001f ||
                decodedTelemetry.JumpHeight != 15 ||
                decodedTelemetry.JumpCounter != 8 ||
                decodedTelemetry.ReleaseJump || decodedTelemetry.OnWrongGround ||
                decodedTelemetry.Sliding || !decodedTelemetry.Wet ||
                decodedTelemetry.HoneyWet || decodedTelemetry.LavaWet ||
                decodedTelemetry.GravDir != -1f)
                throw new InvalidOperationException("Input and movement telemetry did not round-trip.");

            var adapterConfig = new AdapterConfig
            {
                SessionId = "config-self-test",
                PipeName = "TerrariaBot.Adapter.ConfigTest",
                AccountPassword = "TEST-ONLY-ACCOUNT-SECRET"
            };
            AdapterConfig decodedConfig = JsonCodec.Deserialize<AdapterConfig>(
                JsonCodec.Serialize(adapterConfig));
            if (decodedConfig == null ||
                decodedConfig.SessionId != adapterConfig.SessionId ||
                decodedConfig.PipeName != adapterConfig.PipeName ||
                decodedConfig.AccountPassword != adapterConfig.AccountPassword)
                throw new InvalidOperationException("Adapter config / account password did not round-trip.");

            var world = new WorldSnapshotDto
            {
                ProtocolVersion = Protocol.Version,
                SessionId = "self-test-session",
                Seq = 1,
                Tick = 60,
                TimeUtc = DateTime.UtcNow.ToString("O"),
                CenterTileX = 100,
                CenterTileY = 200,
                TileRadiusX = 32,
                TileRadiusY = 20,
                TileDataAvailable = true,
                Npcs = new List<WorldObjectDto>
                {
                    new WorldObjectDto { ObjectId = "npc:4", Category = "npc", TypeId = 3, X = 1600, Y = 3200, Life = 45, Ai0 = 2.5f, LocalAi1 = 12f, RealLife = -1, NetId = 3, SpriteDirection = -1 }
                },
                Items = new List<WorldObjectDto>(),
                Projectiles = new List<WorldObjectDto>(),
                Inventory = new List<PlayerItemDto>
                {
                    new PlayerItemDto { Slot = 0, Type = 3507, Stack = 12, Prefix = 0, Favorited = true }
                },
                Armor = new List<PlayerItemDto>(),
                Dyes = new List<PlayerItemDto>(),
                MiscEquipment = new List<PlayerItemDto>(),
                MiscDyes = new List<PlayerItemDto>(),
                GravDir = -1f,
                Direction = -1,
                Wet = true,
                HoneyWet = false,
                LavaWet = false,
                Breath = 180,
                MaxBreath = 200,
                Buffs = new List<PlayerBuffDto>
                {
                    new PlayerBuffDto { Type = 1, Time = 600 }
                },
                Tiles = new List<WorldTileDto>
                {
                    new WorldTileDto { X = 100, Y = 200, HasTile = true, TileType = 1 }
                }
            };
            byte[] worldBytes = JsonCodec.Serialize(world);
            var worldDecoded = JsonCodec.Deserialize<WorldSnapshotDto>(worldBytes);
            if (worldDecoded == null || worldDecoded.Npcs.Count != 1 ||
                worldDecoded.Npcs[0].TypeId != 3 || worldDecoded.Npcs[0].Ai0 != 2.5f ||
                worldDecoded.Npcs[0].LocalAi1 != 12f || worldDecoded.Npcs[0].NetId != 3 ||
                worldDecoded.Npcs[0].SpriteDirection != -1 || worldDecoded.Tiles.Count != 1 ||
                worldDecoded.Tiles[0].TileType != 1 || worldDecoded.Inventory.Count != 1 ||
                worldDecoded.Inventory[0].Type != 3507 || worldDecoded.Inventory[0].Stack != 12 ||
                worldDecoded.Buffs.Count != 1 || worldDecoded.Buffs[0].Type != 1 ||
                worldDecoded.Buffs[0].Time != 600 || worldDecoded.GravDir != -1f ||
                !worldDecoded.Wet || worldDecoded.Breath != 180)
                throw new InvalidOperationException("World snapshot DTO did not round-trip.");

            var statusDelta = new WorldDeltaDto
            {
                ProtocolVersion = Protocol.Version,
                SessionId = "self-test-session",
                Seq = 2,
                Tick = 61,
                TimeUtc = DateTime.UtcNow.ToString("O"),
                EventType = "PlayerStatusChanged",
                GravDir = -1f,
                Direction = -1,
                Wet = true,
                Breath = 180,
                MaxBreath = 200,
                Buffs = world.Buffs
            };
            WorldDeltaDto statusDecoded = JsonCodec.Deserialize<WorldDeltaDto>(
                JsonCodec.Serialize(statusDelta));
            if (statusDecoded == null || statusDecoded.EventType != "PlayerStatusChanged" ||
                statusDecoded.Buffs == null || statusDecoded.Buffs.Count != 1 ||
                statusDecoded.Buffs[0].Time != 600 || statusDecoded.GravDir != -1f)
                throw new InvalidOperationException("Player status delta did not round-trip.");

            Console.WriteLine("Adapter protocol selftest passed (commands, config, telemetry input/movement state, nullable aim, world snapshot, player status, entity AI).");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Adapter protocol selftest failed: " + ex);
            return 1;
        }
    }

    private static async Task<bool> ReadExactAsync(Stream stream, byte[] buffer, CancellationToken token)
    {
        int offset = 0;
        while (offset < buffer.Length)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset), token);
            if (read <= 0) return false;
            offset += read;
        }
        return true;
    }

    private static async Task SendCommandAsync(Stream pipe, string type, int ttlMs, bool left = false, bool right = false, bool jump = false,
        bool useItem = false, bool useTile = false, int hotbar = 0, int aimTileX = -1, int aimTileY = -1)
    {
        long id = Interlocked.Increment(ref _commandId);
        string sessionId = Volatile.Read(ref _sessionId)
            ?? throw new InvalidOperationException("Cannot send a command before receiving Hello.");
        var command = new
        {
            protocolVersion = Protocol.Version,
            sessionId,
            id,
            type,
            ttlMs,
            keys = new { left, right, up = false, down = false, jump, useItem, useTile },
            hotbar,
            aimTileX = aimTileX >= 0 ? (int?)aimTileX : null,
            aimTileY = aimTileY >= 0 ? (int?)aimTileY : null
        };
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(command);
        byte[] frame = FrameCodec.Build(Protocol.FrameCommand, payload);
        await pipe.WriteAsync(frame, 0, frame.Length);
        Log("INFO", "sent id=" + id + " " + Encoding.UTF8.GetString(payload));
    }

    private static void Log(string kind, string text)
    {
        string line = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture) +
                      " " + kind + " " + text;
        if (_logWriter != null)
        {
            lock (OutLock)
            {
                _logWriter.WriteLine(line);
            }
        }
    }

    private static void PrintSummary()
    {
        try
        {
            int count = Telemetry.Count;
            string first = "none", last = "none";
            bool anyControlRight = false;
            double firstX = 0, lastX = 0, maxX = double.MinValue, minX = double.MaxValue;
            bool haveX = false;
            for (int i = 0; i < Telemetry.Count; i++)
            {
                var e = Telemetry[i].RootElement;
                string status = e.TryGetProperty("status", out var st) ? st.GetString() ?? "" : "";
                if (i == 0) first = status;
                if (i == Telemetry.Count - 1) last = status;
                if (e.TryGetProperty("controlRight", out var cr) && cr.GetBoolean()) anyControlRight = true;
                if (e.TryGetProperty("x", out var xEl))
                {
                    double x = xEl.GetDouble();
                    if (!haveX) { firstX = x; haveX = true; }
                    lastX = x;
                    maxX = Math.Max(maxX, x);
                    minX = Math.Min(minX, x);
                }
            }
            string summary = string.Format(CultureInfo.InvariantCulture,
                "{{\"modeSummary\":true,\"sessionId\":\"{0}\",\"telemetryFrames\":{1},\"firstStatus\":\"{2}\",\"lastStatus\":\"{3}\",\"statuses\":[\"{4}\"],\"anyControlRight\":{5},\"events\":{6},\"acks\":{7},\"firstX\":{8:0.00},\"lastX\":{9:0.00},\"minX\":{10:0.00},\"maxX\":{11:0.00},\"deltaX\":{12:0.00},\"selectedSlots\":[{13}],\"appliedKeys\":[\"{14}\"]}}",
                _sessionId ?? "", count, first, last, string.Join("\",\"", Statuses), anyControlRight ? "true" : "false",
                Events.Count, AckIds.Count,
                haveX ? firstX : 0, haveX ? lastX : 0, haveX ? minX : 0, haveX ? maxX : 0, haveX ? lastX - firstX : 0,
                string.Join(",", SelectedSlots), string.Join("\",\"", AppliedKeys));
            Log("SUMMARY", summary);
            Console.WriteLine(summary);
            Console.WriteLine($"worldSnapshots={WorldSnapshotCount} worldDeltas={WorldDeltaCount} baselineTiles={WorldTileCount}");
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("summary failed: " + ex);
        }
        finally
        {
            foreach (var d in Telemetry) d.Dispose();
            _logWriter?.Dispose();
        }
    }
}


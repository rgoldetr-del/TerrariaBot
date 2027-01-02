using System;
using System.Collections.Concurrent;
using System.IO;
using System.IO.Pipes;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Terraria;
using TerrariaBot.ClientRuntime;
using TerrariaBot.EngineOracle;

namespace FakePlayer;

/// <summary>
/// Pipe-host отдельного headless-процесса. Все обращения к игровому состоянию
/// выполняются только из GameUpdate; поток канала лишь помещает запросы в очередь.
/// </summary>
internal static class EngineOracleHost
{
    private sealed record PendingRequest(OraclePipeConnection Connection, EngineOracleFrame Frame);

    private sealed class ActiveRollout
    {
        internal required PendingRequest Request { get; init; }
        internal required EngineOracleRolloutRequest Options { get; init; }
        internal required EngineOracleInputSpanDto[] Inputs { get; init; }
        internal required Player Player { get; init; }
        internal required Player? OriginalPlayer { get; init; }
        internal required int PlayerSlot { get; init; }
        internal required Terraria.Utilities.UnifiedRandom Random { get; init; }
        internal required List<EngineOracleFrameSampleDto> Frames { get; init; }
        internal int Tick;
        internal int InputIndex;
        internal int InputTicksRemaining;
        internal bool LastGrounded;
        internal bool LastLavaWet;
    }

    private static readonly ConcurrentQueue<PendingRequest> Pending = new();
    private static CancellationTokenSource? _stop;
    private static Task? _acceptTask;
    private static OraclePipeConnection? _connection;
    private static string _pipeName = string.Empty;
    private static string _worldName = string.Empty;
    private static string _state = "configured";
    private static bool _started;
    private static bool _failed;
    private static bool _originalAutoSave;
    private static long _completedRollouts;
    private static long _completedEngineTicks;
    private static EngineOracleArenaDto? _arena;
    private static List<MobilityTestRunner.TileBackup>? _arenaBackups;
    private static EngineOraclePlayerStateDto? _playerState;
    private static ActiveRollout? _activeRollout;

    internal static void Configure(string pipeName, string worldName)
    {
        if (_started)
            throw new InvalidOperationException("Engine Oracle уже запущен.");
        _pipeName = pipeName;
        _worldName = worldName;
        _state = "configured";
        _failed = false;
        _completedRollouts = 0;
        _completedEngineTicks = 0;
    }

    internal static void Update()
    {
        if (!_started && !_failed)
            TryStart();
        if (!_started)
            return;

        if (_activeRollout != null)
        {
            StepActiveRollout();
            return;
        }

        for (int processed = 0; processed < 4 && Pending.TryDequeue(out PendingRequest? pending); processed++)
        {
            if (string.Equals(pending.Frame.Operation, EngineOracleProtocol.Rollout, StringComparison.Ordinal))
            {
                try { BeginRollout(pending); }
                catch (Exception ex) { SendFailure(pending, ex); }
                return;
            }
            ProcessSimpleRequest(pending);
        }
    }

    private static void TryStart()
    {
        if (Main.netMode != 2)
        {
            Refuse("OracleMode разрешён только в dedicated server (netMode=2).");
            return;
        }
        if (!string.Equals(Main.worldName, _worldName, StringComparison.Ordinal))
        {
            Refuse($"OracleMode отказан: загружен мир '{Main.worldName}', ожидался точный мир '{_worldName}'.");
            return;
        }
        for (int i = 0; i < Main.player.Length; i++)
        {
            if (Main.player[i]?.active == true)
            {
                Refuse($"OracleMode отказан: слот игрока {i} активен; oracle-процесс должен быть пустым.");
                return;
            }
        }

        _originalAutoSave = Main.autoSave;
        Main.autoSave = false;
        _stop = new CancellationTokenSource();
        CancellationToken token = _stop.Token;
        _acceptTask = Task.Run(() => AcceptLoopAsync(token));
        _started = true;
        _state = "ready";
        Plugin.Log($"[engine-oracle] isolated host ready world='{Main.worldName}' pipe='{_pipeName}' autoSave=disabled");
    }

    private static void Refuse(string reason)
    {
        _failed = true;
        _state = "refused";
        Plugin.LogError($"[engine-oracle] {reason}");
    }

    private static async Task AcceptLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            OraclePipeConnection? connection = null;
            try
            {
                var stream = new NamedPipeServerStream(
                    _pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                await stream.WaitForConnectionAsync(token).ConfigureAwait(false);
                connection = new OraclePipeConnection(stream);
                Volatile.Write(ref _connection, connection);
                await connection.ReadLoopAsync(
                    frame => Pending.Enqueue(new PendingRequest(connection, frame)), token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                Plugin.LogError("[engine-oracle] pipe connection failed", ex);
                try { await Task.Delay(250, token).ConfigureAwait(false); }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
            }
            finally
            {
                if (connection != null)
                {
                    if (ReferenceEquals(Volatile.Read(ref _connection), connection))
                        Volatile.Write(ref _connection, null);
                    connection.Dispose();
                }
            }
        }
    }

    private static void ProcessSimpleRequest(PendingRequest pending)
    {
        EngineOracleFrame request = pending.Frame;
        EngineOracleFrame response;
        try
        {
            response = request.Operation switch
            {
                EngineOracleProtocol.Hello => HandleHello(request),
                EngineOracleProtocol.Ping => EngineOracleFrame.Response(
                    request.RequestId, request.Operation, new { Pong = true, State = _state }),
                EngineOracleProtocol.Status => EngineOracleFrame.Response(
                    request.RequestId, request.Operation, BuildStatus()),
                EngineOracleProtocol.LoadArena => HandleLoadArena(request),
                EngineOracleProtocol.SetState => HandleSetState(request),
                EngineOracleProtocol.Benchmark => HandleBenchmark(request),
                EngineOracleProtocol.Shutdown => EngineOracleFrame.Response(
                    request.RequestId, request.Operation, new { Accepted = false, State = _state },
                    success: false,
                    error: "Удалённое завершение oracle-процесса запрещено; остановите выделенный сервер отдельно."),
                _ => EngineOracleFrame.Response(
                    request.RequestId, request.Operation, new { }, success: false,
                    error: $"Неизвестная операция Engine Oracle: '{request.Operation}'.")
            };
        }
        catch (Exception ex)
        {
            response = EngineOracleFrame.Response(
                request.RequestId, request.Operation, new { }, success: false,
                error: ex.GetType().Name + ": " + ex.Message);
        }
        _ = SendResponseAsync(pending.Connection, response);
    }

    private static EngineOracleFrame HandleHello(EngineOracleFrame request)
    {
        EngineOracleHelloRequest hello = request.ReadPayload<EngineOracleHelloRequest>()
            ?? throw new InvalidDataException("Запрос hello не содержит payload.");
        if (hello.RequiredProtocolVersion != EngineOracleProtocol.Version)
            throw new InvalidDataException(
                $"Клиент требует protocolVersion={hello.RequiredProtocolVersion}; сервер поддерживает {EngineOracleProtocol.Version}.");

        var assembly = typeof(Player).Assembly;
        return EngineOracleFrame.Response(request.RequestId, request.Operation, new EngineOracleHelloResponse
        {
            ProtocolVersion = EngineOracleProtocol.Version,
            OracleMode = true,
            DedicatedServer = Main.netMode == 2,
            WorldName = Main.worldName,
            EngineAssembly = assembly.GetName().Name ?? string.Empty,
            EngineVersion = assembly.GetName().Version?.ToString() ?? string.Empty,
            EngineMvid = assembly.ManifestModule.ModuleVersionId.ToString("D")
        });
    }

    private static EngineOracleFrame HandleLoadArena(EngineOracleFrame request)
    {
        if (_activeRollout != null)
            throw new InvalidOperationException("Нельзя менять арену во время rollout.");
        EngineOracleArenaDto arena = request.ReadPayload<EngineOracleArenaDto>()
            ?? throw new InvalidDataException("Запрос loadArena не содержит payload.");
        if (_arenaBackups != null)
        {
            EngineSandbox.RestoreTiles(_arenaBackups);
            _arenaBackups = null;
            _arena = null;
            _playerState = null;
        }

        _arenaBackups = EngineSandbox.LoadArenaSnapshot(arena);
        _arena = arena;
        _state = "arena-loaded";
        return EngineOracleFrame.Response(request.RequestId, request.Operation, new EngineOracleLoadArenaResponse
        {
            Loaded = true,
            WorldFingerprint = arena.WorldFingerprint,
            CellCount = arena.Tiles.Length,
            MinX = arena.MinX,
            MinY = arena.MinY,
            Width = arena.Width,
            Height = arena.Height
        });
    }

    private static EngineOracleFrame HandleSetState(EngineOracleFrame request)
    {
        if (_arena == null)
            throw new InvalidOperationException("Сначала загрузите NavigationMap через loadArena.");
        if (_activeRollout != null)
            throw new InvalidOperationException("Нельзя заменить PlayerState во время rollout.");
        EngineOraclePlayerStateDto state = request.ReadPayload<EngineOraclePlayerStateDto>()
            ?? throw new InvalidDataException("Запрос setState не содержит payload.");
        ValidatePlayerState(state, _arena);
        _playerState = state;
        _state = "state-loaded";
        return EngineOracleFrame.Response(request.RequestId, request.Operation, new EngineOracleSetStateResponse
        {
            Accepted = true,
            Width = state.Width,
            Height = state.Height,
            X = state.X,
            Y = state.Y
        });
    }

    private static void ValidatePlayerState(EngineOraclePlayerStateDto state, EngineOracleArenaDto arena)
    {
        if (!float.IsFinite(state.X) || !float.IsFinite(state.Y) ||
            !float.IsFinite(state.VelocityX) || !float.IsFinite(state.VelocityY) ||
            !float.IsFinite(state.GravDir) || state.GravDir == 0f)
            throw new InvalidDataException("PlayerState содержит нечисловую позицию/скорость или недопустимый gravDir.");
        if (state.Width <= 0 || state.Height <= 0 || state.Width > 512 || state.Height > 512)
            throw new InvalidDataException("PlayerState содержит недопустимые размеры хитбокса.");
        if (state.Direction is not (-1 or 1))
            throw new InvalidDataException("PlayerState.direction должен быть -1 или 1.");
        if (state.MaxLife <= 0 || state.Life < 0 || state.Life > state.MaxLife ||
            state.MaxMana < 0 || state.Mana < 0 || state.Mana > state.MaxMana)
            throw new InvalidDataException("PlayerState содержит недопустимые параметры здоровья или маны.");

        float left = arena.MinX * 16f;
        float top = arena.MinY * 16f;
        float right = (arena.MinX + arena.Width) * 16f;
        float bottom = (arena.MinY + arena.Height) * 16f;
        if (state.X < left || state.Y < top ||
            state.X + state.Width > right || state.Y + state.Height > bottom)
            throw new InvalidDataException("Хитбокс игрока не помещается внутри загруженного снимка NavigationMap.");

        if (state.HasMobilityProfile &&
            (!float.IsFinite(state.Gravity) || !float.IsFinite(state.RunAcceleration) ||
             !float.IsFinite(state.RunSlowdown) || !float.IsFinite(state.MaxRunSpeed) ||
             !float.IsFinite(state.AccRunSpeed) || !float.IsFinite(state.JumpSpeed)))
            throw new InvalidDataException("PlayerState mobility profile содержит нечисловые параметры.");
    }

    private static EngineOracleFrame HandleBenchmark(EngineOracleFrame request)
    {
        if (_activeRollout != null)
            throw new InvalidOperationException("Нельзя запускать benchmark во время rollout.");
        if (_arena == null || _arenaBackups == null || _playerState == null)
            throw new InvalidOperationException("Для benchmark сначала загрузите арену и PlayerState.");

        EngineOracleBenchmarkRequest options = request.ReadPayload<EngineOracleBenchmarkRequest>()
            ?? throw new InvalidDataException("Запрос benchmark не содержит payload.");
        if (options.UpdateCalls < 10000 || options.UpdateCalls > 1000000)
            throw new InvalidDataException("UpdateCalls должен находиться в диапазоне 10000..1000000.");
        if (options.BatchSize < 10 || options.BatchSize > 1000)
            throw new InvalidDataException("BatchSize должен находиться в диапазоне 10..1000.");
        if (options.WarmupCalls < 0 || options.WarmupCalls > 100000)
            throw new InvalidDataException("WarmupCalls должен находиться в диапазоне 0..100000.");

        int slot = -1;
        for (int i = Main.player.Length - 1; i >= 0; i--)
        {
            if (i != Main.myPlayer && Main.player[i]?.active != true)
            {
                slot = i;
                break;
            }
        }
        if (slot < 0)
            throw new InvalidOperationException("В oracle-процессе нет свободного слота Player.");

        Player? originalPlayer = Main.player[slot];
        Player player = EngineSandbox.CreateBarePlayer(slot);
        EngineSandbox.ApplyPlayerState(player, _playerState);
        player.active = true;
        player.controlLeft = false;
        player.controlRight = false;
        player.controlUp = false;
        player.controlDown = false;
        player.controlJump = false;
        Main.player[slot] = player;

        Terraria.Utilities.UnifiedRandom serverRandom = Main.rand;
        var samples = new System.Collections.Generic.List<double>(
            (options.UpdateCalls + options.BatchSize - 1) / options.BatchSize);
        long measuredTimestampTicks = 0;
        int measuredCalls = 0;
        try
        {
            Main.rand = new Terraria.Utilities.UnifiedRandom(options.Seed);
            for (int i = 0; i < options.WarmupCalls; i++)
                player.Update(slot);

            EngineSandbox.ClearTransientEntities();
            int remaining = options.UpdateCalls;
            while (remaining > 0)
            {
                string? activeEntity = EngineSandbox.FindActiveEntityInArena(
                    new Microsoft.Xna.Framework.Rectangle(
                        _arena.MinX * 16,
                        _arena.MinY * 16,
                        _arena.Width * 16,
                        _arena.Height * 16));
                if (activeEntity != null)
                    throw new InvalidOperationException("Во время benchmark в арене появилась сущность: " + activeEntity);

                int batchCount = Math.Min(options.BatchSize, remaining);
                long started = Stopwatch.GetTimestamp();
                for (int i = 0; i < batchCount; i++)
                    player.Update(slot);
                long elapsed = Stopwatch.GetTimestamp() - started;
                measuredTimestampTicks += elapsed;
                measuredCalls += batchCount;
                samples.Add(elapsed * 1000000d / Stopwatch.Frequency / batchCount);
                remaining -= batchCount;
                EngineSandbox.ClearTransientEntities();
            }
        }
        finally
        {
            Main.rand = serverRandom;
            player.active = false;
            Main.player[slot] = originalPlayer;
        }

        samples.Sort();
        int middle = samples.Count / 2;
        double median = samples.Count % 2 == 0
            ? (samples[middle - 1] + samples[middle]) * 0.5d
            : samples[middle];
        double totalMilliseconds = measuredTimestampTicks * 1000d / Stopwatch.Frequency;
        var payload = new EngineOracleBenchmarkResponse
        {
            Completed = true,
            UpdateCalls = measuredCalls,
            WarmupCalls = options.WarmupCalls,
            BatchCount = samples.Count,
            MedianMicrosecondsPerUpdate = median,
            MinimumMicrosecondsPerUpdate = samples[0],
            MaximumMicrosecondsPerUpdate = samples[^1],
            TotalMeasuredMilliseconds = totalMilliseconds,
            EngineVersion = typeof(Player).Assembly.GetName().Version?.ToString() ?? string.Empty
        };
        Plugin.Log(
            $"[engine-oracle] benchmark calls={measuredCalls} warmup={options.WarmupCalls} " +
            $"median={median:0.000}us/update min={samples[0]:0.000}us max={samples[^1]:0.000}us " +
            $"elapsed={totalMilliseconds:0.0}ms");
        return EngineOracleFrame.Response(request.RequestId, request.Operation, payload);
    }

    private static void BeginRollout(PendingRequest pending)
    {
        if (_activeRollout != null)
            throw new InvalidOperationException("Другой rollout уже выполняется.");
        if (_arena == null || _arenaBackups == null)
            throw new InvalidOperationException("Сначала загрузите арену через loadArena.");
        if (_playerState == null)
            throw new InvalidOperationException("Сначала задайте стартовое состояние через setState.");

        EngineOracleRolloutRequest options = pending.Frame.ReadPayload<EngineOracleRolloutRequest>()
            ?? throw new InvalidDataException("Запрос rollout не содержит payload.");
        if (options.MaxTicks < 1 || options.MaxTicks > 10000)
            throw new InvalidDataException("maxTicks должен находиться в диапазоне 1..10000.");

        EngineOracleInputSpanDto[] inputs = options.Inputs ?? Array.Empty<EngineOracleInputSpanDto>();
        long totalInputTicks = 0;
        foreach (EngineOracleInputSpanDto span in inputs)
        {
            if (span == null || span.Ticks <= 0)
                throw new InvalidDataException("Каждый input-span должен содержать положительное число тиков.");
            totalInputTicks += span.Ticks;
        }
        if (totalInputTicks > options.MaxTicks)
            throw new InvalidDataException("Сумма input-span не должна превышать maxTicks.");

        int slot = -1;
        for (int i = Main.player.Length - 1; i >= 0; i--)
        {
            if (i != Main.myPlayer && Main.player[i]?.active != true)
            {
                slot = i;
                break;
            }
        }
        if (slot < 0)
            throw new InvalidOperationException("В oracle-процессе нет свободного слота Player.");

        Player? originalPlayer = Main.player[slot];
        Player player = EngineSandbox.CreateBarePlayer(slot);
        EngineSandbox.ApplyPlayerState(player, _playerState);
        Main.player[slot] = player;

        _activeRollout = new ActiveRollout
        {
            Request = pending,
            Options = options,
            Inputs = inputs,
            Player = player,
            OriginalPlayer = originalPlayer,
            PlayerSlot = slot,
            Random = new Terraria.Utilities.UnifiedRandom(options.Seed),
            Frames = new System.Collections.Generic.List<EngineOracleFrameSampleDto>(options.MaxTicks),
            InputTicksRemaining = inputs.Length > 0 ? inputs[0].Ticks : 0
        };
        _state = "rolling-out";
    }

    private static void StepActiveRollout()
    {
        ActiveRollout? rollout = _activeRollout;
        if (rollout == null)
            return;

        try
        {
            EngineOracleInputSpanDto? span = rollout.InputIndex < rollout.Inputs.Length
                ? rollout.Inputs[rollout.InputIndex]
                : null;
            var input = span == null
                ? new AdapterInput()
                : new AdapterInput(span.Left, span.Right, span.Up, span.Down, span.Jump);

            Terraria.Utilities.UnifiedRandom serverRandom = Main.rand;
            EngineStepResult step;
            bool lavaWet;
            try
            {
                Main.rand = rollout.Random;
                step = EngineSandbox.StepScenario(rollout.Player, rollout.PlayerSlot, input);
                rollout.Random = Main.rand;
                if (!EngineSandbox.TryReadPlayerBooleanField(rollout.Player, "lavaWet", out lavaWet))
                    throw new InvalidOperationException("Terraria.Player.lavaWet недоступен в движковой телеметрии.");
            }
            finally
            {
                Main.rand = serverRandom;
            }

            rollout.Tick++;
            rollout.LastGrounded = step.GroundedAfterUpdate;
            rollout.LastLavaWet = lavaWet;
            rollout.Frames.Add(new EngineOracleFrameSampleDto
            {
                Tick = rollout.Tick,
                X = rollout.Player.position.X,
                Y = rollout.Player.position.Y,
                VelocityX = rollout.Player.velocity.X,
                VelocityY = rollout.Player.velocity.Y,
                GroundedBefore = step.GroundedBeforeUpdate,
                GroundedAfter = step.GroundedAfterUpdate,
                LavaWet = lavaWet,
                Left = input.Left,
                Right = input.Right,
                Up = input.Up,
                Down = input.Down,
                Jump = input.Jump
            });
            EngineSandbox.ClearTransientEntities();
            AdvanceInputSpan(rollout);
            if (rollout.Tick >= rollout.Options.MaxTicks)
                CompleteRollout(rollout);
        }
        catch (Exception ex)
        {
            FailRollout(rollout, ex);
        }
    }

    private static void AdvanceInputSpan(ActiveRollout rollout)
    {
        if (rollout.InputIndex >= rollout.Inputs.Length)
            return;
        rollout.InputTicksRemaining--;
        if (rollout.InputTicksRemaining > 0)
            return;
        rollout.InputIndex++;
        if (rollout.InputIndex < rollout.Inputs.Length)
            rollout.InputTicksRemaining = rollout.Inputs[rollout.InputIndex].Ticks;
    }

    private static void CompleteRollout(ActiveRollout rollout)
    {
        RestoreRolloutPlayer(rollout);
        Interlocked.Increment(ref _completedRollouts);
        Interlocked.Add(ref _completedEngineTicks, rollout.Tick);
        _state = "state-loaded";
        var payload = new EngineOracleRolloutResponse
        {
            Completed = true,
            Outcome = rollout.LastLavaWet ? "lavaWet" : rollout.LastGrounded ? "grounded" : "airborne",
            Ticks = rollout.Tick,
            EndX = rollout.Player.position.X,
            EndY = rollout.Player.position.Y,
            EndVelocityX = rollout.Player.velocity.X,
            EndVelocityY = rollout.Player.velocity.Y,
            Grounded = rollout.LastGrounded,
            LavaWet = rollout.LastLavaWet,
            Frames = rollout.Frames.ToArray()
        };
        _activeRollout = null;
        _ = SendResponseAsync(
            rollout.Request.Connection,
            EngineOracleFrame.Response(rollout.Request.Frame.RequestId, rollout.Request.Frame.Operation, payload));
    }

    private static void FailRollout(ActiveRollout rollout, Exception exception)
    {
        RestoreRolloutPlayer(rollout);
        _activeRollout = null;
        _state = "state-loaded";
        Plugin.LogError("[engine-oracle] rollout failed", exception);
        SendFailure(rollout.Request, exception);
    }

    private static void RestoreRolloutPlayer(ActiveRollout rollout)
    {
        rollout.Player.active = false;
        Main.player[rollout.PlayerSlot] = rollout.OriginalPlayer;
    }

    private static void SendFailure(PendingRequest pending, Exception exception)
    {
        _ = SendResponseAsync(
            pending.Connection,
            EngineOracleFrame.Response(
                pending.Frame.RequestId, pending.Frame.Operation, new { },
                success: false, error: exception.GetType().Name + ": " + exception.Message));
    }

    private static EngineOracleStatusResponse BuildStatus()
    {
        var assembly = typeof(Player).Assembly;
        return new EngineOracleStatusResponse
        {
            State = _state,
            Connected = Volatile.Read(ref _connection)?.IsConnected == true,
            ArenaLoaded = _arena != null,
            PlayerStateLoaded = _playerState != null,
            RolloutActive = _activeRollout != null,
            WorldName = Main.worldName,
            EngineVersion = assembly.GetName().Version?.ToString() ?? string.Empty,
            CompletedRollouts = Interlocked.Read(ref _completedRollouts),
            CompletedEngineTicks = Interlocked.Read(ref _completedEngineTicks)
        };
    }

    private static async Task SendResponseAsync(OraclePipeConnection connection, EngineOracleFrame response)
    {
        try
        {
            await connection.SendAsync(response, _stop?.Token ?? CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Plugin.LogError("[engine-oracle] response send failed", ex);
        }
    }

    private static void StopAcceptLoop()
    {
        _stop?.Cancel();
        Volatile.Read(ref _connection)?.Dispose();
        try { _acceptTask?.Wait(TimeSpan.FromSeconds(2)); }
        catch (AggregateException) { }
        _acceptTask = null;
        _stop?.Dispose();
        _stop = null;
    }

    internal static void Stop()
    {
        if (_activeRollout != null)
        {
            RestoreRolloutPlayer(_activeRollout);
            _activeRollout = null;
        }
        if (_arenaBackups != null)
        {
            try { EngineSandbox.RestoreTiles(_arenaBackups); }
            catch (Exception ex) { Plugin.LogError("[engine-oracle] tile restore failed", ex); }
            _arenaBackups = null;
        }
        _arena = null;
        _playerState = null;
        if (_started)
        {
            StopAcceptLoop();
            Main.autoSave = _originalAutoSave;
        }
        _started = false;
        _state = "stopped";
        while (Pending.TryDequeue(out _)) { }
    }

    private sealed class OraclePipeConnection : IDisposable
    {
        private readonly NamedPipeServerStream _stream;
        private readonly SemaphoreSlim _writeGate = new(1, 1);
        private int _disposed;

        internal OraclePipeConnection(NamedPipeServerStream stream) => _stream = stream;
        internal bool IsConnected => Volatile.Read(ref _disposed) == 0 && _stream.IsConnected;

        internal async Task ReadLoopAsync(Action<EngineOracleFrame> onFrame, CancellationToken token)
        {
            while (!token.IsCancellationRequested && IsConnected)
            {
                EngineOracleFrame? frame = await EngineOracleFrameCodec.ReadAsync(_stream, token).ConfigureAwait(false);
                if (frame == null) break;
                onFrame(frame);
            }
        }

        internal async Task SendAsync(EngineOracleFrame frame, CancellationToken token)
        {
            await _writeGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (!IsConnected) throw new IOException("Клиент Engine Oracle отключился.");
                await EngineOracleFrameCodec.WriteAsync(_stream, frame, token).ConfigureAwait(false);
            }
            finally
            {
                _writeGate.Release();
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            _stream.Dispose();
            _writeGate.Dispose();
        }
    }
}

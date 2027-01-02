using System;
using System.Collections.Concurrent;
using System.IO;
using System.IO.Pipes;
using System.Threading;
using System.Threading.Tasks;
using Terraria;
using TerrariaApi.Server;
using TerrariaBot.EngineOracle;

namespace FakePlayer;

/// <summary>
/// Pipe-host отдельного headless-процесса. Все обращения к игровому состоянию
/// выполняются только из GameUpdate; поток канала лишь помещает запросы в очередь.
/// </summary>
internal static class EngineOracleHost
{
    private sealed record PendingRequest(OraclePipeConnection Connection, EngineOracleFrame Frame);

    private static readonly ConcurrentQueue<PendingRequest> Pending = new();
    private static readonly object Sync = new();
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

    internal static void Configure(string pipeName, string worldName)
    {
        lock (Sync)
        {
            if (_started)
                throw new InvalidOperationException("Engine Oracle уже запущен.");
            _pipeName = pipeName;
            _worldName = worldName;
            _state = "configured";
            _failed = false;
        }
    }

    internal static void Update()
    {
        if (!_started && !_failed)
            TryStart();

        if (!_started)
            return;

        for (int processed = 0; processed < 4 && Pending.TryDequeue(out PendingRequest? pending); processed++)
            Process(pending);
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
        _acceptTask = Task.Run(() => AcceptLoopAsync(_stop.Token));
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

    private static async Task AcceptLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            OraclePipeConnection? connection = null;
            try
            {
                var pipe = new NamedPipeServerStream(
                    _pipeName,
                    PipeDirection.InOut,
                    maxNumberOfServerInstances: 1,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous);
                await pipe.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);
                connection = new OraclePipeConnection(pipe);
                Volatile.Write(ref _connection, connection);
                await connection.ReadLoopAsync(
                    frame => Pending.Enqueue(new PendingRequest(connection, frame)),
                    cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                Plugin.LogError($"[engine-oracle] pipe connection failed", ex);
                await Task.Delay(250, cancellationToken).ConfigureAwait(false);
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

    private static void Process(PendingRequest pending)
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
                EngineOracleProtocol.LoadArena or EngineOracleProtocol.SetState or EngineOracleProtocol.Rollout =>
                    EngineOracleFrame.Response(
                        request.RequestId,
                        request.Operation,
                        new { Accepted = false, State = _state },
                        success: false,
                        error: $"Операция '{request.Operation}' пока не подключена к движковой песочнице."),
                EngineOracleProtocol.Shutdown => EngineOracleFrame.Response(
                    request.RequestId,
                    request.Operation,
                    new { Accepted = false, State = _state },
                    success: false,
                    error: "Удалённое завершение oracle-процесса запрещено; остановите выделенный сервер отдельно."),
                _ => EngineOracleFrame.Response(
                    request.RequestId,
                    request.Operation,
                    new { },
                    success: false,
                    error: $"Неизвестная операция Engine Oracle: '{request.Operation}'.")
            };
        }
        catch (Exception ex)
        {
            response = EngineOracleFrame.Response(
                request.RequestId,
                request.Operation,
                new { },
                success: false,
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
        return EngineOracleFrame.Response(
            request.RequestId,
            request.Operation,
            new EngineOracleHelloResponse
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

    private static EngineOracleStatusResponse BuildStatus()
    {
        var assembly = typeof(Player).Assembly;
        return new EngineOracleStatusResponse
        {
            State = _state,
            Connected = Volatile.Read(ref _connection)?.IsConnected == true,
            ArenaLoaded = false,
            PlayerStateLoaded = false,
            RolloutActive = false,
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

        internal async Task ReadLoopAsync(Action<EngineOracleFrame> onFrame, CancellationToken cancellationToken)
        {
            while (!cancellationToken.IsCancellationRequested && IsConnected)
            {
                EngineOracleFrame? frame = await EngineOracleFrameCodec.ReadAsync(_stream, cancellationToken)
                    .ConfigureAwait(false);
                if (frame == null)
                    break;
                onFrame(frame);
            }
        }

        internal async Task SendAsync(EngineOracleFrame frame, CancellationToken cancellationToken)
        {
            await _writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (!IsConnected)
                    throw new IOException("Клиент Engine Oracle отключился.");
                await EngineOracleFrameCodec.WriteAsync(_stream, frame, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _writeGate.Release();
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;
            _stream.Dispose();
            _writeGate.Dispose();
        }
    }
}

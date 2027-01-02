using System;
using System.IO;
using System.IO.Pipes;
using System.Threading;
using System.Threading.Tasks;

namespace TerrariaBot.EngineOracle;

/// <summary>Клиент отдельного локального процесса Engine Oracle.</summary>
public sealed class EngineOraclePipeClient : IAsyncDisposable
{
    private readonly NamedPipeClientStream _pipe;
    private readonly SemaphoreSlim _requestGate = new(1, 1);
    private long _nextRequestId;
    private int _disposed;

    private EngineOraclePipeClient(NamedPipeClientStream pipe) => _pipe = pipe;

    public bool IsConnected => Volatile.Read(ref _disposed) == 0 && _pipe.IsConnected;

    public static async Task<EngineOraclePipeClient> ConnectAsync(
        string pipeName,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pipeName);
        if (timeout <= TimeSpan.Zero || timeout.TotalMilliseconds > int.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(timeout));

        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(timeout);
        var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        try
        {
            await pipe.ConnectAsync(
                Math.Max(1, (int)timeout.TotalMilliseconds), timeoutSource.Token).ConfigureAwait(false);
            return new EngineOraclePipeClient(pipe);
        }
        catch
        {
            pipe.Dispose();
            throw;
        }
    }

    public Task<EngineOracleHelloResponse> HelloAsync(
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
        => RequestAsync<EngineOracleHelloRequest, EngineOracleHelloResponse>(
            EngineOracleProtocol.Hello,
            new EngineOracleHelloRequest(),
            timeout,
            cancellationToken);

    public Task<EngineOraclePingResponse> PingAsync(
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
        => RequestAsync<object, EngineOraclePingResponse>(
            EngineOracleProtocol.Ping,
            new { },
            timeout,
            cancellationToken);

    public Task<EngineOracleStatusResponse> StatusAsync(
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
        => RequestAsync<object, EngineOracleStatusResponse>(
            EngineOracleProtocol.Status,
            new { },
            timeout,
            cancellationToken);

    public Task<EngineOracleLoadArenaResponse> LoadArenaAsync(
        EngineOracleArenaDto arena,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
        => RequestAsync<EngineOracleArenaDto, EngineOracleLoadArenaResponse>(
            EngineOracleProtocol.LoadArena,
            arena,
            timeout,
            cancellationToken);

    public Task<EngineOracleSetStateResponse> SetStateAsync(
        EngineOraclePlayerStateDto state,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
        => RequestAsync<EngineOraclePlayerStateDto, EngineOracleSetStateResponse>(
            EngineOracleProtocol.SetState,
            state,
            timeout,
            cancellationToken);

    public Task<EngineOracleBenchmarkResponse> BenchmarkAsync(
        EngineOracleBenchmarkRequest benchmark,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
        => RequestAsync<EngineOracleBenchmarkRequest, EngineOracleBenchmarkResponse>(
            EngineOracleProtocol.Benchmark,
            benchmark,
            timeout,
            cancellationToken);

    public Task<EngineOracleRolloutResponse> RolloutAsync(
        EngineOracleRolloutRequest rollout,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
        => RequestAsync<EngineOracleRolloutRequest, EngineOracleRolloutResponse>(
            EngineOracleProtocol.Rollout,
            rollout,
            timeout,
            cancellationToken);

    public async Task<TResponse> RequestAsync<TRequest, TResponse>(
        string operation,
        TRequest request,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (string.IsNullOrWhiteSpace(operation))
            throw new ArgumentException("Операция Engine Oracle не задана.", nameof(operation));
        if (timeout <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(timeout));
        if (!IsConnected)
            throw new IOException("Канал Engine Oracle не подключён.");

        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(timeout);
        await _requestGate.WaitAsync(timeoutSource.Token).ConfigureAwait(false);
        try
        {
            long requestId = Interlocked.Increment(ref _nextRequestId);
            EngineOracleFrame requestFrame = EngineOracleFrame.Request(requestId, operation, request);
            await EngineOracleFrameCodec.WriteAsync(_pipe, requestFrame, timeoutSource.Token)
                .ConfigureAwait(false);

            EngineOracleFrame responseFrame = await EngineOracleFrameCodec.ReadAsync(_pipe, timeoutSource.Token)
                .ConfigureAwait(false)
                ?? throw new EndOfStreamException("Процесс Engine Oracle закрыл канал без ответа.");

            if (responseFrame.RequestId != requestId ||
                !string.Equals(responseFrame.Operation, operation, StringComparison.Ordinal))
            {
                throw new InvalidDataException(
                    $"Ответ Engine Oracle не совпадает с запросом: id={responseFrame.RequestId}, operation='{responseFrame.Operation}'.");
            }
            if (!responseFrame.Success)
                throw new InvalidOperationException(responseFrame.Error ?? "Engine Oracle отклонил запрос.");

            return responseFrame.ReadPayload<TResponse>()
                ?? throw new InvalidDataException($"Ответ Engine Oracle '{operation}' не содержит payload.");
        }
        finally
        {
            _requestGate.Release();
        }
    }

    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
            _pipe.Dispose();
        _requestGate.Dispose();
        return ValueTask.CompletedTask;
    }
}

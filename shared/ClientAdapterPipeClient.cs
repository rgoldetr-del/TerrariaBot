using System.Buffers.Binary;
using System.IO;
using System.IO.Pipes;
using System.Text.Json;

namespace TerrariaBot.ClientRuntime;

public static class AdapterPipeProtocol
{
    public const int Version = 2;
    public const byte Hello = 1;
    public const byte Telemetry = 2;
    public const byte Command = 3;
    public const byte Event = 4;
    public const byte Ack = 5;
    public const byte WorldSnapshot = 6;
    public const byte WorldDelta = 7;
    public const int MaxFrameLength = 1024 * 1024;
}

public readonly record struct AdapterInput(
    bool Left = false,
    bool Right = false,
    bool Up = false,
    bool Down = false,
    bool Jump = false,
    bool UseItem = false,
    bool UseTile = false);

public sealed record AdapterHello(
    int ProtocolVersion,
    string SessionId,
    string AdapterVersion,
    string GameVersion,
    int ProcessId,
    bool Is64BitProcess);

public sealed record AdapterPipeFrame(byte Kind, JsonElement Payload);

/// <summary>
/// Plugin-side peer for ClientAdapter's single-client Named Pipe server.
/// Callbacks run on the pipe reader thread; consumers must marshal game-state
/// changes back to the TShock game thread.
/// </summary>
public sealed class AdapterPipeClient : IAsyncDisposable
{
    private readonly NamedPipeClientStream _pipe;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly TaskCompletionSource<AdapterHello> _helloReady =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Task? _readerTask;
    private AdapterHello? _hello;
    private Exception? _failure;
    private long _nextCommandId;
    private int _closed;
    private int _disposed;

    private AdapterPipeClient(NamedPipeClientStream pipe)
    {
        _pipe = pipe;
    }

    public event Action<AdapterPipeFrame>? FrameReceived;

    public AdapterHello? Hello => Volatile.Read(ref _hello);
    public Exception? Failure => Volatile.Read(ref _failure);
    public bool IsConnected => Volatile.Read(ref _closed) == 0 && _pipe.IsConnected;
    public string? SessionId => Hello?.SessionId;
    public Task Completion => _readerTask ?? Task.CompletedTask;

    public static async Task<AdapterPipeClient> ConnectAsync(
        string pipeName,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pipeName);
        if (timeout <= TimeSpan.Zero || timeout.TotalMilliseconds > int.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(timeout));

        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(timeout);

        var pipe = new NamedPipeClientStream(
            ".",
            pipeName,
            PipeDirection.InOut,
            PipeOptions.Asynchronous);
        var client = new AdapterPipeClient(pipe);

        try
        {
            await pipe.ConnectAsync(
                Math.Max(1, (int)timeout.TotalMilliseconds),
                timeoutSource.Token).ConfigureAwait(false);

            client._readerTask = client.ReadLoopAsync(client._lifetime.Token);
            await client._helloReady.Task.WaitAsync(timeoutSource.Token).ConfigureAwait(false);
            return client;
        }
        catch
        {
            await client.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public Task<long> SendInputAsync(
        AdapterInput input,
        int ttlMs = 750,
        int hotbar = 0,
        int? aimTileX = null,
        int? aimTileY = null,
        CancellationToken cancellationToken = default)
    {
        if (ttlMs < 0 || ttlMs > 60000)
            throw new ArgumentOutOfRangeException(nameof(ttlMs));
        if (hotbar is < 0 or > 10)
            throw new ArgumentOutOfRangeException(nameof(hotbar));
        if (aimTileX.HasValue != aimTileY.HasValue)
            throw new ArgumentException("Both aim coordinates must be supplied together.");
        if ((aimTileX.HasValue && aimTileX.Value < 0) || (aimTileY.HasValue && aimTileY.Value < 0))
            throw new ArgumentOutOfRangeException(nameof(aimTileX), "Aim coordinates must be non-negative.");

        return SendCommandAsync("setInput", ttlMs, input, hotbar, aimTileX, aimTileY, cancellationToken);
    }

    public Task<long> ReleaseAllAsync(CancellationToken cancellationToken = default)
        => SendCommandAsync("releaseAll", 0, default, 0, null, null, cancellationToken);

    public Task<long> PingAsync(CancellationToken cancellationToken = default)
        => SendCommandAsync("ping", 0, default, 0, null, null, cancellationToken);

    private async Task<long> SendCommandAsync(
        string type,
        int ttlMs,
        AdapterInput input,
        int hotbar,
        int? aimTileX,
        int? aimTileY,
        CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        AdapterHello hello = Hello ?? throw new InvalidOperationException("Adapter Hello handshake has not completed.");
        if (!IsConnected)
            throw new IOException("ClientAdapter pipe is not connected.");

        long id = Interlocked.Increment(ref _nextCommandId);
        var command = new
        {
            protocolVersion = AdapterPipeProtocol.Version,
            sessionId = hello.SessionId,
            id,
            type,
            ttlMs,
            keys = new
            {
                left = input.Left,
                right = input.Right,
                up = input.Up,
                down = input.Down,
                jump = input.Jump,
                useItem = input.UseItem,
                useTile = input.UseTile
            },
            hotbar,
            aimTileX,
            aimTileY
        };

        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(command);
        await WriteFrameAsync(AdapterPipeProtocol.Command, payload, cancellationToken).ConfigureAwait(false);
        return id;
    }

    private async Task WriteFrameAsync(byte kind, byte[] payload, CancellationToken cancellationToken)
    {
        int bodyLength = checked(payload.Length + 1);
        if (bodyLength > AdapterPipeProtocol.MaxFrameLength)
            throw new InvalidDataException($"Frame too large: {bodyLength} bytes.");

        byte[] frame = new byte[bodyLength + 4];
        BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(0, 4), bodyLength);
        frame[4] = kind;
        payload.CopyTo(frame, 5);

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            _lifetime.Token);
        await _writeGate.WaitAsync(linked.Token).ConfigureAwait(false);
        try
        {
            if (!IsConnected)
                throw new IOException("ClientAdapter pipe disconnected before command write.");
            await _pipe.WriteAsync(frame, linked.Token).ConfigureAwait(false);
            await _pipe.FlushAsync(linked.Token).ConfigureAwait(false);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    private async Task ReadLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                byte[]? body = await ReadFrameBodyAsync(_pipe, cancellationToken).ConfigureAwait(false);
                if (body == null)
                    break;

                byte kind = body[0];
                using JsonDocument document = JsonDocument.Parse(body.AsMemory(1));
                JsonElement payload = document.RootElement.Clone();

                if (kind == AdapterPipeProtocol.Hello)
                {
                    AdapterHello hello = ParseHello(payload);
                    Volatile.Write(ref _hello, hello);
                    _helloReady.TrySetResult(hello);
                }

                var frame = new AdapterPipeFrame(kind, payload);
                Action<AdapterPipeFrame>? handlers = FrameReceived;
                if (handlers != null)
                {
                    foreach (Action<AdapterPipeFrame> handler in handlers.GetInvocationList())
                    {
                        try { handler(frame); }
                        catch { /* A consumer callback must not break the pipe reader. */ }
                    }
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            Volatile.Write(ref _failure, ex);
            _helloReady.TrySetException(ex);
        }
        finally
        {
            Interlocked.Exchange(ref _closed, 1);
            if (!_helloReady.Task.IsCompleted)
                _helloReady.TrySetException(new EndOfStreamException("ClientAdapter closed before sending Hello."));
        }
    }

    private static AdapterHello ParseHello(JsonElement payload)
    {
        int version = payload.GetProperty("protocolVersion").GetInt32();
        if (version != AdapterPipeProtocol.Version)
            throw new InvalidDataException(
                $"ClientAdapter protocol mismatch: expected {AdapterPipeProtocol.Version}, received {version}.");

        string sessionId = payload.GetProperty("sessionId").GetString() ?? "";
        if (string.IsNullOrWhiteSpace(sessionId))
            throw new InvalidDataException("ClientAdapter Hello did not contain a session ID.");

        return new AdapterHello(
            version,
            sessionId,
            payload.TryGetProperty("adapterVersion", out JsonElement adapterVersion)
                ? adapterVersion.GetString() ?? ""
                : "",
            payload.TryGetProperty("gameVersion", out JsonElement gameVersion)
                ? gameVersion.GetString() ?? ""
                : "",
            payload.TryGetProperty("processId", out JsonElement processId)
                ? processId.GetInt32()
                : 0,
            payload.TryGetProperty("is64BitProcess", out JsonElement is64Bit)
                && is64Bit.GetBoolean());
    }

    private static async Task<byte[]?> ReadFrameBodyAsync(Stream stream, CancellationToken cancellationToken)
    {
        byte[]? header = await ReadExactAsync(stream, 4, cancellationToken).ConfigureAwait(false);
        if (header == null)
            return null;

        int length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length < 1 || length > AdapterPipeProtocol.MaxFrameLength)
            throw new InvalidDataException($"Invalid ClientAdapter frame length: {length}.");

        return await ReadExactAsync(stream, length, cancellationToken).ConfigureAwait(false)
            ?? throw new EndOfStreamException("ClientAdapter closed in the middle of a frame.");
    }

    private static async Task<byte[]?> ReadExactAsync(
        Stream stream,
        int count,
        CancellationToken cancellationToken)
    {
        byte[] buffer = new byte[count];
        int offset = 0;
        while (offset < count)
        {
            int read = await stream.ReadAsync(
                buffer.AsMemory(offset, count - offset),
                cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                if (offset == 0)
                    return null;
                throw new EndOfStreamException("ClientAdapter closed in the middle of a frame header or body.");
            }
            offset += read;
        }
        return buffer;
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        // Release managed keys before disconnecting so an interrupted movement command
        // cannot remain held in the game client when the plugin shuts down normally.
        if (IsConnected && Hello != null)
        {
            using var releaseTimeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
            try
            {
                await SendCommandDuringDisposeAsync(releaseTimeout.Token).ConfigureAwait(false);
            }
            catch
            {
                // The game may already have exited; closing the pipe still triggers its fail-safe release.
            }
        }

        _lifetime.Cancel();
        try { _pipe.Dispose(); } catch { }
        if (_readerTask != null)
        {
            try { await _readerTask.WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false); }
            catch { }
        }

        _writeGate.Dispose();
        _lifetime.Dispose();
    }

    private async Task SendCommandDuringDisposeAsync(CancellationToken cancellationToken)
    {
        AdapterHello hello = Hello!;
        long id = Interlocked.Increment(ref _nextCommandId);
        var command = new
        {
            protocolVersion = AdapterPipeProtocol.Version,
            sessionId = hello.SessionId,
            id,
            type = "releaseAll",
            ttlMs = 0,
            keys = new { left = false, right = false, up = false, down = false, jump = false, useItem = false, useTile = false },
            hotbar = 0,
            aimTileX = (int?)null,
            aimTileY = (int?)null
        };
        await WriteFrameAsync(AdapterPipeProtocol.Command, JsonSerializer.SerializeToUtf8Bytes(command), cancellationToken)
            .ConfigureAwait(false);
    }
}

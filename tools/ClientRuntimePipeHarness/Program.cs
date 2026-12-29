using System.Buffers.Binary;
using System.IO.Pipes;
using System.Text.Json;
using TerrariaBot.ClientRuntime;

namespace TerrariaBot.Tools.ClientRuntimePipeHarness;

internal static class Program
{
    private sealed record ReceivedCommand(
        byte FrameKind,
        long Id,
        string Type,
        string SessionId,
        bool Right,
        bool Jump,
        int TtlMs,
        int Hotbar,
        int AimTileX,
        int AimTileY);

    private static async Task<int> Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "--selftest")
            return await RunSelfTestAsync();

        Console.Error.WriteLine("Usage: ClientRuntimePipeHarness --selftest");
        return 2;
    }

    private static async Task<int> RunSelfTestAsync()
    {
        string pipeName = "TerrariaBot.ClientRuntime.Test." + Guid.NewGuid().ToString("N");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await using var server = new NamedPipeServerStream(
            pipeName,
            PipeDirection.InOut,
            1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous);

        Task<ReceivedCommand> serverTask = AcceptAndReadCommandAsync(server, timeout.Token);

        try
        {
            await using var client = await AdapterPipeClient.ConnectAsync(
                pipeName,
                TimeSpan.FromSeconds(5),
                timeout.Token);

            AdapterHello hello = client.Hello
                ?? throw new InvalidOperationException("Client did not retain the Hello handshake.");
            if (hello.ProtocolVersion != AdapterPipeProtocol.Version ||
                hello.SessionId != "pipe-self-test-session" ||
                hello.GameVersion != "1.4.6.2-test" ||
                hello.ProcessId != 1234 ||
                hello.Is64BitProcess)
                throw new InvalidOperationException("Client parsed the Hello handshake incorrectly.");

            long commandId = await client.SendInputAsync(
                new AdapterInput(Right: true, Jump: true),
                ttlMs: 625,
                hotbar: 3,
                aimTileX: 123,
                aimTileY: 456,
                cancellationToken: timeout.Token);

            ReceivedCommand command = await serverTask.WaitAsync(timeout.Token);
            if (command.Id != commandId ||
                command.Type != "setInput" ||
                command.SessionId != hello.SessionId ||
                command.FrameKind != AdapterPipeProtocol.Command ||
                !command.Right ||
                !command.Jump ||
                command.TtlMs != 625 ||
                command.Hotbar != 3 ||
                command.AimTileX != 123 ||
                command.AimTileY != 456)
                throw new InvalidOperationException("Client command framing or JSON payload was incorrect.");

            Console.WriteLine("Client runtime pipe selftest passed (Hello handshake, framed setInput command, session ID, aim coordinates).");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Client runtime pipe selftest failed: " + ex);
            return 1;
        }
    }

    private static async Task<ReceivedCommand> AcceptAndReadCommandAsync(
        NamedPipeServerStream server,
        CancellationToken cancellationToken)
    {
        await server.WaitForConnectionAsync(cancellationToken);

        byte[] hello = JsonSerializer.SerializeToUtf8Bytes(new
        {
            protocolVersion = AdapterPipeProtocol.Version,
            sessionId = "pipe-self-test-session",
            adapterVersion = "selftest",
            gameVersion = "1.4.6.2-test",
            processId = 1234,
            is64BitProcess = false
        });
        await WriteFrameAsync(server, AdapterPipeProtocol.Hello, hello, cancellationToken);

        byte[] body = await ReadFrameBodyAsync(server, cancellationToken);
        if (body[0] != AdapterPipeProtocol.Command)
            throw new InvalidDataException("Client did not send a command frame.");

        using JsonDocument document = JsonDocument.Parse(body.AsMemory(1));
        JsonElement root = document.RootElement;
        JsonElement keys = root.GetProperty("keys");

        return new ReceivedCommand(
            body[0],
            root.GetProperty("id").GetInt64(),
            root.GetProperty("type").GetString() ?? "",
            root.GetProperty("sessionId").GetString() ?? "",
            keys.GetProperty("right").GetBoolean(),
            keys.GetProperty("jump").GetBoolean(),
            root.GetProperty("ttlMs").GetInt32(),
            root.GetProperty("hotbar").GetInt32(),
            root.GetProperty("aimTileX").GetInt32(),
            root.GetProperty("aimTileY").GetInt32());
    }

    private static async Task WriteFrameAsync(
        Stream stream,
        byte kind,
        byte[] payload,
        CancellationToken cancellationToken)
    {
        int bodyLength = payload.Length + 1;
        byte[] frame = new byte[bodyLength + 4];
        BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(0, 4), bodyLength);
        frame[4] = kind;
        payload.CopyTo(frame, 5);
        await stream.WriteAsync(frame, cancellationToken);
        await stream.FlushAsync(cancellationToken);
    }

    private static async Task<byte[]> ReadFrameBodyAsync(Stream stream, CancellationToken cancellationToken)
    {
        byte[] header = await ReadExactAsync(stream, 4, cancellationToken);
        int length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length < 1 || length > AdapterPipeProtocol.MaxFrameLength)
            throw new InvalidDataException("Invalid test frame length.");

        return await ReadExactAsync(stream, length, cancellationToken);
    }

    private static async Task<byte[]> ReadExactAsync(
        Stream stream,
        int count,
        CancellationToken cancellationToken)
    {
        byte[] buffer = new byte[count];
        int offset = 0;
        while (offset < count)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(offset, count - offset), cancellationToken);
            if (read == 0)
                throw new EndOfStreamException("Test pipe closed during a frame.");
            offset += read;
        }
        return buffer;
    }
}

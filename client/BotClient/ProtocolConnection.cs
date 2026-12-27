// TerrariaBot: клиентская часть («тело» бота). Лицензия GPLv3, см. LICENSE в корне репозитория.
using System.Net.Sockets;
using System.Text;
using TrProtocol;

namespace TerrariaBot.Client;

/// Примечание.
/// Транспорт клиента: TCP-соединение с сервером и сериализация пакетов TrProtocol.
/// Примечание.
internal sealed class ProtocolConnection : IDisposable
{
    private readonly TcpClient _tcp = new();
    private readonly PacketSerializer _serializer = new(true);
    private readonly object _sendLock = new();
    private NetworkStream? _stream;
    private BinaryReader? _reader;
    private BinaryWriter? _writer;
    private bool _disposed;

    public bool Connected => !_disposed && _tcp.Connected && _stream != null;

    public void Connect(string host, int port)
    {
        _tcp.NoDelay = true;
        _tcp.Connect(host, port);
        _stream = _tcp.GetStream();
        _reader = new BinaryReader(_stream, Encoding.UTF8, leaveOpen: true);
        _writer = new BinaryWriter(_stream, Encoding.UTF8, leaveOpen: true);
    }

    public INetPacket Receive()
    {
        var reader = _reader ?? throw new IOException("Нет соединения");
        ushort totalLength = reader.ReadUInt16();
        if (totalLength < 3)
            throw new IOException($"Некорректная длина пакета {totalLength}");
        int payloadLen = totalLength - 2;
        byte[] payload = reader.ReadBytes(payloadLen);
        if (payload.Length != payloadLen)
            throw new EndOfStreamException($"Ожидалось {payloadLen} байт, получено {payload.Length}");

        // PacketSerializer.Deserialize ожидает поток с ведущей длиной пакета.
        using var ms = new MemoryStream(totalLength);
        using (var w = new BinaryWriter(ms, Encoding.UTF8, true))
        {
            w.Write(totalLength);
            w.Write(payload);
        }
        ms.Position = 0;
        try
        {
            using var r = new BinaryReader(ms);
            return _serializer.Deserialize(r);
        }
        catch (Exception ex)
        {
            var hex = BitConverter.ToString(payload, 0, Math.Min(payload.Length, 96));
            throw new InvalidDataException(
                $"Ошибка разбора пакета id={payload[0]} len={payloadLen} bytes={hex}: {ex.GetType().Name}: {ex.Message}", ex);
        }
    }

    public void Send(INetPacket packet)
    {
        if (_disposed) return;
        byte[] bytes = _serializer.Serialize(packet);
        lock (_sendLock)
        {
            if (_disposed) return;
            var writer = _writer ?? throw new IOException("Нет соединения");
            writer.Write(bytes);
            writer.Flush();
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _writer?.Dispose(); } catch { }
        try { _reader?.Dispose(); } catch { }
        try { _stream?.Dispose(); } catch { }
        try { _tcp.Close(); } catch { }
        _writer = null;
        _reader = null;
        _stream = null;
    }
}

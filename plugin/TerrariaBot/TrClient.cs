extern alias TrAlias;
using System.Net;
using System.Net.Sockets;
using System.Text;
using TrAlias.TrProtocol;

namespace FakePlayer;

public class TrClient
{
    private TcpClient? client;
    private BinaryReader? br;
    private BinaryWriter? bw;
    private readonly PacketSerializer mgr = new(true);
    private readonly object sendLock = new();
    public bool Connected => client?.Connected == true;

    public void Connect(string hostname, int port)
    {
        client = new TcpClient();
        client.NoDelay = true;
        client.Connect(hostname, port);
        br = new BinaryReader(client.GetStream());
        bw = new BinaryWriter(client.GetStream());
    }

    public void Connect(IPEndPoint server, IPEndPoint? proxy = null)
    {
        if (proxy == null)
        {
            client = new TcpClient();
            client.NoDelay = true;
            client.Connect(server);
            br = new BinaryReader(client.GetStream());
            bw = new BinaryWriter(client.GetStream());
            return;
        }

        // Прокси-режим (HTTP CONNECT)
        client = new TcpClient();
        client.Connect(proxy);

        var encoding = new UTF8Encoding(false, true);
        using (var sw = new StreamWriter(client.GetStream(), encoding, 4096, true) { NewLine = "\r\n" })
        using (var sr = new StreamReader(client.GetStream(), encoding, false, 4096, true))
        {
            sw.WriteLine($"CONNECT {server} HTTP/1.1");
            sw.WriteLine("User-Agent: Java/1.8.0_192");
            sw.WriteLine($"Host: {server}");
            sw.WriteLine("Accept: text/html, image/gif, image/jpeg, *; q=.2, */*; q=.2");
            sw.WriteLine("Proxy-Connection: keep-alive");
            sw.WriteLine();
            sw.Flush();

            var resp = sr.ReadLine();
            if (resp is null || !resp.StartsWith("HTTP/1.1 200"))
                throw new Exception("Proxy connection failed");

            while (true)
            {
                resp = sr.ReadLine();
                if (string.IsNullOrEmpty(resp))
                    break;
            }
        }

        br = new BinaryReader(client.GetStream());
        bw = new BinaryWriter(client.GetStream());
    }

    public void Close()
    {
        try { client?.Close(); } catch { }
        client = null;
        br = null;
        bw = null;
    }

    public void KillServer() => client?.GetStream().Write([0, 0], 0, 2);

    internal INetPacket Receive()
    {
        if (br == null) throw new IOException("Not connected");
        ushort totalLength = br.ReadUInt16();
        if (totalLength < 3) throw new IOException($"Invalid packet length {totalLength}");
        int payloadLen = totalLength - 2;
        byte[] payload = br.ReadBytes(payloadLen);
        if (payload.Length != payloadLen) throw new EndOfStreamException($"Expected {payloadLen} bytes, got {payload.Length}");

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
            return mgr.Deserialize(r);
        }
        catch (Exception ex)
        {
            var hex = BitConverter.ToString(payload, 0, Math.Min(payload.Length, 96));
            throw new InvalidDataException($"Failed to parse packet id={payload[0]} len={payloadLen} bytes={hex}: {ex.GetType().Name}: {ex.Message}", ex);
        }
    }

    // Никогда не бросаем исключения из Send: сбой сети не должен ронять игровой поток сервера.
    internal void Send(INetPacket packet)
    {
        try
        {
            byte[] bytes = mgr.Serialize(packet);
            lock (sendLock)
            {
                var stream = bw;
                if (stream == null) return;
                stream.Write(bytes);
                stream.Flush();
            }
        }
        catch (Exception ex)
        {
            Plugin.LogError($"send {packet.GetType().Name} failed", ex);
            Close();
        }
    }
}

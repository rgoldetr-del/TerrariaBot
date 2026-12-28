using System;
using System.Collections.Concurrent;
using System.IO;
using System.IO.Pipes;
using System.Threading;

namespace TerrariaBot.ClientAdapter
{
    /// <summary>
    /// Adapter-side Named Pipe server. Network threads only move serialized frames:
    /// commands go into a queue, telemetry/events go into an outbound queue.
    /// No game object is ever touched from these threads.
    /// </summary>
    internal sealed class PipeTransport : IDisposable
    {
        private readonly string _pipeName;
        private readonly ConcurrentQueue<CommandDto> _commands = new ConcurrentQueue<CommandDto>();
        private readonly ConcurrentQueue<byte[]> _outbound = new ConcurrentQueue<byte[]>();
        private readonly AutoResetEvent _outboundSignal = new AutoResetEvent(false);
        private readonly object _streamLock = new object();

        private volatile bool _running = true;
        private volatile bool _connected;
        private NamedPipeServerStream _stream;
        private Thread _acceptThread;
        private int _connectionCount;
        private int _queuedCommandCount;
        private int _queuedOutboundCount;
        private long _droppedFrames;

        public PipeTransport(string pipeName)
        {
            _pipeName = pipeName;
        }

        public string PipeName { get { return _pipeName; } }
        public bool IsConnected { get { return _connected; } }
        public int ConnectionCount { get { return Thread.VolatileRead(ref _connectionCount); } }
        public long DroppedFrames { get { return Interlocked.Read(ref _droppedFrames); } }

        public void Start()
        {
            _acceptThread = new Thread(AcceptLoop);
            _acceptThread.IsBackground = true;
            _acceptThread.Name = "AdapterPipeAccept";
            _acceptThread.Start();
        }

        public bool TryDequeueCommand(out CommandDto command)
        {
            if (!_commands.TryDequeue(out command))
            {
                command = null;
                return false;
            }
            Interlocked.Decrement(ref _queuedCommandCount);
            return true;
        }

        private bool TryEnqueueCommand(CommandDto command)
        {
            int count = Interlocked.Increment(ref _queuedCommandCount);
            if (count > 64)
            {
                Interlocked.Decrement(ref _queuedCommandCount);
                return false;
            }
            _commands.Enqueue(command);
            return true;
        }

        private void ClearCommands()
        {
            CommandDto ignored;
            while (TryDequeueCommand(out ignored)) { }
        }

        /// <summary>Queues a frame if a brain is connected. Never blocks and never touches game state.</summary>
        public bool EnqueueFrame(byte kind, byte[] payload)
        {
            if (!_connected)
            {
                // No brain attached: nothing is being dropped from a live stream.
                return false;
            }
            int queued = Interlocked.Increment(ref _queuedOutboundCount);
            if (queued > 512)
            {
                Interlocked.Decrement(ref _queuedOutboundCount);
                Interlocked.Increment(ref _droppedFrames);
                return false;
            }
            _outbound.Enqueue(FrameCodec.Build(kind, payload));
            _outboundSignal.Set();
            return true;
        }

        public bool EnqueueJson<T>(byte kind, T value)
        {
            return EnqueueFrame(kind, JsonCodec.Serialize(value));
        }

        private void AcceptLoop()
        {
            while (_running)
            {
                NamedPipeServerStream server = null;
                try
                {
                    server = new NamedPipeServerStream(
                        _pipeName,
                        PipeDirection.InOut,
                        1,
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous);
                    // Publish before the wait so Dispose() can unblock a pending accept.
                    lock (_streamLock) { _stream = server; }
                    server.WaitForConnection();
                    if (!_running)
                    {
                        server.Dispose();
                        break;
                    }

                    // Reconnects start fresh: do not replay commands from an old brain session.
                    ClearCommands();

                    byte[] discarded;
                    while (_outbound.TryDequeue(out discarded))
                    {
                        Interlocked.Decrement(ref _queuedOutboundCount);
                    }
                    _outboundSignal.Reset();
                    Interlocked.Increment(ref _connectionCount);

                    // Mark connected before starting the I/O threads: both loops check this flag.
                    _connected = true;

                    var writer = new Thread(() => WriteLoop(server));
                    writer.IsBackground = true;
                    writer.Name = "AdapterPipeWrite";
                    writer.Start();

                    var reader = new Thread(() => ReadLoop(server));
                    reader.IsBackground = true;
                    reader.Name = "AdapterPipeRead";
                    reader.Start();

                    reader.Join();
                    _connected = false;

                    lock (_streamLock)
                    {
                        if (ReferenceEquals(_stream, server))
                        {
                            _stream = null;
                        }
                    }
                    try { server.Dispose(); } catch { }
                    writer.Join(500);
                }
                catch (Exception ex)
                {
                    _connected = false;
                    if (_running)
                    {
                        Log.Write("pipe_accept_error: " + ex.GetType().Name + ": " + ex.Message);
                    }
                    if (server != null)
                    {
                        try { server.Dispose(); } catch { }
                    }
                    Thread.Sleep(200);
                }
            }
        }

        private void ReadLoop(NamedPipeServerStream stream)
        {
            try
            {
                while (_running && _connected)
                {
                    Frame frame = FrameCodec.Read(stream);
                    if (frame == null)
                    {
                        break;
                    }
                    if (frame.Kind == Protocol.FrameCommand)
                    {
                        try
                        {
                            CommandDto command = JsonCodec.Deserialize<CommandDto>(frame.Payload);
                            if (command != null && !TryEnqueueCommand(command))
                            {
                                Log.Write("pipe_command_rejected: queue_full id=" + command.Id);
                                EnqueueJson(Protocol.FrameAck, new AckDto
                                {
                                    Id = command.Id,
                                    Accepted = false,
                                    Reason = "command_queue_full",
                                    Tick = 0
                                });
                            }
                        }
                        catch (Exception ex)
                        {
                            Log.Write("pipe_command_parse_error: " + ex.GetType().Name + ": " + ex.Message);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Write("pipe_read_ended: " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        private void WriteLoop(NamedPipeServerStream stream)
        {
            try
            {
                while (_running && _connected)
                {
                    _outboundSignal.WaitOne(50);
                    byte[] frame;
                    while (_connected && _outbound.TryDequeue(out frame))
                    {
                        Interlocked.Decrement(ref _queuedOutboundCount);
                        stream.WriteAsync(frame, 0, frame.Length).GetAwaiter().GetResult();
                        stream.FlushAsync().GetAwaiter().GetResult();
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Write("pipe_write_ended: " + ex.GetType().Name + ": " + ex.Message);
                _connected = false;
                try { stream.Dispose(); } catch { }
            }
        }

        public void Dispose()
        {
            _running = false;
            _connected = false;
            lock (_streamLock)
            {
                if (_stream != null)
                {
                    try { _stream.Dispose(); } catch { }
                    _stream = null;
                }
            }
            _outboundSignal.Set();
            if (_acceptThread != null && _acceptThread != Thread.CurrentThread)
            {
                _acceptThread.Join(1000);
            }
        }
    }
}

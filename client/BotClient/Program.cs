// TerrariaBot: клиентская часть («тело» бота).
// Лицензия: GNU GPLv3, см. LICENSE в корне репозитория.

using System.Globalization;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.DataStructures;
using TrProtocol;
using TrProtocol.Models;
using TrProtocol.Models.Interfaces;
using TrProtocol.NetPackets;
using TrProtocol.NetPackets.Modules;

namespace TerrariaBot.Client;

/// <summary>Параметры запуска тела (CLI).</summary>
internal sealed class BotOptions
{
    public string Host { get; init; } = "127.0.0.1";
    public int Port { get; init; } = 7777;
    public string Name { get; init; } = string.Empty;
    public string Password { get; init; } = string.Empty;
    /// <summary>Пароль сервера (ServerPassword в TShock); если пуст — на RequestPassword шлётся пароль аккаунта.</summary>
    public string ServerPassword { get; init; } = string.Empty;
    public string? Uuid { get; init; }
    public string BrainUrl { get; init; } = "http://127.0.0.1:7778";
}

internal static class Program
{
    private static int Main(string[] args)
    {
        try { Console.OutputEncoding = Encoding.UTF8; } catch { }

        if (!TryParseArgs(args, out BotOptions options, out int exitCode))
            return exitCode;

        string uuid = string.IsNullOrWhiteSpace(options.Uuid)
            ? DeriveUuid(options.Name)
            : options.Uuid!;

        Log($"запуск: host={options.Host} port={options.Port} name='{options.Name}' brain={options.BrainUrl} uuid={uuid}");
        Log(options.Password.Length > 0 ? "пароль аккаунта: задан" : "пароль аккаунта: пустой");
        Log(options.ServerPassword.Length > 0 ? "пароль сервера: задан" : "пароль сервера: пустой (на RequestPassword шлём пароль аккаунта)");

        using var connection = new ProtocolConnection();
        try
        {
            connection.Connect(options.Host, options.Port);
        }
        catch (Exception ex)
        {
            LogError($"не удалось подключиться к {options.Host}:{options.Port}: {ex.Message}");
            return 1;
        }

        var session = new BotSession(connection, options, uuid);
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            Log("получен Ctrl+C, завершаем работу");
            session.RequestStop();
            connection.Dispose();
        };

        try
        {
            session.Run();
            return session.Kicked ? 2 : 0;
        }
        catch (Exception ex)
        {
            LogError($"критическая ошибка: {ex}");
            return 1;
        }
        finally
        {
            connection.Dispose();
        }
    }

    /// <summary>
    /// Разбор CLI: поддерживаются и флаги (--host, --port, --name, --password, --server-password, --brain-url),
    /// и позиционные аргументы в порядке host port name password brainUrl.
    /// </summary>
    private static bool TryParseArgs(string[] args, out BotOptions options, out int exitCode)
    {
        options = new BotOptions();
        exitCode = 0;

        if (args.Length == 0)
        {
            PrintUsage();
            exitCode = 2;
            return false;
        }

        foreach (string a in args)
        {
            if (a is "--help" or "-h" or "/?")
            {
                PrintUsage();
                exitCode = 0;
                return false;
            }
        }

        string host = "127.0.0.1";
        int port = 7777;
        string name = string.Empty;
        string password = string.Empty;
        string serverPassword = string.Empty;
        string? uuid = null;
        string brainUrl = "http://127.0.0.1:7778";

        if (!args[0].StartsWith('-'))
        {
            // Позиционная форма: host port name password brainUrl.
            if (args.Length < 3 || args.Length > 5)
            {
                Console.Error.WriteLine("ошибка: позиционные аргументы: host port name [password] [brainUrl]");
                PrintUsage();
                exitCode = 2;
                return false;
            }
            host = args[0];
            if (!int.TryParse(args[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out port) || port < 1 || port > 65535)
            {
                Console.Error.WriteLine($"ошибка: некорректный порт '{args[1]}'");
                exitCode = 2;
                return false;
            }
            name = args[2];
            if (args.Length >= 4) password = args[3];
            if (args.Length >= 5) brainUrl = args[4];
        }
        else
        {
            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i];
                string? inlineValue = null;
                int eq = arg.IndexOf('=');
                if (eq > 0 && arg.StartsWith("--", StringComparison.Ordinal))
                {
                    inlineValue = arg[(eq + 1)..];
                    arg = arg[..eq];
                }

                string NextValue()
                {
                    if (inlineValue != null) return inlineValue;
                    if (i + 1 >= args.Length) throw new ArgumentException($"для {arg} не указано значение");
                    return args[++i];
                }

                try
                {
                    switch (arg)
                    {
                        case "--host":
                            host = NextValue();
                            break;
                        case "--port":
                            string portText = NextValue();
                            if (!int.TryParse(portText, NumberStyles.Integer, CultureInfo.InvariantCulture, out port) || port < 1 || port > 65535)
                                throw new ArgumentException($"некорректный порт '{portText}'");
                            break;
                        case "--name":
                            name = NextValue();
                            break;
                        case "--password":
                            password = NextValue();
                            break;
                        case "--server-password":
                            serverPassword = NextValue();
                            break;
                        case "--uuid":
                            uuid = NextValue();
                            break;
                        case "--brain-url":
                            brainUrl = NextValue();
                            break;
                        default:
                            throw new ArgumentException($"неизвестный аргумент '{arg}'");
                    }
                }
                catch (ArgumentException ex)
                {
                    Console.Error.WriteLine($"ошибка: {ex.Message}");
                    PrintUsage();
                    exitCode = 2;
                    return false;
                }
            }
        }

        if (string.IsNullOrWhiteSpace(host))
        {
            Console.Error.WriteLine("ошибка: пустой host");
            exitCode = 2;
            return false;
        }
        if (string.IsNullOrWhiteSpace(name))
        {
            Console.Error.WriteLine("ошибка: не указано имя аккаунта (--name)");
            PrintUsage();
            exitCode = 2;
            return false;
        }
        if (!Uri.TryCreate(brainUrl, UriKind.Absolute, out Uri? brainUri) ||
            (brainUri.Scheme != Uri.UriSchemeHttp && brainUri.Scheme != Uri.UriSchemeHttps))
        {
            Console.Error.WriteLine($"ошибка: некорректный brainUrl '{brainUrl}'");
            exitCode = 2;
            return false;
        }
        if (uuid != null && !Guid.TryParse(uuid, out _))
        {
            Console.Error.WriteLine($"ошибка: некорректный uuid '{uuid}'");
            exitCode = 2;
            return false;
        }

        options = new BotOptions
        {
            Host = host,
            Port = port,
            Name = name,
            Password = password,
            ServerPassword = serverPassword,
            Uuid = uuid,
            BrainUrl = brainUrl,
        };
        return true;
    }

    private static void PrintUsage()
    {
        Console.WriteLine(
            """
            TerrariaBot BotClient — headless-тело бота (TrProtocol, протокол 329)

            Использование:
              BotClient --name "<имя>" --password "<пароль>" [--server-password "<пароль сервера>"] [--host 127.0.0.1] [--port 7777] [--brain-url http://127.0.0.1:7778]
              BotClient <host> <port> <name> <password> <brainUrl>

            Параметры:
              --host <host>                   адрес сервера (по умолчанию 127.0.0.1)
              --port <port>                   порт сервера (по умолчанию 7777)
              --name <name>                   имя аккаунта бота из DummyInfo (обязательно)
              --password <password>           пароль аккаунта из DummyInfo (для /login)
              --server-password <password>    пароль сервера; если пуст — шлётся пароль аккаунта
              --brain-url <url>               адрес HTTP API мозга (по умолчанию http://127.0.0.1:7778)
              --uuid <guid>         UUID клиента (по умолчанию стабильно выводится из имени)
              --help                эта справка
            """);
    }

    /// <summary>Стабильный UUID устройства для аккаунта: одинаковый между перезапусками тела.</summary>
    private static string DeriveUuid(string name)
    {
        byte[] hash = MD5.HashData(Encoding.UTF8.GetBytes("TerrariaBot:client:" + name));
        return new Guid(hash).ToString();
    }

    internal static void Log(string message)
        => Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] {message}");

    internal static void LogError(string message)
        => Console.Error.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] [ошибка] {message}");
}

/// <summary>
/// Сессия тела: рукопожатие как у обычного клиента, приём секций мира и лог позиции.
/// </summary>
internal sealed class BotSession
{
    private readonly ProtocolConnection _conn;
    private readonly BotOptions _opt;
    private readonly string _uuid;
    private readonly TileGrid _grid = new();
    private readonly object _stateLock = new();

    private byte _slot;
    private bool _slotKnown;
    private bool _spawned;
    private bool _playing;
    private bool _kicked;
    private Vector2 _position;
    private int _loadedSections;
    private volatile bool _stopRequested;
    private int _timerErrorLogged;

    private Timer? _controlsTimer;
    private Timer? _heartbeatTimer;

    public bool Kicked
    {
        get { lock (_stateLock) return _kicked; }
    }

    public BotSession(ProtocolConnection connection, BotOptions options, string uuid)
    {
        _conn = connection;
        _opt = options;
        _uuid = uuid;
    }

    public void RequestStop() => _stopRequested = true;

    /// <summary>Основной цикл приёма: отправляет ClientHello, запускает таймеры и читает пакеты.</summary>
    public void Run()
    {
        Program.Log($"подключение установлено: {_opt.Host}:{_opt.Port}; имя='{_opt.Name}'");
        StartTimers();
        try
        {
            Send(new ClientHello { Version = Constants.VersionString });

            while (!_stopRequested)
            {
                INetPacket packet = _conn.Receive();
                Handle(packet);
            }
        }
        catch (Exception ex) when (_stopRequested)
        {
            Program.Log($"соединение закрыто: {ex.GetType().Name}: {ex.Message}");
        }
        catch (EndOfStreamException)
        {
            Program.Log("сервер закрыл соединение");
        }
        catch (IOException ex)
        {
            Program.Log($"соединение разорвано: {ex.Message}");
        }
        catch (ObjectDisposedException)
        {
            Program.Log("соединение закрыто локально");
        }
        catch (Exception ex)
        {
            Program.LogError($"ошибка в цикле приёма: {ex}");
            throw;
        }
        finally
        {
            StopTimers();
        }
    }

    private void StartTimers()
    {
        _controlsTimer = new Timer(_ => SafeTick(SendControls), null, 0, 50);
        _heartbeatTimer = new Timer(_ => SafeTick(TickSecond), null, 1000, 1000);
    }

    private void StopTimers()
    {
        try { _controlsTimer?.Dispose(); } catch { }
        try { _heartbeatTimer?.Dispose(); } catch { }
        _controlsTimer = null;
        _heartbeatTimer = null;
    }

    /// <summary>Безопасный тик таймера: ошибка сети не роняет процесс, а завершает сессию.</summary>
    private void SafeTick(Action action)
    {
        if (_stopRequested) return;
        try
        {
            action();
        }
        catch (Exception ex)
        {
            if (Interlocked.Exchange(ref _timerErrorLogged, 1) == 0)
                Program.LogError($"таймер: {ex.GetType().Name}: {ex.Message}");
            _stopRequested = true;
            _conn.Dispose();
        }
    }

    /// <summary>Раз в секунду: heartbeat и лог своей позиции.</summary>
    private void TickSecond()
    {
        Vector2 position;
        bool spawned;
        bool slotKnown;
        bool playing;
        byte slot;
        int sections;
        lock (_stateLock)
        {
            position = _position;
            spawned = _spawned;
            slotKnown = _slotKnown;
            playing = _playing;
            slot = _slot;
            sections = _loadedSections;
        }

        if (spawned)
            Send(new PlayerActive { Active = true });

        if (!spawned)
        {
            Program.Log($"[pos] name='{_opt.Name}' slot={(slotKnown ? slot.ToString(CultureInfo.InvariantCulture) : "-")} " +
                        $"ожидание данных мира sections={sections} playing={playing}");
            return;
        }

        int centerX = (int)Math.Floor((position.X + 10f) / 16f);
        int centerY = (int)Math.Floor((position.Y + 21f) / 16f);
        Program.Log($"[pos] name='{_opt.Name}' slot={slot} px=({position.X:0.0},{position.Y:0.0}) " +
                    $"tile=({centerX},{centerY}) sections={sections} playing={playing}");
    }

    /// <summary>Отправка PlayerControls: тело стоит на месте (позиция с сервера/спавна, без скорости).</summary>
    private void SendControls()
    {
        Vector2 position;
        bool spawned;
        lock (_stateLock)
        {
            spawned = _spawned;
            position = _position;
        }
        if (!spawned) return;

        Send(new PlayerControls
        {
            Position = position,
            PlayerControlData = new PlayerControlData { FaceDirection = true },
            PlayerMiscData1 = default,
            PlayerMiscData2 = default,
            PlayerMiscData3 = default,
            SelectedItem = 0,
        });
    }

    private void Send(INetPacket packet)
    {
        if (packet is IPlayerSlot slotPacket)
        {
            lock (_stateLock)
            {
                if (_slotKnown)
                    slotPacket.PlayerSlot = _slot;
            }
        }
        _conn.Send(packet);
    }

    private void Handle(INetPacket packet)
    {
        switch (packet)
        {
            case RequestPassword:
                // Пароль сервера (если задан) уходит на запрос сервера; /login всегда получает пароль аккаунта.
                bool useServerPassword = _opt.ServerPassword.Length > 0;
                Program.Log(useServerPassword
                    ? "[net] RequestPassword: отправляем пароль сервера"
                    : "[net] RequestPassword: отправляем пароль аккаунта");
                Send(new SendPassword { Password = useServerPassword ? _opt.ServerPassword : _opt.Password });
                break;

            case LoadPlayer loadPlayer:
                OnLoadPlayer(loadPlayer.PlayerSlot);
                break;

            case WorldData worldData:
                OnWorldData(worldData);
                break;

            case TileSection tileSection:
                OnTileSection(tileSection);
                break;

            case TileSquare tileSquare:
                _grid.ApplySquare(tileSquare.Data);
                break;

            case StartPlaying:
                lock (_stateLock) _playing = true;
                Program.Log("[net] StartPlaying: сервер подтвердил вход в игру");
                break;

            case SpawnPlayer spawnPlayer:
                OnServerSpawn(spawnPlayer);
                break;

            case Kick kick:
                OnKick(kick);
                break;

            case NetTextModule textModule:
                if (textModule.TextS2C != null)
                    Program.Log($"[chat] {textModule.TextS2C.Text?.ToString() ?? string.Empty}");
                break;

            case SmartTextMessage smartText:
                Program.Log($"[chat] {smartText.Text?.ToString() ?? string.Empty}");
                break;

            case StatusText statusText:
                Program.Log($"[chat] {statusText.Text?.ToString() ?? string.Empty}");
                break;

            case PlayerHurtV2 hurt:
                if (IsOwnSlot(hurt.OtherPlayerSlot))
                    Program.Log($"[combat] получен урон {hurt.Damage}");
                break;

            case PlayerDeathV2 death:
                if (IsOwnSlot(death.PlayerSlot))
                    Program.Log($"[combat] смерть, урон={death.Damage}");
                break;
        }
    }

    private void OnLoadPlayer(byte slot)
    {
        lock (_stateLock)
        {
            _slot = slot;
            _slotKnown = true;
            _spawned = false;
            _playing = false;
        }
        Program.Log($"[net] LoadPlayer: слот {slot}");

        // Порядок как у настоящего клиента при входе в мир.
        Send(new ClientUUID { UUID = _uuid });
        Send(new SyncPlayer
        {
            Name = _opt.Name,
            SkinVariant = 0,
            VoiceVariant = 1,
            VoicePitchOffset = 0f,
            Hair = 1,
            HairDye = 0,
            HideMisc = 0,
            HairColor = new Color { R = 215, G = 90, B = 55, A = 255 },
            SkinColor = new Color { R = 255, G = 205, B = 165, A = 255 },
            EyeColor = new Color { R = 105, G = 90, B = 75, A = 255 },
            ShirtColor = new Color { R = 160, G = 180, B = 215, A = 255 },
            UnderShirtColor = new Color { R = 160, G = 180, B = 215, A = 255 },
            PantsColor = new Color { R = 255, G = 230, B = 175, A = 255 },
            ShoeColor = new Color { R = 160, G = 105, B = 60, A = 255 },
        });
        Send(new PlayerHealth { StatLife = 100, StatLifeMax = 100 });
        Send(new PlayerMana { StatMana = 20, StatManaMax = 20 });
        Send(new RequestWorldInfo());
    }

    private void OnWorldData(WorldData worldData)
    {
        short spawnX = worldData.SpawnX;
        short spawnY = worldData.SpawnY;
        _grid.SetWorldSize(worldData.MaxTileX, worldData.MaxTileY);
        Program.Log($"[net] WorldData: world='{worldData.WorldName}' size={worldData.MaxTileX}x{worldData.MaxTileY} " +
                    $"spawn=({spawnX},{spawnY})");

        bool alreadySpawned;
        lock (_stateLock) alreadySpawned = _spawned;
        if (alreadySpawned) return;

        Send(new RequestTileData
        {
            Position = new Point(spawnX, spawnY),
            Team = 0,
        });
        Send(new SpawnPlayer
        {
            Position = new Point16(spawnX, spawnY),
            Team = 0,
            Context = PlayerSpawnContext.SpawningIntoWorld,
        });

        Vector2 position = TileToPixel(spawnX, spawnY);
        lock (_stateLock)
        {
            _position = position;
            _spawned = true;
        }

        // Вход в аккаунт TShock: как у обычного игрока после загрузки мира.
        if (!string.IsNullOrEmpty(_opt.Password))
        {
            Program.Log("[auth] отправляем /login");
            Send(new NetTextModule
            {
                TextC2S = new TextC2S
                {
                    Command = "Say",
                    Text = $"/login {_opt.Password}",
                },
            });
        }
    }

    private void OnTileSection(TileSection tileSection)
    {
        SectionData data = tileSection.Data;
        _grid.ApplySection(data);
        int total;
        lock (_stateLock) total = ++_loadedSections;
        Program.Log($"[world] секция ({data.StartX},{data.StartY}) {data.Width}x{data.Height}, всего секций: {total}");
    }

    private void OnServerSpawn(SpawnPlayer spawnPlayer)
    {
        if (!IsOwnSlot(spawnPlayer.PlayerSlot)) return;
        Vector2 position = TileToPixel(spawnPlayer.Position.X, spawnPlayer.Position.Y);
        lock (_stateLock) _position = position;
        Program.Log($"[net] PlayerSpawn: слот {spawnPlayer.PlayerSlot}, тайл=({spawnPlayer.Position.X},{spawnPlayer.Position.Y})");
    }

    private void OnKick(Kick kick)
    {
        string reason = kick.Reason?.ToString() ?? string.Empty;
        Program.Log($"[net] Kick: {reason}");
        lock (_stateLock) _kicked = true;
        _stopRequested = true;
        _conn.Dispose();
    }

    private bool IsOwnSlot(byte slot)
    {
        lock (_stateLock) return _slotKnown && _slot == slot;
    }

    /// <summary>
    /// Перевод тайла спавна в верхний левый угол хитбокса игрока (20x42 px):
    /// центр по X и ноги на верхней границе тайла спавна.
    /// </summary>
    private static Vector2 TileToPixel(int tileX, int tileY)
        => new(tileX * 16 + 8 - 10, tileY * 16 - 42);
}

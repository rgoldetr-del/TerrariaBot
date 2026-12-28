// TerrariaBot: клиентская часть («тело» бота).
// Лицензия: GNU GPLv3, см. LICENSE в корне репозитория.

using System.Diagnostics;
using System.Globalization;
using System.Net.Sockets;
using System.Reflection;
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
using TerrariaBot.Contracts;

namespace TerrariaBot.Client;

/// Примечание.Параметры запуска тела (CLI).</summary>
internal sealed class BotOptions
{
    public string Host { get; init; } = "127.0.0.1";
    public int Port { get; init; } = 7777;
    public string Name { get; init; } = string.Empty;
    public string Password { get; init; } = string.Empty;
    /// Примечание.Пароль сервера (ServerPassword в TShock); если пуст — на RequestPassword шлётся пароль аккаунта.</summary>
    public string ServerPassword { get; init; } = string.Empty;
    public string? Uuid { get; init; }
    public string BrainUrl { get; init; } = "http://127.0.0.1:7778";
}

internal static class Program
{
    private static int Main(string[] args)
    {
        try { Console.OutputEncoding = Encoding.UTF8; } catch { }
        if (args.Length == 1 && args[0] == "--selftest")
            return RunSelftest();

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

    private static int RunSelftest()
    {
        try
        {
            var sparseGrid = new TileGrid();
            sparseGrid.SetWorldSize(64, 64);
            sparseGrid.SetTile(1, 1, new TileData());
            if (!sparseGrid.TryGetTile(1, 1, out _) ||
                sparseGrid.TryGetTile(2, 1, out _) ||
                sparseGrid.IsLoadedAt(2, 1))
                throw new InvalidOperationException("unknown tile in a partially loaded chunk was treated as loaded");

            var streamingGrid = new TileGrid();
            streamingGrid.SetWorldSize(32, 32);
            for (int x = 1; x <= 14; x++)
            {
                for (int y = 1; y <= 8; y++)
                {
                    if (x == 7 && y == 4) continue;
                    streamingGrid.SetTile(x, y, default);
                }
            }
            if (!streamingGrid.TryFindUnloadedNearSegment(2, 4, 12, 4, out int missingX, out int missingY) ||
                missingX != 7 || missingY != 4 ||
                streamingGrid.IsLoadedAt(missingX, missingY))
                throw new InvalidOperationException($"failed path corridor did not locate the expected unknown tile: ({missingX},{missingY})");
            if (streamingGrid.TryFindUnloadedNearSegment(int.MinValue, 4, int.MaxValue, 4, out _, out _))
                throw new InvalidOperationException("out-of-world route coordinates were accepted for tile streaming");

            if (!TileGrid.IsSolid(new TileData { HasTile = true, Type = ushort.MaxValue }))
                throw new InvalidOperationException("unknown active tile ID must be treated as a solid barrier");

            var runtimeSolid = new bool[800];
            var runtimeSolidTop = new bool[800];
            var runtimeRope = new bool[800];
            var runtimeClosedDoors = new bool[800];
            runtimeSolid[1] = false; // Runtime server table must override the fallback table.
            runtimeSolid[777] = true;
            runtimeSolidTop[777] = true;
            runtimeRope[778] = true;
            runtimeClosedDoors[779] = true;
            TileGrid.ConfigureRuntimeTileTables(runtimeSolid, runtimeSolidTop, runtimeRope, runtimeClosedDoors);
            bool runtimeTablesOk =
                !TileGrid.IsSolid(new TileData { HasTile = true, Type = 1 }) &&
                TileGrid.IsSolid(new TileData { HasTile = true, Type = 777 }) &&
                TileGrid.IsPlatform(new TileData { HasTile = true, Type = 777 }) &&
                TileGrid.IsRope(new TileData { HasTile = true, Type = 778 }) &&
                TileGrid.IsDoor(new TileData { HasTile = true, Type = 779 });
            TileGrid.ClearRuntimeTileTables();
            if (!runtimeTablesOk)
                throw new InvalidOperationException("runtime tile metadata did not override fallback tables");

            var grid = new TileGrid();
            grid.SetWorldSize(40, 30);

            // В offline-тесте эта область должна моделировать полностью полученную
            // секцию мира: пустые клетки тоже записываем явно, а не выводим из chunk defaults.
            for (int x = 0; x < 40; x++)
                for (int y = 0; y < 30; y++)
                    grid.SetTile(x, y, default);

            for (int x = 0; x < 40; x++)
            {
                grid.SetTile(x, 10, new TileData
                {
                    HasTile = true,
                    Type = 1,
                    Slope = 0,
                });
                grid.SetTile(x, 11, new TileData { HasTile = true, Type = 1 });
                grid.SetTile(x, 12, new TileData { HasTile = true, Type = 1 });
            }

            grid.SetTile(20, 16, new TileData { HasTile = true, Type = 1 });
            var buriedOre = PathFinder.FindPath(grid, new Point(5, 9), new Point(20, 16));
            if (buriedOre == null || buriedOre.Count == 0)
                throw new InvalidOperationException("путь к закопанному камню не найден");

            var flat = PathFinder.FindPath(grid, new Point(5, 9), new Point(15, 9));
            if (flat == null)
                throw new InvalidOperationException("ровная ходьба не найдена");

            for (int y = 1; y <= 29; y++)
                grid.SetTile(30, y, new TileData
                {
                    HasTile = true,
                    Liquid = 255,
                    LiquidType = 1,
                });
            var lavaBarrier = PathFinder.FindPath(grid, new Point(25, 9), new Point(35, 9));
            if (lavaBarrier != null)
                throw new InvalidOperationException("лава не должна оставлять проход");

            var mineTarget = new Point(20, 16);
            var body = new PlayerBody(grid);
            body.PlaceAt(new Vector2(5 * 16 + 8 - PlayerBody.BoxWidth / 2f, 9 * 16 + 8 - PlayerBody.BoxHeight / 2f));
            var minePath = OrderDispatcher.FindActionPath(grid, new Point(5, 9), body.Center, mineTarget);
            if (minePath == null || !OrderDispatcher.IsMine("mine"))
                throw new InvalidOperationException("приказ mine не построил путь");
            var mineExecutor = new PathExecutor();
            mineExecutor.SetPath(minePath, mineTarget);
            foreach (var waypoint in minePath)
            {
                body.PlaceAt(new Vector2(
                    waypoint.X * 16 + 8 - PlayerBody.BoxWidth / 2f,
                    waypoint.Y * 16 + 8 - PlayerBody.BoxHeight / 2f));
                mineExecutor.Tick(body);
            }
            if (mineExecutor.State != "arrived")
                throw new InvalidOperationException("приказ mine не дошёл до цели");
            var refreshExecutor = new PathExecutor();
            refreshExecutor.SetPath(new List<Point> { new(10, 10), new(11, 10) }, new Point(11, 10));
            body.PlaceAt(new Vector2(
                10 * 16 + 8 - PlayerBody.BoxWidth / 2f,
                10 * 16 + 8 - PlayerBody.BoxHeight / 2f));
            refreshExecutor.Tick(body);
            int pathIndex = refreshExecutor.CurrentIndex;
            refreshExecutor.UpdateTarget(new Point(12, 10));
            if (refreshExecutor.CurrentIndex != pathIndex ||
                refreshExecutor.Target != new Point(12, 10) ||
                refreshExecutor.State != "moving")
                throw new InvalidOperationException("обновление координат сбросило путь");
            int swings = 0;
            var mineActions = new WorldActions(packet =>
            {
                if (packet is SyncTilePicking) swings++;
                return true;
            }, () => 0);
            long mineStartedAt = 0;
            if (OrderDispatcher.TickMine(grid, mineExecutor, mineActions, mineTarget, 35, 15, ref mineStartedAt, 100))
                throw new InvalidOperationException("приказ mine завершился до исчезновения тайла");
            if (swings == 0)
                throw new InvalidOperationException("приказ mine не отправил SyncTilePicking");
            grid.SetTile(mineTarget.X, mineTarget.Y, default);
            if (!OrderDispatcher.TickMine(grid, mineExecutor, mineActions, mineTarget, 35, 15, ref mineStartedAt, 120))
                throw new InvalidOperationException("приказ mine не отметил исчезнувший тайл как done");
            string miningAction = OrderDispatcher.TelemetryAction("mine", "arrived", false);
            string mineTelemetry = OrderDispatcher.FormatTelemetry("selftest", 1, "done", "idle", true, 20, 15);
            using var telemetry = System.Text.Json.JsonDocument.Parse(mineTelemetry);
            if (miningAction != "mining" ||
                telemetry.RootElement.GetProperty("action").GetString() != "idle" ||
                !telemetry.RootElement.GetProperty("done").GetBoolean())
                throw new InvalidOperationException("телеметрия приказа mine некорректна");

            string orderJson = System.Text.Json.JsonSerializer.Serialize(new
            {
                contractVersion = OrderDispatcher.ContractVersion,
                seq = 9L,
                kind = "goto",
                x = 12,
                y = 15,
                arg = "",
                hasTtl = true,
                ttlTicks = 30,
            });
            using var orderDoc = System.Text.Json.JsonDocument.Parse(orderJson);
            BrainOrderEnvelope parsedOrder = OrderDispatcher.ParseOrder(orderDoc.RootElement);
            if (parsedOrder.Seq != 9 || parsedOrder.Kind != "goto" ||
                parsedOrder.X != 12 || parsedOrder.Y != 15 ||
                !parsedOrder.HasTtl || parsedOrder.TtlTicks != 30)
                throw new InvalidOperationException("typed order envelope parsing failed");

            bool rejectedVersion = false;
            using (var badOrderDoc = System.Text.Json.JsonDocument.Parse(
                orderJson.Replace("\"contractVersion\":1", "\"contractVersion\":2", StringComparison.Ordinal)))
            {
                try { OrderDispatcher.ParseOrder(badOrderDoc.RootElement); }
                catch (InvalidDataException) { rejectedVersion = true; }
            }
            if (!rejectedVersion)
                throw new InvalidOperationException("unsupported brain contract version was not rejected");

            var fullLifeNpc = new SyncNPC { NPCSlot = 4, NPCType = 1 };
            fullLifeNpc.Bit1[7] = true;
            if (!BodyCombat.TryReadNpcLife(fullLifeNpc, 0, out int fullLife) || fullLife <= 0 ||
                !BodyCombat.TryReadNpcLife(fullLifeNpc, 55, out int preservedLife) || preservedLife != 55)
                throw new InvalidOperationException("SyncNPC with Bit1[7] must be treated as alive at full HP");

            var deadNpc = new SyncNPC { NPCSlot = 4, NPCType = 1 };
            if (BodyCombat.TryReadNpcLife(deadNpc, 55, out _))
                throw new InvalidOperationException("SyncNPC with zero HP and no full-HP flag must be treated as dead");

            var knockbackGrid = new TileGrid();
            knockbackGrid.SetWorldSize(32, 32);
            for (int x = 0; x < 32; x++)
                for (int y = 0; y < 32; y++)
                    knockbackGrid.SetTile(x, y, default);
            for (int x = 0; x < 32; x++)
                for (int y = 20; y < 22; y++)
                    knockbackGrid.SetTile(x, y, new TileData { HasTile = true, Type = 1 });

            var knockbackBody = new PlayerBody(knockbackGrid);
            knockbackBody.PlaceAt(new Vector2(5 * 16, 15 * 16));
            knockbackBody.ApplyKnockback(5f, -3f);
            if (knockbackBody.Velocity.X < 4.9f || knockbackBody.Velocity.Y > -2.9f ||
                knockbackBody.Grounded || knockbackBody.ControlJump)
                throw new InvalidOperationException("hit knockback must apply a physical impulse without pressing jump");
            for (int tick = 0; tick < 240 && !knockbackBody.Grounded; tick++)
                knockbackBody.Tick(tick * 16L);
            for (int tick = 0; tick < 30; tick++)
                knockbackBody.Tick((240 + tick) * 16L);
            float settledY = knockbackBody.Position.Y;
            for (int tick = 0; tick < 30; tick++)
                knockbackBody.Tick((270 + tick) * 16L);
            if (!knockbackBody.Grounded || knockbackBody.ControlJump ||
                Math.Abs(knockbackBody.Position.Y - settledY) > 0.1f)
                throw new InvalidOperationException(
                    $"hit knockback did not settle: grounded={knockbackBody.Grounded}, jump={knockbackBody.ControlJump}, " +
                    $"y={knockbackBody.Position.Y:0.00}, settledY={settledY:0.00}, velocity=({knockbackBody.Velocity.X:0.00},{knockbackBody.Velocity.Y:0.00})");

            var heldJumpBody = new PlayerBody(knockbackGrid);
            float floorY = 20 * 16 - PlayerBody.BoxHeight;
            heldJumpBody.PlaceAt(new Vector2(5 * 16, floorY));
            heldJumpBody.ControlJump = true;
            bool sawJump = false;
            bool landedAfterJump = false;
            int heldJumpTicks = 0;
            for (; heldJumpTicks < 180; heldJumpTicks++)
            {
                heldJumpBody.Tick(heldJumpTicks * 16L);
                if (heldJumpBody.Position.Y < floorY - 2f)
                    sawJump = true;
                if (sawJump && heldJumpBody.Grounded)
                {
                    landedAfterJump = true;
                    heldJumpTicks++;
                    break;
                }
            }
            for (int tick = 0; tick < 120; tick++)
                heldJumpBody.Tick((heldJumpTicks + tick) * 16L);
            if (!sawJump || !landedAfterJump || !heldJumpBody.Grounded ||
                !heldJumpBody.ControlJump || Math.Abs(heldJumpBody.Position.Y - floorY) > 0.5f)
                throw new InvalidOperationException(
                    $"held jump retriggered after landing: launched={sawJump}, landed={landedAfterJump}, " +
                    $"grounded={heldJumpBody.Grounded}, jump={heldJumpBody.ControlJump}, y={heldJumpBody.Position.Y:0.00}");

            var unknownGroundGrid = new TileGrid();
            unknownGroundGrid.SetWorldSize(32, 32);
            for (int x = 0; x < 32; x++)
            {
                for (int y = 0; y < 32; y++)
                {
                    if (x == 5 && y == 20) continue; // Simulate an unreceived tile below the feet.
                    unknownGroundGrid.SetTile(x, y, default);
                }
                unknownGroundGrid.SetTile(x, 21, new TileData { HasTile = true, Type = 1 });
            }
            var unknownGroundBody = new PlayerBody(unknownGroundGrid);
            unknownGroundBody.PlaceAt(new Vector2(5 * 16, 20 * 16 - PlayerBody.BoxHeight));
            unknownGroundBody.Velocity = new Vector2(0f, 1f);
            unknownGroundBody.Tick(0);
            if (unknownGroundBody.Grounded)
                throw new InvalidOperationException("an unloaded tile below the body must not be treated as ground");
            unknownGroundGrid.SetTile(5, 20, default);
            for (int tick = 0; tick < 90 && !unknownGroundBody.Grounded; tick++)
                unknownGroundBody.Tick((tick + 1) * 16L);
            if (!unknownGroundBody.Grounded)
                throw new InvalidOperationException("the body did not land after the missing tile was streamed as air");

            var hurtQueue = new List<object>();
            var combat = new BodyCombat();
            combat.UpdateHealth(25, 25);
            var syntheticNpc = new NpcCombatant(0, 1, 0, new Vector2(5, 5), 50, 10, 1f, 32, 24);
            if (!combat.TryHurt([syntheticNpc], 0, 0, PlayerBody.BoxWidth, PlayerBody.BoxHeight, 2, 7, hurtQueue.Add, 1000,
                    out int firstDamage, out _, out _) ||
                firstDamage != 9 ||
                combat.TryHurt([syntheticNpc], 0, 0, PlayerBody.BoxWidth, PlayerBody.BoxHeight, 2, 7, hurtQueue.Add, 1010,
                    out _, out _, out _) ||
                hurtQueue.Count(packet => packet is PlayerHurtV2) != 1)
                throw new InvalidOperationException("урон NPC должен создать один PlayerHurtV2 за окно иммунитета");
            var hurtPacket = (PlayerHurtV2)hurtQueue.Single(packet => packet is PlayerHurtV2);
            if (hurtPacket.CoolDown != -1)
                throw new InvalidOperationException("PlayerHurtV2 must use Terraria general cooldown slot -1");

            var npcMetadataJson = System.Text.Json.JsonSerializer.Serialize(
                new BrainNpcMetadataEnvelope(BrainContract.CurrentVersion,
                [
                    new BrainNpcMetadata(4, 190, 5f, 5f, 32, 24, 28, 50),
                ]));
            var npcMetadata = System.Text.Json.JsonSerializer.Deserialize<BrainNpcMetadataEnvelope>(npcMetadataJson)
                ?? throw new InvalidOperationException("server NPC metadata envelope did not deserialize");
            var metadataNpc = npcMetadata.Npcs.Single();
            var metadataQueue = new List<object>();
            var metadataCombat = new BodyCombat();
            metadataCombat.UpdateHealth(100, 100);
            if (npcMetadata.ContractVersion != BrainContract.CurrentVersion ||
                metadataNpc.Type != 190 || metadataNpc.Damage != 28 ||
                !metadataCombat.TryHurt(
                    [new NpcCombatant((short)metadataNpc.Slot, (short)metadataNpc.Type, 0,
                        new Vector2(metadataNpc.X, metadataNpc.Y), metadataNpc.Life,
                        metadataNpc.Damage, 1f, metadataNpc.Width, metadataNpc.Height)],
                    0, 0, PlayerBody.BoxWidth, PlayerBody.BoxHeight, 0, 7,
                    metadataQueue.Add, 1500, out int metadataDamage, out _, out _) ||
                metadataDamage != 28)
                throw new InvalidOperationException("authoritative server metadata must enable damage from unlisted NPC type 190");

            var packetSerializer = new PacketSerializer(true);
            packetSerializer.Serialize(hurtPacket);
            var friendlyQueue = new List<object>();
            if (new BodyCombat().TryHurt(
                    [syntheticNpc with { Type = 17 }], 0, 0, PlayerBody.BoxWidth, PlayerBody.BoxHeight, 0, 7,
                    friendlyQueue.Add, 1000, out _, out _, out _) ||
                friendlyQueue.Count != 0)
                throw new InvalidOperationException("урон от town NPC не должен применяться");

            var deathQueue = new List<object>();
            var dyingCombat = new BodyCombat();
            dyingCombat.UpdateHealth(5, 50);
            if (!dyingCombat.TryHurt([syntheticNpc with { Damage = 10 }], 0, 0,
                    PlayerBody.BoxWidth, PlayerBody.BoxHeight, 0, 7, deathQueue.Add,
                    2000, out int fatalDamage, out _, out _) ||
                fatalDamage != 10 ||
                !dyingCombat.Dead ||
                deathQueue.Count(packet => packet is PlayerDeathV2) != 1 ||
                !dyingCombat.RespawnDue(5000))
                throw new InvalidOperationException("смерть от NPC должна отправить PlayerDeathV2 и ожидать респаун");
            dyingCombat.Respawn(new SpawnPlayer
            {
                Position = new Point16(20, 10),
                Team = 0,
                Context = PlayerSpawnContext.ReviveFromDeath,
            }, deathQueue.Add);
            if (dyingCombat.Dead || dyingCombat.StatLife != dyingCombat.StatLifeMax ||
                deathQueue.Count(packet => packet is SpawnPlayer) != 1)
                throw new InvalidOperationException("респаун не восстановил здоровье или не отправил SpawnPlayer");
            packetSerializer.Serialize((PlayerDeathV2)deathQueue.Single(packet => packet is PlayerDeathV2));

            var offline = new ProtocolConnection();
            offline.Dispose();
            var walker = new BotSession(offline, new BotOptions { Name = "selftest" }, "selftest");
            if (!walker.SelftestWalk())
                throw new InvalidOperationException("тело не дошло само по ровной земле");

            Console.WriteLine("BotClient selftest: проход — bury=yes flat=yes lava-barrier=no order-mine=yes npc-full-hp=yes server-npc-metadata=yes unknown-floor=no-support knockback=yes hurt=immune friendly=ignored death=respawn");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"BotClient selftest: ошибка — {ex}");
            return 1;
        }
    }

    /// Примечание.
    /// Разбор CLI: поддерживаются и флаги (--host, --port, --name, --password, --server-password, --brain-url),
    /// и позиционные аргументы в порядке host port name password brainUrl.
    /// Примечание.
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

    /// Примечание.Стабильный UUID устройства для аккаунта: одинаковый между перезапусками тела.</summary>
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

/// Примечание.
/// Сессия тела: рукопожатие как у обычного клиента, приём секций мира и лог позиции.
/// Примечание.
internal sealed class BotSession
{
    private readonly ProtocolConnection _conn;
    private readonly BotOptions _opt;
    private readonly string _uuid;
    private readonly TileGrid _grid = new();
    private readonly PlayerBody _body;
    private readonly BodyCombat _bodyCombat = new();
    private readonly PathExecutor _exec = new();
    private readonly WorldActions _worldActions;
    private readonly CombatActions _combatActions;
    private HttpClient? _brain;
    private Timer? _brainTimer;
    private Timer? _telemetryTimer;
    private int _brainPolling;
    private int _telemetrySending;
    private bool _tileFlagsLoaded;
    private long _lastOrderSeq = -1;
    private string _lastTelState = "";
    private string _lastTelAction = "";
    private bool _lastTelDone;
    private long _lastTelSeq = -1;
    private int _lastTelX = int.MinValue;
    private int _lastTelY = int.MinValue;
    private string _activeOrderKind = "idle";
    private string _activeOrderArg = "";
    private int _activeOrderX;
    private int _activeOrderY;
    private byte _activePickPower = 35;
    private int _activePickAnimation = 15;
    private bool _activeOrderDone = true;
    private bool _activeOrderHasTtl;
    private long _activeOrderExpiresAtMs;
    private string _activeOrderTerminalState = "done";
    private long _activeActionStartedMs;
    private long _idleSinceMs;
    private long _nextIdleActionMs;
    private long _idleActionUntilMs;
    private int _idleDirection;
    private string _pendingChatText = "";
    private long _pendingChatAtMs;
    private long _greetingAtMs;
    private bool _greetingSent;
    private readonly object _stateLock = new();

    private byte _slot;
    private bool _slotKnown;
    private bool _spawned;
    private bool _playing;
    private bool _kicked;
    private int _loadedSections;
    private volatile bool _stopRequested;
    private int _timerErrorLogged;
    private bool _physicsActive;
    private int _defense = 0;
    private Vector2 _spawnPosition;
    private int _spawnTileX;
    private int _spawnTileY;
    private long _startPlayingAtMs;
    private long _lastTileRequestAtMs;
    private long _lastOrderReceivedAtMs;
    private long _lastNoOrdersLogAtMs;
    private long _lastBrainPollErrorAtMs;
    private long _lastNpcMetadataPollErrorAtMs;
    private int _lastAuthoritativeNpcCount = -1;
    private string _lastLoggedState = "";
    private bool _noOrdersLogged;
    private bool _spawnLogged;
    private readonly Dictionary<short, (Vector2 Position, short ItemType, short Stack, byte Prefix)> _droppedItems = new();
    private readonly Dictionary<int, NpcCombatant> _npcSnapshots = new();
    private readonly Dictionary<int, long> _npcSeenAtMs = new();
    private readonly HashSet<short> _unknownNpcTypesLogged = new();

    private readonly record struct FightOrderArgs(
        int NpcSlot, short NpcType, byte WeaponSlot, short WeaponDamage,
        float Knockback, int UseAnimation, int Crit, int Defense,
        int NpcDamage, int NpcWidth, int NpcHeight);

    private Thread? _tickThread;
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
        _body = new PlayerBody(_grid);
        _worldActions = new WorldActions(packet =>
        {
            Send((INetPacket)packet);
            return true;
        }, () =>
        {
            lock (_stateLock) return _slotKnown ? _slot : (byte)0;
        });
        _combatActions = new CombatActions(packet =>
        {
            Send((INetPacket)packet);
            return true;
        }, () =>
        {
            lock (_stateLock) return _slotKnown ? _slot : (byte)0;
        });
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
        _lastOrderReceivedAtMs = Environment.TickCount64;
        _tickThread = new Thread(TickLoop)
        {
            IsBackground = true,
            Name = "BotTick60",
        };
        _tickThread.Start();
        _heartbeatTimer = new Timer(_ => SafeTick(TickSecond), null, 1000, 1000);
        _brain = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
        _brainTimer = new Timer(_ => SafeTick(PollBrain), null, 200, 200);
        // Телеметрия уходит отдельным worker timer: HTTP не должен блокировать физику 60 Гц.
        _telemetryTimer = new Timer(_ => SafeTick(MaybeTelemetry), null, 250, 250);
    }

    private void StopTimers()
    {
        _stopRequested = true;
        try { _brainTimer?.Dispose(); } catch { }
        _brainTimer = null;
        try { _telemetryTimer?.Dispose(); } catch { }
        _telemetryTimer = null;
        try { _heartbeatTimer?.Dispose(); } catch { }
        _heartbeatTimer = null;
        try { _conn.Dispose(); } catch { }
        try { _tickThread?.Join(2000); } catch { }
        _tickThread = null;
        try { _brain?.Dispose(); } catch { }
        _brain = null;
    }

    /// <summary>Цикл физики и отправки PlayerControls на 60 Гц (шаг 1/60 с).</summary>
    private void TickLoop()
    {
        long frequency = Stopwatch.Frequency;
        double stepTicks = frequency / 60.0;
        double next = Stopwatch.GetTimestamp();

        while (!_stopRequested)
        {
            long now = Stopwatch.GetTimestamp();
            if (now < next)
            {
                double waitMs = (next - now) * 1000.0 / frequency;
                if (waitMs >= 1.0) Thread.Sleep((int)waitMs);
                else Thread.Sleep(0);
                continue;
            }

            next += stepTicks;
            if (now - next > stepTicks * 6.0) next = now; // не копим пачку тиков после паузы
            SafeTick(TickControl);
        }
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

    internal bool SelftestWalk()
    {
        _grid.SetWorldSize(60, 40);
        // SelftestWalk моделирует полностью загруженную тестовую секцию.
        for (int x = 0; x < 60; x++)
            for (int y = 0; y < 40; y++)
                _grid.SetTile(x, y, default);

        for (int x = 0; x < 60; x++)
            for (int y = 20; y < 30; y++)
                _grid.SetTile(x, y, new TileData { HasTile = true, Type = 1 });
        _body.PlaceAt(new Vector2(5 * 16 - 2, 20 * 16 - PlayerBody.BoxHeight));
        _spawned = true;
        _physicsActive = true;
        var target = new Microsoft.Xna.Framework.Point(20, 18);
        _exec.SetPath(PathFinder.FindPath(_grid, CurrentTile(), target), target);
        for (int i = 0; i < 600 && _exec.State != "arrived"; i++)
            TickControl();
        Console.WriteLine($"walk: x={_body.Center.X / 16f:0.0} state={_exec.State}");
        return _exec.State == "arrived" && _body.Center.X > 17 * 16;
    }

    /// <summary>Раз в секунду: лог своей позиции и состояния тела.</summary>
    private void TickSecond()
    {
        Vector2 position;
        Vector2 velocity;
        bool spawned;
        bool grounded;
        bool physicsActive;
        bool slotKnown;
        bool playing;
        byte slot;
        int sections;
        bool requestWorldData;
        int requestX;
        int requestY;
        long nowMs = Environment.TickCount64;
        lock (_stateLock)
        {
            position = _body.Position;
            velocity = _body.Velocity;
            spawned = _spawned;
            grounded = _body.Grounded;
            physicsActive = _physicsActive;
            slotKnown = _slotKnown;
            playing = _playing;
            slot = _slot;
            sections = _loadedSections;

            int requestCenterX = (int)Math.Floor((_body.Center.X) / 16f);
            int requestCenterY = (int)Math.Floor((_body.Center.Y) / 16f);

            // Сначала просим секцию с активной целью, затем первую незагруженную
            // клетку полного AABB тела (20x42), включая соседние столбцы.
            requestX = requestCenterX;
            requestY = requestCenterY;
            bool missing = false;

            if (!_activeOrderDone && _exec.State == "failed")
            {
                // Цель уже может быть загружена, но A* встретил неизвестные клетки
                // по пути. Запрашиваем следующую незагруженную точку вдоль коридора.
                if (_grid.TryFindUnloadedNearSegment(
                    requestCenterX, requestCenterY, _activeOrderX, _activeOrderY,
                    out int pathTileX, out int pathTileY))
                {
                    requestX = pathTileX;
                    requestY = pathTileY;
                    missing = true;
                }
                else
                {
                    CompleteActiveOrder("failed");
                }
            }

            if (!missing && !_activeOrderDone && !_grid.IsLoadedAt(_activeOrderX, _activeOrderY))
            {
                requestX = _activeOrderX;
                requestY = _activeOrderY;
                missing = true;
            }

            if (!missing)
            {
                int minBodyX = (int)Math.Floor(_body.Position.X / 16f);
                int maxBodyX = (int)Math.Floor((_body.Position.X + PlayerBody.BoxWidth - 1f) / 16f);
                int minBodyY = (int)Math.Floor(_body.Position.Y / 16f);
                int maxBodyY = (int)Math.Floor((_body.Position.Y + PlayerBody.BoxHeight - 1f) / 16f);

                for (int ty = minBodyY; ty <= maxBodyY && !missing; ty++)
                {
                    for (int tx = minBodyX; tx <= maxBodyX; tx++)
                    {
                        if (_grid.IsLoadedAt(tx, ty)) continue;
                        requestX = tx;
                        requestY = ty;
                        missing = true;
                        break;
                    }
                }
            }
            requestWorldData = _playing && _spawned && missing &&
                               nowMs - _lastTileRequestAtMs >= 1500;
            if (requestWorldData) _lastTileRequestAtMs = nowMs;
        }

        if (requestWorldData)
        {
            Program.Log($"[grid] request section around ({requestX},{requestY}); loaded-sections={sections}");
            Send(new RequestTileData { Position = new Point(requestX, requestY), Team = 0 });
        }

        if (!spawned)
        {
            Program.Log($"[pos] name='{_opt.Name}' slot={(slotKnown ? slot.ToString(CultureInfo.InvariantCulture) : "-")} " +
                        $"ожидание данных мира sections={sections} playing={playing}");
            return;
        }

        int centerX = (int)Math.Floor((position.X + PlayerBody.BoxWidth / 2f) / 16f);
        int centerY = (int)Math.Floor((position.Y + PlayerBody.BoxHeight / 2f) / 16f);
        Program.Log($"[pos] name='{_opt.Name}' slot={slot} px=({position.X:0.0},{position.Y:0.0}) " +
                    $"vel=({velocity.X:0.00},{velocity.Y:0.00}) grounded={grounded} physics={physicsActive} " +
                    $"tile=({centerX},{centerY}) sections={sections} playing={playing}");
    }

    /// <summary>Один тик 60 Гц: физика тела, открытие двери при необходимости, отправка PlayerControls.</summary>
    private void TickControl()
    {
        ChangeDoor? doorRequest = null;
        PlayerControls packet;
        lock (_stateLock)
        {
            if (!_spawned) return;

            if (_bodyCombat.Dead)
            {
                _exec.Clear();
                _activeOrderDone = true;
                _body.ClearControls();
                long nowMs = Environment.TickCount64;
                if (_bodyCombat.RespawnDue(nowMs))
                {
                    _body.PlaceAt(_spawnPosition);
                    _physicsActive = true;
                    _bodyCombat.Respawn(new SpawnPlayer
                    {
                        Position = new Point16((short)_spawnTileX, (short)_spawnTileY),
                        Team = 0,
                        Context = PlayerSpawnContext.ReviveFromDeath,
                    }, packet => Send((INetPacket)packet));
                    Program.Log($"[respawn] tile=({_spawnTileX},{_spawnTileY}) hp={_bodyCombat.StatLife}/{_bodyCombat.StatLifeMax}");
                }
            }
            else if (!_physicsActive)
            {
                int cx = (int)Math.Floor((_body.Position.X + PlayerBody.BoxWidth / 2f) / 16f);
                int footTy = (int)Math.Floor((_body.Position.Y + PlayerBody.BoxHeight + 1f) / 16f);
                int headTy = (int)Math.Floor((_body.Position.Y + 1f) / 16f);
                if (_grid.IsLoadedAt(cx, footTy) && _grid.IsLoadedAt(cx, headTy))
                    _physicsActive = true;
            }

            if (_physicsActive && !_bodyCombat.Dead)
            {
                _exec.Tick(_body);
                TickActiveOrder();
                TickIdleMicroAction();
                TickPendingChat();
                _body.Tick(Environment.TickCount64);
                doorRequest = _body.TakePendingDoor();

                long combatNowMs = Environment.TickCount64;
                var currentNpcs = _npcSnapshots
                    .Where(pair => _npcSeenAtMs.TryGetValue(pair.Key, out long seenAt) &&
                                   combatNowMs - seenAt < 3000)
                    .Select(pair => pair.Value)
                    .ToArray();
                if (_bodyCombat.TryHurt(currentNpcs, _body.Position.X, _body.Position.Y,
                    PlayerBody.BoxWidth, PlayerBody.BoxHeight, _defense, _slot,
                    outgoing => Send((INetPacket)outgoing), combatNowMs,
                    out int damage, out int hitDirection, out short npcType))
                {
                    int knockbackDirection = hitDirection == 0 ? -1 : 1;
                    float knockback = Math.Clamp(3.0f + damage * 0.05f, 3.0f, 5.5f);
                    _body.ApplyKnockback(knockbackDirection * knockback, -2.5f);
                    Program.Log($"[hurt] dmg={damage} hp={_bodyCombat.StatLife} knockback=({_body.Velocity.X:0.0},{_body.Velocity.Y:0.0})");
                    if (_bodyCombat.Dead)
                    {
                        _physicsActive = false;
                        _exec.Clear();
                        _activeOrderDone = true;
                        Program.Log($"[death] npc={npcType} dmg={damage}");
                    }
                }
            }
            _worldActions.Tick(Environment.TickCount64);

            packet = BuildControlsPacketLocked(_physicsActive);
        }

        if (doorRequest.HasValue)
        {
            ChangeDoor request = doorRequest.Value;
            Program.Log($"[door] открытие {request.ChangeType} в ({request.Position.X},{request.Position.Y}) dir={request.Direction}");
            Send(request);
        }
        Send(packet);
    }

    private void PollBrain()
    {
        if (Interlocked.CompareExchange(ref _brainPolling, 1, 0) != 0)
            return;

        try
        {
            PollBrainCore();
        }
        catch (Exception ex)
        {
            long now = Environment.TickCount64;
            if (now - _lastBrainPollErrorAtMs >= 5000)
            {
                _lastBrainPollErrorAtMs = now;
                Program.Log($"[brain-poll] {ex}");
            }
        }
        finally
        {
            Volatile.Write(ref _brainPolling, 0);
        }
    }

    private void PollBrainCore()
    {
        if (_brain == null) return;
        if (!_tileFlagsLoaded) LoadServerTileFlags();
        if (!_spawned) return;
        PollSay();
        PollNpcMetadata();
        var url = $"{_opt.BrainUrl.TrimEnd('/')}/order?name={Uri.EscapeDataString(_opt.Name)}";
        using var doc = System.Text.Json.JsonDocument.Parse(_brain.GetStringAsync(url).GetAwaiter().GetResult());
        BrainOrderEnvelope order = OrderDispatcher.ParseOrder(doc.RootElement);
        long seq = order.Seq;
        string kind = order.Kind;
        int x = order.X;
        int y = order.Y;
        string arg = order.Arg;
        bool hasTtl = order.HasTtl;
        int ttlTicks = order.TtlTicks;
        long nowMs = Environment.TickCount64;
        long expiresAtMs = hasTtl
            ? nowMs + (long)Math.Ceiling(ttlTicks * (1000.0 / 60.0))
            : 0;
        bool noOrdersWarning = false;
        lock (_stateLock)
        {
            if (seq > _lastOrderSeq && seq > 0 && kind is not ("idle" or "stop"))
            {
                _lastOrderReceivedAtMs = nowMs;
                _noOrdersLogged = false;
            }
            else if (!_noOrdersLogged && nowMs - _lastOrderReceivedAtMs >= 10_000 &&
                     nowMs - _lastNoOrdersLogAtMs >= 10_000)
            {
                _lastNoOrdersLogAtMs = nowMs;
                _noOrdersLogged = true;
                noOrdersWarning = true;
            }
        }
        if (noOrdersWarning)
            Program.Log("[brain] no orders 10s");
        lock (_stateLock)
        {
            if (seq < _lastOrderSeq) return;
            if (seq == _lastOrderSeq)
            {
                if (kind != _activeOrderKind) return;

                // ttlTicks от сервера — оставшееся время, поэтому deadline обновляется
                // по ответу сервера, а не бесконечно сдвигается локальным polling.
                if (hasTtl)
                {
                    _activeOrderHasTtl = true;
                    _activeOrderExpiresAtMs = expiresAtMs;
                }

                if (x == _activeOrderX && y == _activeOrderY && arg == _activeOrderArg)
                    return;

                _activeOrderX = x;
                _activeOrderY = y;
                _activeOrderArg = arg;
                if (OrderDispatcher.IsMine(kind) && !ApplyGatherArguments(arg))
                {
                    CompleteActiveOrder("failed");
                    Program.Log($"[order] seq={seq} gather rejected: no valid matching tool");
                    return;
                }
                var updatedTarget = new Microsoft.Xna.Framework.Point(x, y);
                if (_exec.State == "failed")
                    SetOrderPath(kind, updatedTarget);
                else
                    _exec.UpdateTarget(updatedTarget);
                return;
            }
            _lastOrderSeq = seq;
            _activeOrderKind = kind;
            _activeOrderX = x;
            _activeOrderY = y;
            _activeOrderArg = arg;
            _activeOrderDone = false;
            _activeOrderHasTtl = hasTtl;
            _activeOrderExpiresAtMs = expiresAtMs;
            _activeOrderTerminalState = "done";
            _activeActionStartedMs = 0;
            _activePickPower = 35;
            _activePickAnimation = 15;
            _worldActions.SelectSlot(0);
            bool gatherArgsValid = !OrderDispatcher.IsMine(kind) ||
                                   ApplyGatherArguments(_activeOrderArg);

            var target = new Microsoft.Xna.Framework.Point(_activeOrderX, _activeOrderY);
            switch (kind)
            {
                case "goto":
                case "explore":
                case "mine":
                case "gather":
                    if (!gatherArgsValid)
                    {
                        CompleteActiveOrder("failed");
                        Program.Log($"[order] seq={seq} gather rejected: no valid matching tool");
                    }
                    else
                    {
                        SetOrderPath(kind, target);
                    }
                    break;
                case "attack":
                case "fight":
                    if (!TryParseFightOrder(_activeOrderArg, out var fightOrder))
                    {
                        CompleteActiveOrder("failed");
                        Program.Log($"[combat] invalid fight order seq={seq}");
                        break;
                    }
                    _worldActions.SelectSlot(fightOrder.WeaponSlot);
                    _defense = fightOrder.Defense;
                    SetOrderPath(kind, target);
                    break;
                case "build":
                case "chest":
                case "item":
                    SetOrderPath(kind, target);
                    break;
                case "rest":
                    _exec.Clear();
                    _body.ClearControls();
                    if (_activeOrderArg is not ("night" or "retreat" or "afk"))
                        CompleteActiveOrder("failed");
                    break;
                case "craft":
                    // Hybrid craft выполняется серверным CraftHandler. Не подтверждаем
                    // неизвестную клиентскую операцию как успешную.
                    _exec.Clear();
                    _body.ClearControls();
                    CompleteActiveOrder("failed");
                    break;
                case "idle":
                case "stop":
                    _exec.Clear();
                    _body.ClearControls();
                    CompleteActiveOrder();
                    break;
                case "say":
                    _exec.Clear();
                    _body.ClearControls();
                    break;
                default:
                    _exec.Clear();
                    _body.ClearControls();
                    CompleteActiveOrder("failed");
                    break;
            }
            Program.Log($"[order] seq={seq} kind={kind} target=({x},{y}) arg='{_activeOrderArg}'");

            if (kind == "say")
            {
                if (_activeOrderArg.Length > 0)
                {
                    _pendingChatText = _activeOrderArg;
                    _pendingChatAtMs = Environment.TickCount64 + Random.Shared.Next(700, 2501);
                }
                CompleteActiveOrder();
            }
        }
    }

    private static bool TryParseFightOrder(string arg, out FightOrderArgs fight)
    {
        fight = default;
        string[] parts = (arg ?? "").Split(',', StringSplitOptions.TrimEntries);
        if (parts.Length < 11 ||
            !int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int npcSlot) ||
            !short.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out short npcType) ||
            !byte.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out byte weaponSlot) ||
            weaponSlot > 9 ||
            !short.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out short weaponDamage) ||
            weaponDamage <= 0 ||
            !float.TryParse(parts[4], NumberStyles.Float, CultureInfo.InvariantCulture, out float knockback) ||
            !int.TryParse(parts[5], NumberStyles.Integer, CultureInfo.InvariantCulture, out int useAnimation) ||
            !int.TryParse(parts[6], NumberStyles.Integer, CultureInfo.InvariantCulture, out int crit) ||
            !int.TryParse(parts[7], NumberStyles.Integer, CultureInfo.InvariantCulture, out int defense) ||
            !int.TryParse(parts[8], NumberStyles.Integer, CultureInfo.InvariantCulture, out int npcDamage) ||
            !int.TryParse(parts[9], NumberStyles.Integer, CultureInfo.InvariantCulture, out int npcWidth) ||
            !int.TryParse(parts[10], NumberStyles.Integer, CultureInfo.InvariantCulture, out int npcHeight))
            return false;

        if (!float.IsFinite(knockback) || knockback < 0f || knockback > 100f ||
            useAnimation is < 1 or > 300 || crit is < 0 or > 100 ||
            defense is < 0 or > 500 || npcDamage < 0 ||
            npcWidth is < 1 or > 1000 || npcHeight is < 1 or > 1000)
            return false;

        fight = new FightOrderArgs(
            npcSlot, npcType, weaponSlot, weaponDamage, knockback,
            useAnimation, crit, defense, npcDamage, npcWidth, npcHeight);
        return true;
    }

    private bool ApplyGatherArguments(string arg)
    {
        var gatherArgs = (arg ?? "").Split('|', StringSplitOptions.TrimEntries);
        if (gatherArgs.Length < 4 ||
            !byte.TryParse(gatherArgs[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out byte pickPower) ||
            pickPower == 0 ||
            !int.TryParse(gatherArgs[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int animation) ||
            animation is < 1 or > 300 ||
            !byte.TryParse(gatherArgs[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out byte toolSlot) ||
            toolSlot > 9)
            return false;

        _activePickPower = pickPower;
        _activePickAnimation = animation;
        _worldActions.SelectSlot(toolSlot);
        return true;
    }

    private void SetOrderPath(string kind, Microsoft.Xna.Framework.Point target)
    {
        if (kind is "goto" or "explore")
            _exec.SetPath(PathFinder.FindPath(_grid, CurrentTile(), target), target);
        else
            _exec.SetPath(OrderDispatcher.FindActionPath(_grid, CurrentTile(), _body.Center, target), target);
    }

    private void LoadServerTileFlags()
    {
        if (_brain == null) return;

        string url = $"{_opt.BrainUrl.TrimEnd('/')}/tilemeta";
        string json = _brain.GetStringAsync(url).GetAwaiter().GetResult();
        var metadata = System.Text.Json.JsonSerializer.Deserialize<BrainTileMetadataEnvelope>(json)
            ?? throw new InvalidDataException("tile metadata response is empty");

        if (metadata.ContractVersion != BrainContract.CurrentVersion)
            throw new InvalidDataException($"unsupported tile metadata version {metadata.ContractVersion}");
        if (metadata.Count is < 1 or > ushort.MaxValue + 1 ||
            metadata.Solid == null || metadata.SolidTop == null ||
            metadata.Rope == null || metadata.ClosedDoors == null ||
            metadata.Solid.Length != metadata.Count ||
            metadata.SolidTop.Length != metadata.Count ||
            metadata.Rope.Length != metadata.Count ||
            metadata.ClosedDoors.Length != metadata.Count)
            throw new InvalidDataException("tile metadata arrays have invalid dimensions");

        TileGrid.ConfigureRuntimeTileTables(
            metadata.Solid, metadata.SolidTop, metadata.Rope, metadata.ClosedDoors);
        _tileFlagsLoaded = true;
        Program.Log($"[world] runtime tile flags loaded count={metadata.Count}");
    }

    /// <summary>Use server-authoritative NPC hitboxes and damage instead of a partial local NPC type catalogue.</summary>
    private void PollNpcMetadata()
    {
        if (_brain == null) return;

        try
        {
            string url = $"{_opt.BrainUrl.TrimEnd('/')}/npcmeta";
            string json = _brain.GetStringAsync(url).GetAwaiter().GetResult();
            var metadata = System.Text.Json.JsonSerializer.Deserialize<BrainNpcMetadataEnvelope>(json)
                ?? throw new InvalidDataException("NPC metadata response is empty");

            if (metadata.ContractVersion != BrainContract.CurrentVersion ||
                metadata.Npcs == null || metadata.Npcs.Length > 2048)
                throw new InvalidDataException("NPC metadata contract or dimensions are invalid");

            var parsed = new Dictionary<int, BrainNpcMetadata>();
            foreach (var npc in metadata.Npcs)
            {
                if (npc == null || npc.Slot is < 0 or > byte.MaxValue ||
                    npc.Type is < short.MinValue or > short.MaxValue ||
                    !float.IsFinite(npc.X) || !float.IsFinite(npc.Y) ||
                    npc.Width is < 1 or > 2048 || npc.Height is < 1 or > 2048 ||
                    npc.Damage is < 1 or > short.MaxValue || npc.Life <= 0)
                    continue;

                parsed[npc.Slot] = npc;
            }

            long nowMs = Environment.TickCount64;
            lock (_stateLock)
            {
                var next = new Dictionary<int, NpcCombatant>(parsed.Count);
                foreach (var pair in parsed)
                {
                    var npc = pair.Value;
                    short type = (short)npc.Type;
                    byte generation = _npcSnapshots.TryGetValue(pair.Key, out NpcCombatant previous) &&
                                      previous.Type == type
                        ? previous.Generation
                        : (byte)0;

                    next[pair.Key] = new NpcCombatant(
                        (short)pair.Key, type, generation,
                        new Vector2(npc.X, npc.Y), npc.Life, npc.Damage,
                        1f, npc.Width, npc.Height);
                }

                _npcSnapshots.Clear();
                _npcSeenAtMs.Clear();
                foreach (var pair in next)
                {
                    _npcSnapshots[pair.Key] = pair.Value;
                    _npcSeenAtMs[pair.Key] = nowMs;
                }
            }

            if (_lastAuthoritativeNpcCount != parsed.Count)
            {
                _lastAuthoritativeNpcCount = parsed.Count;
                Program.Log($"[combat] authoritative NPC metadata: {parsed.Count} hostile NPC(s)");
            }
        }
        catch (Exception ex)
        {
            long nowMs = Environment.TickCount64;
            if (nowMs - _lastNpcMetadataPollErrorAtMs >= 5000)
            {
                _lastNpcMetadataPollErrorAtMs = nowMs;
                Program.Log($"[combat] server NPC metadata unavailable: {ex.GetType().Name}: {ex.Message}");
            }
        }
    }

    private void PollSay()
    {
        if (_brain == null) return;
        var url = $"{_opt.BrainUrl.TrimEnd('/')}/say?name={Uri.EscapeDataString(_opt.Name)}";
        using var doc = System.Text.Json.JsonDocument.Parse(_brain.GetStringAsync(url).GetAwaiter().GetResult());
        string text = doc.RootElement.TryGetProperty("text", out var value) ? value.GetString() ?? "" : "";
        if (string.IsNullOrWhiteSpace(text)) return;
        Program.Log($"[order] say text='{text}'");
        lock (_stateLock)
        {
            _pendingChatText = text;
            _pendingChatAtMs = Environment.TickCount64 + Random.Shared.Next(700, 2501);
        }
    }

    private Microsoft.Xna.Framework.Point CurrentTile()
        => new((int)Math.Floor(_body.Center.X / 16f), (int)Math.Floor(_body.Center.Y / 16f));

    private void TickActiveOrder()
    {
        if (_activeOrderDone) return;

        long nowMs = Environment.TickCount64;
        if (_activeOrderHasTtl && nowMs >= _activeOrderExpiresAtMs)
        {
            CompleteActiveOrder("expired");
            return;
        }

        if (_exec.State == "failed")
        {
            // TickSecond либо запросит недостающие клетки вдоль маршрута,
            // либо завершит приказ failure, когда проверенная область полностью загружена.
            return;
        }

        if (_activeOrderKind is "goto" or "explore")
        {
            if (_exec.State == "arrived") CompleteActiveOrder();
            return;
        }

        if (_activeOrderKind == "rest")
        {
            // Ночная пауза остаётся активной, пока сервер продлевает TTL до рассвета.
            _body.ClearControls();
            return;
        }

        if (_exec.State is "moving" or "idle") return;

        var target = new Microsoft.Xna.Framework.Point(_activeOrderX, _activeOrderY);
        switch (_activeOrderKind)
        {
            case "mine":
            case "gather":
                if (OrderDispatcher.TickMine(_grid, _exec, _worldActions, target,
                    _activePickPower, _activePickAnimation, ref _activeActionStartedMs, Environment.TickCount64))
                {
                    _activeOrderDone = true;
                    _exec.Clear();
                    return;
                }
                _worldActions.Mine(target, _activePickPower, _activePickAnimation);
                break;
            case "build":
                if (_grid.IsActiveAt(target.X, target.Y))
                {
                    _activeOrderDone = true;
                    _exec.Clear();
                    return;
                }
                if (short.TryParse(_activeOrderArg, out short tileType))
                    _worldActions.PlaceTile(_body.Center, target, tileType, 0);
                break;
            case "chest":
                _worldActions.OpenChest(target);
                _activeOrderDone = true;
                break;
            case "item":
                if (!_activeOrderArg.StartsWith("pickup", StringComparison.OrdinalIgnoreCase))
                {
                    // Не подменять неизвестную операцию выбросом фиктивного Dirt.
                    CompleteActiveOrder("failed");
                    break;
                }
                (short slot, Vector2 position, short type, short stack, byte prefix) nearest = (-1, default, 0, 0, 0);
                float bestDistance = 7f * 16f;
                foreach (var pair in _droppedItems)
                {
                    float distance = Vector2.Distance(_body.Center, pair.Value.Position);
                    if (distance <= bestDistance)
                    {
                        bestDistance = distance;
                        nearest = (pair.Key, pair.Value.Position, pair.Value.ItemType, pair.Value.Stack, pair.Value.Prefix);
                    }
                }
                if (nearest.slot >= 0)
                {
                    _worldActions.Pickup(_body.Center, nearest.position, nearest.slot, nearest.type, nearest.stack, nearest.prefix);
                    CompleteActiveOrder();
                }
                else
                {
                    if (_activeActionStartedMs == 0) _activeActionStartedMs = nowMs;
                    else if (nowMs - _activeActionStartedMs >= 5000)
                        CompleteActiveOrder("failed");
                }
                break;
            case "craft":
                CompleteActiveOrder("failed");
                break;
            case "fight":
            case "attack":
                if (!TryParseFightOrder(_activeOrderArg, out FightOrderArgs fightOrder))
                {
                    CompleteActiveOrder("failed");
                    break;
                }

                int npcSlot = fightOrder.NpcSlot;
                long now = Environment.TickCount64;
                if (_npcSnapshots.TryGetValue(npcSlot, out NpcCombatant npcSnapshot))
                {
                    // Slot может быть повторно использован после смерти NPC.
                    // Не продолжаем атаку, если серверный слот теперь занят другим типом.
                    if (npcSnapshot.Type != fightOrder.NpcType)
                    {
                        CompleteActiveOrder("failed");
                        break;
                    }

                    // Для выбранной цели берём damage/size из точного NPC instance на сервере,
                    // а не из неполного клиентского каталога типов.
                    if (fightOrder.NpcDamage > 0 && fightOrder.NpcWidth > 0 && fightOrder.NpcHeight > 0)
                    {
                        npcSnapshot = npcSnapshot with
                        {
                            Damage = fightOrder.NpcDamage,
                            Width = fightOrder.NpcWidth,
                            Height = fightOrder.NpcHeight,
                        };
                        _npcSnapshots[npcSlot] = npcSnapshot;
                    }

                    Vector2 npcPosition = npcSnapshot.Position;
                    if (_activeActionStartedMs == 0) _activeActionStartedMs = now;
                    if (!_npcSeenAtMs.TryGetValue(npcSlot, out long seenAt) || now - seenAt >= 3000)
                    {
                        CompleteActiveOrder();
                        break;
                    }
                    if (Vector2.Distance(npcPosition, _body.Center) <= 64f)
                    {
                        _combatActions.Strike(npcSlot, fightOrder.WeaponDamage, fightOrder.Knockback,
                            Random.Shared.Next(100) < fightOrder.Crit, npcPosition, _body.Center,
                            fightOrder.UseAnimation, npcSnapshot.Generation);
                    }
                }
                else if (_activeActionStartedMs == 0)
                    _activeActionStartedMs = now;
                else if (now - _activeActionStartedMs >= 3000)
                    CompleteActiveOrder();
                break;
        }
    }

    private void CompleteActiveOrder(string terminalState = "done")
    {
        _activeOrderDone = true;
        _activeOrderTerminalState = terminalState;
        _exec.Clear();
        _body.ClearControls();
    }

    private void TickPendingChat()
    {
        long now = Environment.TickCount64;
        if (!_greetingSent)
        {
            if (_greetingAtMs != 0 && now >= _greetingAtMs)
            {
                string[] greetings = ["Привет!", "Приветствую!", "Здравствуй!"];
                SendChat(greetings[Random.Shared.Next(greetings.Length)]);
                _greetingSent = true;
            }
        }
        if (_pendingChatAtMs == 0 || now < _pendingChatAtMs) return;
        SendChat(_pendingChatText);
        _pendingChatText = "";
        _pendingChatAtMs = 0;
    }

    private void SendChat(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        Send(new TrProtocol.NetPackets.Modules.NetTextModule
        {
            IsServerSide = false,
            TextC2S = new TrProtocol.NetPackets.Modules.TextC2S { Command = "", Text = text },
        });
    }

    private void TickIdleMicroAction()
    {
        long now = Environment.TickCount64;
        if (!_activeOrderDone)
        {
            _idleSinceMs = 0;
            _idleActionUntilMs = 0;
            return;
        }
        if (_exec.State != "idle")
        {
            _idleSinceMs = 0;
            _idleActionUntilMs = 0;
            return;
        }
        if (_idleSinceMs == 0) _idleSinceMs = now;
        if (now - _idleSinceMs < 30_000) return;

        if (now < _idleActionUntilMs)
        {
            _body.ControlLeft = _idleDirection < 0;
            _body.ControlRight = _idleDirection > 0;
            return;
        }

        _body.ClearControls();
        if (now < _nextIdleActionMs) return;
        _idleDirection = Random.Shared.Next(2) == 0 ? -1 : 1;
        _body.FacingRight = _idleDirection > 0;
        _idleActionUntilMs = now + Random.Shared.Next(450, 850);
        _nextIdleActionMs = now + Random.Shared.Next(20_000, 60_001);
    }

    private void MaybeTelemetry()
    {
        if (_brain == null || Interlocked.CompareExchange(ref _telemetrySending, 1, 0) != 0)
            return;

        try
        {
            string state;
            string action;
            bool done;
            long seq;
            int tx, ty;
            lock (_stateLock)
            {
                done = _activeOrderDone;
                state = done ? _activeOrderTerminalState : _exec.State;
                action = OrderDispatcher.TelemetryAction(_activeOrderKind, state, done);
                if (!done && state == "arrived" && action != "idle") state = "acting";
                seq = _lastOrderSeq;
                tx = (int)Math.Floor(_body.Center.X / 16f);
                ty = (int)Math.Floor(_body.Center.Y / 16f);
            }

            if (state != _lastLoggedState)
            {
                _lastLoggedState = state;
                Program.Log($"[state] {state}");
            }

            if (state == _lastTelState && action == _lastTelAction && done == _lastTelDone &&
                seq == _lastTelSeq && tx == _lastTelX && ty == _lastTelY)
                return;

            var json = OrderDispatcher.FormatTelemetry(_opt.Name, seq, state, action, done, tx, ty);
            using var response = _brain.PostAsync(
                $"{_opt.BrainUrl.TrimEnd('/')}/telemetry",
                new StringContent(json, System.Text.Encoding.UTF8, "application/json"))
                .GetAwaiter().GetResult();

            if (!response.IsSuccessStatusCode)
                return;

            // Кэш обновляется только после успешного POST: при HTTP-сбое тот же payload
            // будет повторён на следующем timer tick.
            _lastTelState = state;
            _lastTelAction = action;
            _lastTelDone = done;
            _lastTelSeq = seq;
            _lastTelX = tx;
            _lastTelY = ty;
            Program.Log($"[tel] seq={seq} state={state} action={action} done={done} tile=({tx},{ty})");
        }
        catch (Exception ex)
        {
            long now = Environment.TickCount64;
            if (now - _lastBrainPollErrorAtMs >= 5000)
            {
                _lastBrainPollErrorAtMs = now;
                Program.Log($"[tel] send failed: {ex.Message}");
            }
        }
        finally
        {
            Volatile.Write(ref _telemetrySending, 0);
        }
    }

    private PlayerControls BuildControlsPacketLocked(bool includeVelocity)
    {
        bool hasVelocity = includeVelocity && _body.Velocity.LengthSquared() > 0.01f;
        var misc1 = new PlayerMiscData1 { HasVelocity = hasVelocity };
        var packet = new PlayerControls
        {
            Position = _body.Position,
            PlayerControlData = new PlayerControlData
            {
                ControlLeft = _body.ControlLeft,
                ControlRight = _body.ControlRight,
                ControlJump = _body.ControlJump,
                ControlDown = _body.ControlDown,
                FaceDirection = _body.FacingRight,
                IsUsingItem = _worldActions.IsUsingItem,
            },
            PlayerMiscData1 = misc1,
            PlayerMiscData2 = default,
            PlayerMiscData3 = new PlayerMiscData3
            {
                LastItemUseAttemptSuccess = _worldActions.IsUsingItem,
                AutoReuseAllWeapons = false,
            },
            SelectedItem = _worldActions.SelectedSlot,
        };
        if (hasVelocity) packet.Velocity = _body.Velocity;
        return packet;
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
                lock (_stateLock)
                {
                    _playing = true;
                    _startPlayingAtMs = Environment.TickCount64;
                    if (_spawned)
                    {
                        _body.PlaceAt(_spawnPosition);
                        _physicsActive = true;
                    }
                }
                Program.Log("[net] StartPlaying: сервер подтвердил вход в игру");
                if (_spawned && !_spawnLogged)
                {
                    _spawnLogged = true;
                    Program.Log($"[spawn] tile=({_spawnTileX},{_spawnTileY})");
                }
                if (_greetingAtMs == 0)
                    _greetingAtMs = Environment.TickCount64 + Random.Shared.Next(3000, 8001);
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
                {
                    Program.Log($"[combat] получен урон {hurt.Damage}");
                }
                break;

            case PlayerDeathV2 death:
                if (IsOwnSlot(death.PlayerSlot))
                {
                    _bodyCombat.MarkDead(Environment.TickCount64);
                    _physicsActive = false;
                    Program.Log($"[combat] смерть, урон={death.Damage}");
                }
                break;

            case PlayerHealth health:
                if (IsOwnSlot(health.PlayerSlot))
                    _bodyCombat.UpdateHealth(health.StatLife, health.StatLifeMax);
                break;

            case SyncItem item:
                lock (_stateLock)
                    _droppedItems[item.ItemSlot] = (item.Position, item.ItemType, item.Stack, item.Prefix);
                break;

            case SyncItemDespawn item:
                lock (_stateLock) _droppedItems.Remove(item.ItemSlot);
                break;

            case SyncEquipment equipment:
                if (IsOwnSlot(equipment.PlayerSlot))
                {
                    _worldActions.SyncInventory((byte)Math.Clamp((int)equipment.ItemSlot, 0, 255),
                        equipment.ItemType, equipment.Stack, equipment.Prefix);
                }
                break;

            case SyncNPC npc:
                lock (_stateLock)
                {
                    _npcSnapshots.TryGetValue(npc.NPCSlot, out NpcCombatant previousNpc);
                    if (!BodyCombat.TryReadNpcLife(npc, previousNpc.Life, out int life))
                    {
                        _npcSnapshots.Remove(npc.NPCSlot);
                        _npcSeenAtMs.Remove(npc.NPCSlot);
                    }
                    else
                    {
                        bool hasCombatStats = NpcCombatCatalog.TryGetCombatStats(
                            npc.NPCType, out int baseDamage, out int width, out int height);
                        if (!hasCombatStats && _unknownNpcTypesLogged.Add(npc.NPCType))
                            Program.Log($"[combat] NPC type={npc.NPCType} has no local damage fallback; waiting for authoritative server metadata");
                        int damage = hasCombatStats
                            ? Math.Max(1, (int)MathF.Round(baseDamage *
                                (npc.StrengthMultiplier > 0f ? npc.StrengthMultiplier : 1f)))
                            : 0;
                        bool newlyTracked = previousNpc.Life <= 0 || previousNpc.Type != npc.NPCType;
                        _npcSnapshots[npc.NPCSlot] = new NpcCombatant(
                            npc.NPCSlot, npc.NPCType, ReadNpcGeneration(npc), npc.AnchoredPosition,
                            life, damage, npc.StrengthMultiplier, width, height);
                        if (newlyTracked)
                            Program.Log($"[combat] npc tracked slot={npc.NPCSlot} type={npc.NPCType} fullHp={npc.Bit1[7]} touchDamage={damage} size={width}x{height}");
                    }
                    _npcSeenAtMs[npc.NPCSlot] = Environment.TickCount64;
                }
                break;

            case SyncProjectile:
                // TODO: в SyncProjectile нет надёжного признака враждебности для клиентского урона.
                break;
        }
    }

    private static byte ReadNpcGeneration(SyncNPC packet)
    {
        // TrProtocol versions differ in how the generation member is surfaced.
        // Read known member names without hard-binding the BotClient to one DLL layout.
        var type = packet.GetType();
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        foreach (string name in new[] { "NPCGeneration", "NpcGeneration", "Generation" })
        {
            object? value = type.GetProperty(name, flags)?.GetValue(packet) ??
                            type.GetField(name, flags)?.GetValue(packet);
            if (value == null) continue;
            try { return Convert.ToByte(value, CultureInfo.InvariantCulture); }
            catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException) { }
        }
        return 0;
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
        _spawnTileX = spawnX;
        _spawnTileY = spawnY;
        _spawnPosition = TileToPixel(spawnX, spawnY);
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

        lock (_stateLock)
        {
            _body.PlaceAt(_spawnPosition);
            _physicsActive = _playing;
            _spawned = true;
        }
        if (_playing && !_spawnLogged)
        {
            _spawnLogged = true;
            Program.Log($"[spawn] tile=({spawnX},{spawnY})");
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
        lock (_stateLock)
        {
            total = ++_loadedSections;
            if (!_activeOrderDone && _exec.State == "failed")
            {
                SetOrderPath(_activeOrderKind,
                    new Microsoft.Xna.Framework.Point(_activeOrderX, _activeOrderY));
            }
        }
        Program.Log($"[world] секция ({data.StartX},{data.StartY}) {data.Width}x{data.Height}, всего секций: {total}");
    }

    private void OnServerSpawn(SpawnPlayer spawnPlayer)
    {
        if (!IsOwnSlot(spawnPlayer.PlayerSlot)) return;
        Vector2 position = TileToPixel(spawnPlayer.Position.X, spawnPlayer.Position.Y);
        lock (_stateLock)
        {
            _body.PlaceAt(position);
            _physicsActive = _playing;
        }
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
/// Примечание.
    private static Vector2 TileToPixel(int tileX, int tileY)
        => new(tileX * 16 + 8 - 10, tileY * 16 - 42);
}

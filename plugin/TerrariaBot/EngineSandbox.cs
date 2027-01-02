using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using TerrariaBot.ClientRuntime;
using TerrariaBot.EngineOracle;

namespace FakePlayer;

internal readonly record struct EngineStepResult(
    bool GroundedBeforeUpdate,
    float FootYBeforeUpdate,
    float CenterXBeforeUpdate,
    bool GroundedAfterUpdate,
    float CenterX,
    float FootY);

/// <summary>
/// Общая песочница настоящего Terraria.Player для runner и Engine Oracle.
/// Здесь нет собственной интеграции движения: каждый шаг выполняет оригинальный Player.Update(slot).
/// </summary>
internal static class EngineSandbox
{
    internal const int ArenaWidth = 160;
    internal const int ArenaAboveTiles = 24;
    internal const int ArenaBelowTiles = 48;
    internal const int ArenaHeight = ArenaAboveTiles + ArenaBelowTiles + 1;

    internal static EngineStepResult StepScenario(Player player, int playerSlot, AdapterInput input)
    {
        player.controlLeft = input.Left;
        player.controlRight = input.Right;
        player.controlUp = input.Up;
        player.controlDown = input.Down;
        player.controlJump = input.Jump;
        player.controlUseItem = false;
        player.controlUseTile = false;

        bool groundedBefore = GenuineClientManager.IsGrounded(
            player, player.position.X, player.position.Y, player.velocity.Y);
        float footYBefore = player.position.Y + player.height;
        float centerXBefore = player.position.X + player.width * 0.5f;

        // Клон активируется только на время вызова оригинального игрового метода.
        player.active = true;
        try
        {
            player.Update(playerSlot);
        }
        finally
        {
            player.active = false;
        }

        bool groundedAfter = GenuineClientManager.IsGrounded(
            player, player.position.X, player.position.Y, player.velocity.Y);
        return new EngineStepResult(
            groundedBefore,
            footYBefore,
            centerXBefore,
            groundedAfter,
            player.position.X + player.width * 0.5f,
            player.position.Y + player.height);
    }

    internal static Player CreateBarePlayer(int slot)
    {
        // Конструктор Terraria создаёт исходное состояние инвентаря, эффектов и транспорта;
        // никаких предметов, аксессуаров, крюков и бонусов мобильности не добавляем.
        return new Player
        {
            whoAmI = slot,
            name = "TerrariaBotMobilityTest",
            active = false,
            dead = false,
            direction = 1,
            gravDir = 1f,
            width = 20,
            height = 42,
            statLifeMax = 100,
            statLife = 100,
            statManaMax = 20,
            statMana = 20
        };
    }

    internal static void ResetPlayer(Player player, float x, float y, float initialVelocityX = 0f)
    {
        player.active = false;
        player.dead = false;
        player.direction = 1;
        player.gravDir = 1f;
        SetEntityVector(player, "position", new Vector2(x, y));
        SetEntityVector(player, "velocity", new Vector2(initialVelocityX, 0f));
        player.statLifeMax = 100;
        player.statLife = 100;
        player.statManaMax = 20;
        player.statMana = 20;
        player.controlLeft = false;
        player.controlRight = false;
        player.controlUp = false;
        player.controlDown = false;
        player.controlJump = false;
        player.controlUseItem = false;
        player.controlUseTile = false;
    }

    internal static void SetEntityVector(Player player, string fieldName, Vector2 value)
    {
        for (Type? type = player.GetType(); type != null; type = type.BaseType)
        {
            FieldInfo? field = type.GetField(
                fieldName,
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
            if (field == null)
                continue;

            if (field.FieldType != typeof(Vector2))
                throw new InvalidOperationException($"Unexpected {fieldName} field type: {field.FieldType.FullName}");

            field.SetValue(player, value);
            return;
        }

        throw new MissingFieldException(typeof(Player).FullName, fieldName);
    }


    internal static void ResetArena(int originX, int floorY)
    {
        for (int x = originX; x < originX + ArenaWidth; x++)
        {
            for (int y = floorY - ArenaAboveTiles; y <= floorY + ArenaBelowTiles; y++)
                SetTile(Main.tile[x, y] ?? throw new InvalidOperationException($"null tile at ({x},{y})"), false);
        }

        for (int x = originX + 1; x < originX + ArenaWidth - 1; x++)
            SetSolid(x, floorY);
    }

    internal static Rectangle GetArenaBounds(int originX, int floorY)
        => new(
            originX * 16,
            (floorY - ArenaAboveTiles) * 16,
            ArenaWidth * 16,
            ArenaHeight * 16);

    internal static bool TryFindSafeArena(
        int preferredOriginX,
        int preferredFloorY,
        out int selectedOriginX,
        out int selectedFloorY,
        out string failure)
    {
        const int horizontalMargin = 20;
        int minOriginX = horizontalMargin;
        int maxOriginX = Main.maxTilesX - ArenaWidth - horizontalMargin;
        int minFloorY = ArenaAboveTiles + 10;
        int maxFloorY = Main.maxTilesY - ArenaBelowTiles - 10;
        selectedOriginX = preferredOriginX;
        selectedFloorY = preferredFloorY;
        failure = "could not reserve a safe in-world test arena";

        if (maxOriginX < minOriginX || maxFloorY < minFloorY)
            return false;

        preferredOriginX = Math.Clamp(preferredOriginX, minOriginX, maxOriginX);
        preferredFloorY = Math.Clamp(preferredFloorY, minFloorY, maxFloorY);

        int maxHorizontalOffset = Math.Max(
            preferredOriginX - minOriginX,
            maxOriginX - preferredOriginX);
        int horizontalStride = Math.Max(1, ArenaWidth / 2);
        var horizontalCandidates = new List<int>();

        void AddHorizontalCandidate(int originX)
        {
            if (originX >= minOriginX &&
                originX <= maxOriginX &&
                !horizontalCandidates.Contains(originX))
            {
                horizontalCandidates.Add(originX);
            }
        }

        for (int offset = 0; offset <= maxHorizontalOffset; offset += horizontalStride)
        {
            AddHorizontalCandidate(preferredOriginX - offset);
            if (offset > 0)
                AddHorizontalCandidate(preferredOriginX + offset);
        }
        AddHorizontalCandidate(minOriginX);
        AddHorizontalCandidate(maxOriginX);

        int maxVerticalOffset = Math.Max(
            preferredFloorY - minFloorY,
            maxFloorY - preferredFloorY);
        int verticalStride = Math.Max(1, ArenaHeight / 2);
        var floorCandidates = new List<int>();

        void AddFloorCandidate(int floorY)
        {
            if (floorY >= minFloorY &&
                floorY <= maxFloorY &&
                !floorCandidates.Contains(floorY))
            {
                floorCandidates.Add(floorY);
            }
        }

        // Сначала проверяем предпочтительный подземный уровень, затем сканируем выше и ниже
        // с перекрывающимися шагами по высоте арены. Горизонтальный поиск вместе с этим
        // покрывает мир, не изменяя ни одной клетки до выбора безопасной площадки.
        for (int offset = 0; offset <= maxVerticalOffset; offset += verticalStride)
        {
            AddFloorCandidate(preferredFloorY - offset);
            if (offset > 0)
                AddFloorCandidate(preferredFloorY + offset);
        }
        AddFloorCandidate(minFloorY);
        AddFloorCandidate(maxFloorY);

        string? firstBlockedReason = null;
        int firstBlockedOriginX = -1;
        int firstBlockedFloorY = -1;
        int checkedPositions = 0;

        foreach (int floorY in floorCandidates)
        {
            foreach (int originX in horizontalCandidates)
            {
                if (!WorldGen.InWorld(originX, floorY - ArenaAboveTiles, 10) ||
                    !WorldGen.InWorld(originX + ArenaWidth - 1, floorY + ArenaBelowTiles, 10))
                {
                    continue;
                }

                checkedPositions++;

                string? activeEntity = FindActiveEntityInArena(GetArenaBounds(originX, floorY));
                if (activeEntity != null)
                {
                    firstBlockedReason ??= activeEntity;
                    if (firstBlockedOriginX < 0)
                    {
                        firstBlockedOriginX = originX;
                        firstBlockedFloorY = floorY;
                    }
                    continue;
                }

                string? unsafeTile = FindUnsafeTileInArena(originX, floorY);
                if (unsafeTile != null)
                {
                    firstBlockedReason ??= unsafeTile;
                    if (firstBlockedOriginX < 0)
                    {
                        firstBlockedOriginX = originX;
                        firstBlockedFloorY = floorY;
                    }
                    continue;
                }

                selectedOriginX = originX;
                selectedFloorY = floorY;
                failure = string.Empty;
                return true;
            }
        }

        failure = $"no safe {ArenaWidth}-tile-wide arena found after checking {checkedPositions} positions across {floorCandidates.Count} vertical levels";
        if (firstBlockedOriginX >= 0 && firstBlockedReason != null)
        {
            failure += $"; first blocked candidate x={firstBlockedOriginX}, floorY={firstBlockedFloorY}: {firstBlockedReason}";
        }
        return false;
    }

    internal static string? FindUnsafeTileInArena(int originX, int floorY)
    {
        int topY = floorY - ArenaAboveTiles;
        int bottomY = floorY + ArenaBelowTiles;
        int framedCells = 0;
        int liquidCells = 0;

        for (int x = originX; x < originX + ArenaWidth; x++)
        {
            for (int y = topY; y <= bottomY; y++)
            {
                ITile tile = Main.tile[x, y]
                    ?? throw new InvalidOperationException($"null tile at ({x},{y})");
                if (tile.liquid > 0)
                    liquidCells++;

                if (!tile.active())
                    continue;

                int type = tile.type;
                bool frameImportant = type < Main.tileFrameImportant.Length &&
                                      Main.tileFrameImportant[type];
                bool container = type < Main.tileContainer.Length &&
                                 Main.tileContainer[type];
                bool sign = type < Main.tileSign.Length &&
                            Main.tileSign[type];
                if (frameImportant || container || sign)
                    framedCells++;
            }
        }

        if (framedCells > 0)
            return $"area contains {framedCells} frame-important/container/sign tile cells";
        if (liquidCells > 0)
            return $"area contains {liquidCells} liquid-filled cells";
        return null;
    }

    internal static string? FindActiveEntityInArena(Rectangle bounds)
    {
        for (int i = 0; i < Main.npc.Length; i++)
        {
            NPC? npc = Main.npc[i];
            if (npc?.active == true &&
                new Rectangle((int)npc.position.X, (int)npc.position.Y, npc.width, npc.height).Intersects(bounds))
                return $"NPC slot {i}";
        }

        for (int i = 0; i < Main.projectile.Length; i++)
        {
            Projectile? projectile = Main.projectile[i];
            if (projectile?.active != true)
                continue;

            // Естественные падающие звёзды принадлежат миру и являются дружественными снарядами.
            // Ночью они могут попасть с неба в зарезервированную арену; тестовому игроку
            // они не наносят урон, поэтому не должны прерывать безопасный прогон.
            // Все остальные снаряды, включая враждебные, по-прежнему запрещены.
            if (projectile.type == ProjectileID.FallingStar &&
                projectile.owner == Main.maxPlayers &&
                projectile.friendly &&
                !projectile.hostile)
                continue;

            if (new Rectangle(
                    (int)projectile.position.X,
                    (int)projectile.position.Y,
                    projectile.width,
                    projectile.height).Intersects(bounds))
                return $"projectile slot {i} type={projectile.type} owner={projectile.owner} friendly={projectile.friendly} hostile={projectile.hostile} " +
                       $"pos=({projectile.position.X:0.0},{projectile.position.Y:0.0}) " +
                       $"velocity=({projectile.velocity.X:0.00},{projectile.velocity.Y:0.00}) timeLeft={projectile.timeLeft}";
        }

        return null;
    }

    internal static List<MobilityTestRunner.TileBackup> LoadArenaSnapshot(EngineOracleArenaDto snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot.Width <= 0 || snapshot.Height <= 0 ||
            (long)snapshot.Width * snapshot.Height > 500000)
            throw new InvalidDataException("Недопустимые размеры снимка арены Engine Oracle.");
        if (snapshot.MinX < 1 || snapshot.MinY < 1 ||
            (long)snapshot.MinX + snapshot.Width >= Main.maxTilesX - 1 ||
            (long)snapshot.MinY + snapshot.Height >= Main.maxTilesY - 1)
            throw new InvalidDataException("Снимок арены выходит за границы мира Engine Oracle.");
        if (snapshot.Tiles == null || snapshot.Tiles.Length != checked(snapshot.Width * snapshot.Height))
            throw new InvalidDataException("Количество тайлов не совпадает с размерами снимка Engine Oracle.");

        Rectangle bounds = new(
            snapshot.MinX * 16, snapshot.MinY * 16,
            snapshot.Width * 16, snapshot.Height * 16);
        string? activeEntity = FindActiveEntityInArena(bounds);
        if (activeEntity != null)
            throw new InvalidOperationException("В области oracle-снимка присутствует игровая сущность: " + activeEntity);

        List<MobilityTestRunner.TileBackup> backups = CaptureTiles(
            snapshot.MinX, snapshot.MinY, snapshot.Width, snapshot.Height);
        try
        {
            int index = 0;
            for (int x = snapshot.MinX; x < snapshot.MinX + snapshot.Width; x++)
            {
                for (int y = snapshot.MinY; y < snapshot.MinY + snapshot.Height; y++)
                {
                    EngineOracleTileDto cell = snapshot.Tiles[index++];
                    if (!cell.Known)
                        throw new InvalidDataException($"Тайл ({x},{y}) неизвестен в исходной карте; загружать его как воздух запрещено.");
                    if (cell.X != x || cell.Y != y)
                        throw new InvalidDataException($"Нарушен порядок тайлового снимка: ожидался ({x},{y}), получен ({cell.X},{cell.Y}).");
                    if (cell.Type >= Main.tileSolid.Length ||
                        cell.Type >= Main.tileSolidTop.Length ||
                        cell.Type >= Main.tileRope.Length)
                        throw new InvalidDataException($"Тип тайла {cell.Type} в ({x},{y}) отсутствует в таблицах движка.");

                    ITile target = Main.tile[x, y]
                        ?? throw new InvalidOperationException($"В мире Engine Oracle отсутствует тайл ({x},{y}).");
                    target.ClearEverything();
                    SetTileValue(target, "type", cell.Type);
                    SetTileValue(target, "active", cell.Active);
                    SetTileValue(target, "inActive", cell.Actuated);
                    SetTileValue(target, "halfBrick", cell.HalfBrick);
                    SetTileValue(target, "slope", cell.Slope);
                    SetTileValue(target, "liquid", cell.Liquid);
                    SetTileValue(target, "liquidType", cell.LiquidType);
                }
            }
            return backups;
        }
        catch
        {
            RestoreTiles(backups);
            throw;
        }
    }

    internal static void RestoreTiles(IReadOnlyList<MobilityTestRunner.TileBackup> backups)
    {
        for (int i = backups.Count - 1; i >= 0; i--)
            backups[i].Target.CopyFrom(backups[i].Snapshot);
    }

    internal static void ApplyPlayerState(Player player, EngineOraclePlayerStateDto state)
    {
        ResetPlayer(player, state.X, state.Y, state.VelocityX);
        SetEntityVector(player, "velocity", new Vector2(state.VelocityX, state.VelocityY));
        player.width = state.Width;
        player.height = state.Height;
        player.direction = state.Direction;
        player.gravDir = state.GravDir;
        player.statLifeMax = state.MaxLife;
        player.statLife = state.Life;
        player.statManaMax = state.MaxMana;
        player.statMana = state.Mana;
        SetTileValue(player, "jumpCounter", state.JumpCounter);
        SetTileValue(player, "releaseJump", state.ReleaseJump);
        SetTileValue(player, "onWrongGround", state.OnWrongGround);
        SetTileValue(player, "sliding", state.Sliding);
        SetTileValue(player, "wet", state.Wet);
        SetTileValue(player, "honeyWet", state.HoneyWet);
        SetTileValue(player, "lavaWet", state.LavaWet);

        if (state.HasMobilityProfile)
        {
            SetTileValue(player, "gravity", state.Gravity);
            SetTileValue(player, "runAcceleration", state.RunAcceleration);
            SetTileValue(player, "runSlowdown", state.RunSlowdown);
            SetTileValue(player, "maxRunSpeed", state.MaxRunSpeed);
            SetTileValue(player, "accRunSpeed", state.AccRunSpeed);
            SetTileValue(player, "jumpSpeed", state.JumpSpeed);
            SetTileValue(player, "jumpHeight", state.JumpHeight);
        }
    }

    internal static bool TryReadPlayerBooleanField(Player player, string fieldName, out bool value)
    {
        value = false;
        FieldInfo? field = GetInstanceFields(player.GetType()).FirstOrDefault(candidate =>
            candidate.FieldType == typeof(bool) &&
            string.Equals(candidate.Name, fieldName, StringComparison.OrdinalIgnoreCase));
        if (field != null)
        {
            value = field.GetValue(player) is bool fieldValue && fieldValue;
            return true;
        }

        PropertyInfo? property = player.GetType().GetProperties(
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .FirstOrDefault(candidate =>
                candidate.PropertyType == typeof(bool) &&
                candidate.GetIndexParameters().Length == 0 &&
                string.Equals(candidate.Name, fieldName, StringComparison.OrdinalIgnoreCase));
        if (property == null)
            return false;
        value = property.GetValue(player) is bool propertyValue && propertyValue;
        return true;
    }

    internal static void ClearTransientEntities()
    {
        foreach (Dust? dust in Main.dust)
            if (dust != null) dust.active = false;
        foreach (Gore? gore in Main.gore)
            if (gore != null) gore.active = false;
        foreach (Projectile? projectile in Main.projectile)
            if (projectile != null) projectile.active = false;
    }

    internal static List<MobilityTestRunner.TileBackup> CaptureTiles(int originX, int topY, int width, int height)
    {
        var snapshots = new List<MobilityTestRunner.TileBackup>(width * height);
        for (int x = originX; x < originX + width; x++)
        {
            for (int y = topY; y < topY + height; y++)
            {
                ITile source = Main.tile[x, y]
                    ?? throw new InvalidOperationException($"null tile at ({x},{y})");
                if (source is not Tile target)
                    throw new InvalidOperationException(
                        $"tile provider returned {source.GetType().FullName}, which is not a vanilla Terraria.Tile");

                // Провайдер OTAPI может возвращать наследников Tile с общим массивом данных.
                // Поверхностная копия через reflection сохранит общую byte[] и не отменит
                // изменения. Terraria.Tile.CopyFrom переносит значения в независимый
                // экземпляр настоящего ванильного Tile.
                var snapshot = new Tile();
                snapshot.CopyFrom(target);
                snapshots.Add(new MobilityTestRunner.TileBackup(target, snapshot));
            }
        }

        return snapshots;
    }

    internal static void SetSolid(int x, int y) => SetTile(
        Main.tile[x, y] ?? throw new InvalidOperationException($"null tile at ({x},{y})"),
        true);

    internal static void SetFloorGap(int originX, int floorY, int offset, int length)
    {
        for (int x = originX + offset; x < originX + offset + length; x++)
            SetTile(Main.tile[x, floorY] ?? throw new InvalidOperationException($"null tile at ({x},{floorY})"), false);
    }

    internal static void SetLava(int x, int y)
    {
        ITile tile = Main.tile[x, y]
            ?? throw new InvalidOperationException($"null tile at ({x},{y})");
        tile.ClearEverything();
        SetTileValue(tile, "liquid", byte.MaxValue);
        SetTileValue(tile, "liquidType", (byte)1);
    }

    internal static void SetRopeColumn(int x, int topY, int bottomY)
    {
        int ropeType = Array.FindIndex(Main.tileRope, static isRope => isRope);
        if (ropeType < 0)
            throw new InvalidOperationException("Terraria did not expose any vanilla rope tile type");

        for (int y = topY; y <= bottomY; y++)
        {
            ITile tile = Main.tile[x, y]
                ?? throw new InvalidOperationException($"null tile at ({x},{y})");
            tile.ClearEverything();
            SetTileValue(tile, "type", (ushort)ropeType);
            SetTileValue(tile, "active", true);
        }
    }

    internal static void SetMazeGate(int wallX, int floorY, bool highOpening)
    {
        for (int tileY = 1; tileY <= 8; tileY++)
        {
            bool opening = highOpening
                ? tileY >= 6 && tileY <= 8
                : tileY <= 3;
            if (!opening)
                SetSolid(wallX, floorY - tileY);
        }
    }

    internal static void SetPlatform(int x, int y)
    {
        ITile tile = Main.tile[x, y]
            ?? throw new InvalidOperationException($"null tile at ({x},{y})");
        tile.ClearEverything();
        SetTileValue(tile, "type", (ushort)TileID.Platforms);
        SetTileValue(tile, "active", true);
    }

    internal static void SetSlopeTile(int x, int y, byte slope)
    {
        SetTile(Main.tile[x, y] ?? throw new InvalidOperationException($"null tile at ({x},{y})"), true);
        SetTileValue(Main.tile[x, y]!, "slope", slope);
    }

    internal static void SetHalfBlock(int x, int y)
    {
        SetTile(Main.tile[x, y] ?? throw new InvalidOperationException($"null tile at ({x},{y})"), true);
        SetTileValue(Main.tile[x, y]!, "halfBrick", true);
    }

    internal static void ClearTile(int x, int y)
    {
        if (!WorldGen.InWorld(x, y, 2))
            throw new InvalidOperationException($"cannot clear recovery fixture tile outside the world at ({x},{y})");
        ITile source = Main.tile[x, y]
            ?? throw new InvalidOperationException($"null recovery fixture tile at ({x},{y})");
        if (source is not Tile vanillaTile)
            throw new InvalidOperationException(
                $"tile provider returned {source.GetType().FullName}, which is not a vanilla Terraria.Tile");
        vanillaTile.ClearEverything();
    }

    internal static void SetTile(object tile, bool solid)
    {
        if (tile is not Tile vanillaTile)
            throw new InvalidOperationException(
                $"tile provider returned {tile.GetType().FullName}, which is not a vanilla Terraria.Tile");

        // Сначала очищаем всю запись тайла OTAPI: стену, заголовки, флаги активации и уклона,
        // жидкость и кадры. Затем фикстура задаёт только два значения обычной клетки земли.
        vanillaTile.ClearEverything();
        SetTileValue(vanillaTile, "type", (ushort)TileID.Dirt);
        SetTileValue(vanillaTile, "active", solid);
    }

    internal static void SetTileValue(object tile, string memberName, object value)
    {
        Type runtimeType = tile.GetType();
        BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        PropertyInfo? property = runtimeType.GetProperties(flags)
            .FirstOrDefault(candidate =>
                candidate.Name.Equals(memberName, StringComparison.OrdinalIgnoreCase) &&
                candidate.GetIndexParameters().Length == 0 &&
                candidate.SetMethod != null);
        if (property != null)
        {
            property.SetValue(tile, ConvertValue(value, property.PropertyType));
            return;
        }

        FieldInfo? field = GetInstanceFields(runtimeType)
            .FirstOrDefault(candidate =>
                candidate.Name.Equals(memberName, StringComparison.OrdinalIgnoreCase) &&
                !candidate.IsInitOnly);
        if (field != null)
        {
            field.SetValue(tile, ConvertValue(value, field.FieldType));
            return;
        }

        MethodInfo? setter = runtimeType.GetMethods(flags)
            .FirstOrDefault(method =>
                method.Name.Equals(memberName, StringComparison.OrdinalIgnoreCase) &&
                method.GetParameters().Length == 1);
        if (setter != null)
        {
            setter.Invoke(tile, [ConvertValue(value, setter.GetParameters()[0].ParameterType)]);
            return;
        }

        foreach (Type iface in runtimeType.GetInterfaces())
        {
            MethodInfo? interfaceSetter = iface.GetMethods()
                .FirstOrDefault(method =>
                    method.Name.Equals(memberName, StringComparison.OrdinalIgnoreCase) &&
                    method.GetParameters().Length == 1);
            if (interfaceSetter != null)
            {
                interfaceSetter.Invoke(tile, [ConvertValue(value, interfaceSetter.GetParameters()[0].ParameterType)]);
                return;
            }
        }

        MethodInfo? extensionSetter = FindTileExtensionSetter(runtimeType, memberName);
        if (extensionSetter != null)
        {
            ParameterInfo[] parameters = extensionSetter.GetParameters();
            extensionSetter.Invoke(null,
            [
                tile,
                ConvertValue(value, parameters[1].ParameterType)
            ]);
            return;
        }

        throw new MissingMethodException(runtimeType.FullName, $"tile setter '{memberName}'");
    }

    internal static MethodInfo? FindTileExtensionSetter(Type tileType, string memberName)
    {
        foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            foreach (Type type in GetLoadableTypes(assembly))
            {
                if (!type.IsAbstract || !type.IsSealed)
                    continue;

                foreach (MethodInfo method in type.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
                {
                    if (!method.Name.Equals(memberName, StringComparison.OrdinalIgnoreCase))
                        continue;

                    ParameterInfo[] parameters = method.GetParameters();
                    if (parameters.Length != 2 || !parameters[0].ParameterType.IsAssignableFrom(tileType))
                        continue;

                    return method;
                }
            }
        }

        return null;
    }

    internal static IEnumerable<FieldInfo> GetInstanceFields(Type type)
    {
        const BindingFlags flags =
            BindingFlags.Instance |
            BindingFlags.Public |
            BindingFlags.NonPublic |
            BindingFlags.DeclaredOnly;

        // Type.GetFields() не возвращает private-поля, объявленные в базовых классах.
        // Обходим всю иерархию, чтобы адаптер фикстуры видел все доступные для записи
        // поля экземпляров обёрток OTAPI и ванильного Tile.
        for (Type? current = type; current != null; current = current.BaseType)
        {
            foreach (FieldInfo field in current.GetFields(flags))
                yield return field;
        }
    }

    internal static IEnumerable<Type> GetLoadableTypes(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            return ex.Types.OfType<Type>();
        }
        catch
        {
            return [];
        }
    }

    internal static object ConvertValue(object value, Type destinationType)
    {
        Type target = Nullable.GetUnderlyingType(destinationType) ?? destinationType;
        if (target.IsInstanceOfType(value))
            return value;
        if (target.IsEnum)
            return Enum.ToObject(target, value);
        return Convert.ChangeType(value, target);
    }
}

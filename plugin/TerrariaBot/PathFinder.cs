using System;
using System.Collections.Generic;
using System.Text;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace FakePlayer;
using static FakePlayer.TileUtil;

/// Примечание.
/// Tile A* для навигации бота (задача 2: умное передвижение).
/// Узел — тайл центра тела бота; тело занимает 2 тайла (center + head).
/// Переходы: шаг (dy=0), прыжок вверх на 1–2 тайла (dy=-1,-2, стоимость + высота),
/// падение/спуск вниз до 10 тайлов (dy=+1..+10, только через пустые клетки).
/// Активные твёрдые тайлы копаемы (вес CostDigSoft), лава — impassable.
/// Платформы/верёвки/открытые двери проходимы (вес 1), закрытые двери — вес 2,
/// вода — вес 2 (медленнее). Возвращает список точек от следующей после старта до цели.
/// Примечание.
internal static class PathFinder
{
    private const int MaxSearchRadius = 120;
    private const int MaxSteps = 20000;

    private const int CostEmpty = 1;
    private const int CostDigSoft = 8;
    private const int CostDoor = 2;
    private const int CostWater = 2;
    private const int CostImpassable = int.MaxValue / 4;

    private const int MaxJumpUp = 2;       // запрыгнуть на 2 тайла вверх (с разбега — сложно, не в MVP)
    private const int MaxFallDown = 10;    // спуск до 10 тайлов (урон от падения начинается с ~25)

    internal static List<Point>? FindPath(Player plr, int targetX, int targetY)
    {
        int startX = (int)(plr.Center.X / 16f);
        int startY = (int)(plr.Center.Y / 16f);
        return FindPath(plr, new Point(startX, startY), new Point(targetX, targetY));
    }

    internal static List<Point>? FindPath(Player plr, Point start, Point target)
        => FindPath(plr, start, target, allowDigging: true);

    /// <summary>
    /// Plans a route for a genuine Terraria client. When allowDigging is false,
    /// solid blocks and closed doors are impassable; route planning never assumes
    /// the controller can walk through tiles it has not explicitly mined.
    /// </summary>
    internal static List<Point>? FindPath(Player plr, Point start, Point target, bool allowDigging)
        => FindPathInternal(plr, start, target, allowDigging, 0, 0, out _);

    /// <summary>
    /// Finds the nearest grounded, collision-free point inside an axis-aligned
    /// interaction range of a resource. A single A* search explores all valid
    /// approach stances instead of retrying a small, arbitrary candidate list.
    /// </summary>
    internal static List<Point>? FindPathToRange(
        Player player, Point start, Point target,
        int horizontalReachTiles, int verticalReachTiles,
        out int expandedNodes)
    {
        expandedNodes = 0;
        if (horizontalReachTiles < 0 || verticalReachTiles < 0)
            return null;

        return FindPathInternal(
            player, start, target, allowDigging: false,
            horizontalReachTiles, verticalReachTiles, out expandedNodes);
    }

    private static List<Point>? FindPathInternal(
        Player plr, Point start, Point target, bool allowDigging,
        int horizontalReachTiles, int verticalReachTiles,
        out int expandedNodes)
    {
        expandedNodes = 0;
        if (!WorldGen.InWorld(start.X, start.Y, 1)) return null;
        if (!WorldGen.InWorld(target.X, target.Y, 1)) return null;

        if (horizontalReachTiles == 0 && verticalReachTiles == 0 && start == target)
            return new List<Point>();

        int minX = Math.Max(1, Math.Min(start.X, target.X) - MaxSearchRadius);
        int maxX = Math.Min(Main.maxTilesX - 2, Math.Max(start.X, target.X) + MaxSearchRadius);
        int minY = Math.Max(2, Math.Min(start.Y, target.Y) - MaxSearchRadius);
        int maxY = Math.Min(Main.maxTilesY - 2, Math.Max(start.Y, target.Y) + MaxSearchRadius);

        int w = maxX - minX + 1;
        int h = maxY - minY + 1;
        if (w <= 0 || h <= 0) return null;

        // Include a one-tile margin for the player's head/feet and collision bounds.
        NavigationMap map = NavigationMap.Capture(minX - 1, minY - 1, maxX + 1, maxY + 2);

        int[,] g = new int[w, h];
        bool[,] closed = new bool[w, h];
        int[,] cameX = new int[w, h];
        int[,] cameY = new int[w, h];
        for (int i = 0; i < w; i++)
            for (int j = 0; j < h; j++)
            {
                g[i, j] = int.MaxValue;
                cameX[i, j] = -1;
                cameY[i, j] = -1;
            }

        int sx = start.X - minX, sy = start.Y - minY;
        int tx = target.X - minX, ty = target.Y - minY;

        int startCost = CellCost(plr, map, start.X, start.Y, allowDigging);
        if (startCost >= CostImpassable) startCost = 0;

        var open = new PriorityQueue<(int x, int y), int>();
        g[sx, sy] = 0;
        open.Enqueue((sx, sy), Heuristic(
            sx, sy, tx, ty, horizontalReachTiles, verticalReachTiles));

        int steps = 0;
        while (open.Count > 0 && steps < MaxSteps)
        {
            steps++;
            expandedNodes = steps;
            var (cx, cy) = open.Dequeue();
            if (closed[cx, cy]) continue;
            closed[cx, cy] = true;

            int wx = cx + minX, wy = cy + minY;
            bool insideGoalRange =
                Math.Abs(wx - target.X) <= horizontalReachTiles &&
                Math.Abs(wy - target.Y) <= verticalReachTiles;
            if (insideGoalRange && (cx != sx || cy != sy))
                return Reconstruct(cameX, cameY, sx, sy, cx, cy, minX, minY);

            for (int dx = -1; dx <= 1; dx++)
            {
                int nwx = wx + dx;
                if (nwx < minX || nwx > maxX) continue;

                // 1) горизонтальный шаг (dy = 0)
                TryRelax(plr, map, cx, cy, dx, 0, 0, dx != 0, false, allowDigging, minX, minY, maxX, maxY, w, h, g, closed, cameX, cameY, open, tx, ty, horizontalReachTiles, verticalReachTiles);

                // 2) вверх: прыжок на 1–2 тайла (в т.ч. вертикально — верёвка/прыжок)
                for (int up = 1; up <= MaxJumpUp; up++)
                {
                    int targetY = wy - up;
                    int columnCost = VerticalColumnCost(map, nwx, targetY, wy - 1, allowDigging);
                    if (columnCost < CostImpassable)
                        TryRelax(plr, map, cx, cy, dx, -up, columnCost + up, dx != 0, false, allowDigging, minX, minY, maxX, maxY, w, h, g, closed, cameX, cameY, open, tx, ty, horizontalReachTiles, verticalReachTiles);
                }

                // 3) вниз: падение/спуск до MaxFallDown тайлов через свободные клетки
                for (int down = 1; down <= MaxFallDown; down++)
                {
                    int targetY = wy + down;
                    if (targetY > maxY) break;
                    int columnCost = VerticalColumnCost(map, nwx, wy + 1, targetY, allowDigging);
                    if (columnCost >= CostImpassable) break;
                    if (!Standable(plr, map, nwx, targetY)) continue;
                    if (!TryRelax(plr, map, cx, cy, dx, down, columnCost + down, dx != 0, true, allowDigging, minX, minY, maxX, maxY, w, h, g, closed, cameX, cameY, open, tx, ty, horizontalReachTiles, verticalReachTiles))
                        break;
                }
            }
        }
        return null;
    }

    /// <summary>
    /// Finds a nearby supported destination that the real player can actually reach.
    /// Candidate checks are cheap; only a small number are passed through A*.
    /// </summary>
    internal static bool TryFindReachableGoal(Player player, Point start, Point preferred, out Point goal)
    {
        goal = start;
        if (player == null || !WorldGen.InWorld(start.X, start.Y, 2))
            return false;

        NavigationMap map = NavigationMap.Capture(
            Math.Min(start.X, preferred.X) - 5,
            Math.Min(start.Y, preferred.Y) - 5,
            Math.Max(start.X, preferred.X) + 5,
            Math.Max(start.Y, preferred.Y) + 7);

        var candidates = new List<Point>();
        for (int dx = -3; dx <= 3; dx++)
        {
            for (int dy = -3; dy <= 3; dy++)
            {
                Point candidate = new(preferred.X + dx, start.Y + dy);
                if (!WorldGen.InWorld(candidate.X, candidate.Y, 2))
                    continue;
                if (Math.Abs(candidate.X - start.X) < 3)
                    continue;
                if (CellCost(player, map, candidate.X, candidate.Y, allowDigging: false) >= CostImpassable)
                    continue;
                if (!HasSupport(player, map, candidate.X, candidate.Y))
                    continue;
                candidates.Add(candidate);
            }
        }

        candidates.Sort((left, right) =>
        {
            int leftScore = Math.Abs(left.X - preferred.X) * 4 +
                            Math.Abs(left.Y - start.Y) * 12;
            int rightScore = Math.Abs(right.X - preferred.X) * 4 +
                             Math.Abs(right.Y - start.Y) * 12;
            return leftScore.CompareTo(rightScore);
        });

        int attempts = 0;
        foreach (Point candidate in candidates)
        {
            if (attempts++ >= 8)
                break;

            List<Point>? path = FindPath(player, start, candidate, allowDigging: false);
            if (path == null || path.Count == 0)
                continue;

            goal = candidate;
            return true;
        }

        return false;
    }

    /// <summary>
    /// Captures a compact view of real server tile geometry and player-sized
    /// standability around a failed gather route. This is diagnostic only and
    /// never changes route selection.
    /// </summary>
    internal static string DescribeApproachFailure(Player player, Point start, Point target, float clientX, float clientY)
    {
        int minX = Math.Max(1, Math.Min(start.X - 5, target.X - 4));
        int maxX = Math.Min(Main.maxTilesX - 2, Math.Max(start.X + 5, target.X + 4));
        int minY = Math.Max(2, Math.Min(start.Y - 4, target.Y - 4));
        int maxY = Math.Min(Main.maxTilesY - 2, Math.Max(start.Y + 4, target.Y + 4));
        NavigationMap map = NavigationMap.Capture(minX, minY, maxX, maxY);

        Vector2 startPosition = PlayerTopLeft(player, start.X, start.Y);
        bool startLava = map.Get(start.X, start.Y).IsLava ||
                         map.Get(start.X, start.Y - 1).IsLava ||
                         Collision.LavaCollision(startPosition, player.width, player.height);
        bool startDoor = HasClosedDoorInPlayerBounds(
            map, startPosition, player.width, player.height);
        bool startCollision = map.IntersectsSolid(
            startPosition, player.width, Math.Max(1, player.height - 3));
        bool startSupport = HasSupport(player, map, start.X, start.Y);

        var output = new StringBuilder(1200);
        output.Append("clientStart=(").Append(start.X).Append(',').Append(start.Y)
            .Append(") player=").Append(player.width).Append('x').Append(player.height)
            .Append(" startClear=").Append(!startLava && !startDoor && !startCollision)
            .Append(" startSupport=").Append(startSupport)
            .Append(" startLava=").Append(startLava)
            .Append(" startDoor=").Append(startDoor)
            .Append(" startSolidOverlap=").Append(startCollision)
            .Append(" tilesStart=");

        AppendTileRows(output, map, start.X - 5, start.X + 5, start.Y - 4, start.Y + 3);
        output.Append(" stanceStart=");

        for (int y = start.Y - 2; y <= start.Y + 2; y++)
        {
            if (y != start.Y - 2) output.Append('/');
            for (int x = start.X - 3; x <= start.X + 3; x++)
            {
                if (x == start.X && y == start.Y)
                {
                    output.Append('@');
                    continue;
                }

                Vector2 position = PlayerTopLeft(player, x, y);
                bool lava = map.Get(x, y).IsLava || map.Get(x, y - 1).IsLava ||
                            Collision.LavaCollision(position, player.width, player.height);
                bool door = HasClosedDoorInPlayerBounds(
                    map, position, player.width, player.height);
                bool collision = map.IntersectsSolid(
                    position, player.width, Math.Max(1, player.height - 3));

                output.Append(lava ? 'L' :
                    door || collision ? '#' :
                    HasSupport(player, map, x, y) ? 'S' : 'o');
            }
        }

        output.Append(" firstHops=").Append(DescribeFirstHops(player, map, start));
        int feetTileY = (int)Math.Floor((clientY + player.height + 1f) / 16f);
        int leftGroundX = (int)Math.Floor((clientX + 3f) / 16f);
        int rightGroundX = (int)Math.Floor((clientX + player.width - 3f) / 16f);
        bool steeringGrounded =
            IsSolidServerTile(leftGroundX, feetTileY) ||
            IsSolidServerTile(rightGroundX, feetTileY);
        output.Append(" steeringGrounded=").Append(steeringGrounded)
            .Append(" groundedProbe=(").Append(leftGroundX).Append(',').Append(rightGroundX)
            .Append(',').Append(feetTileY).Append(')');
        output.Append(" tilesGoal=");
        AppendTileRows(output, map, target.X - 4, target.X + 4, target.Y - 4, target.Y + 4);
        return output.ToString();
    }

    private static string DescribeFirstHops(Player player, NavigationMap map, Point start)
    {
        var output = new StringBuilder(80);
        for (int dy = -2; dy <= 2; dy++)
        {
            if (dy != -2) output.Append('/');
            output.Append(dy).Append(':');
            for (int dx = -1; dx <= 1; dx++)
                output.Append(DescribeFirstHop(player, map, start, dx, dy));
        }
        return output.ToString();
    }

    private static char DescribeFirstHop(
        Player player, NavigationMap map, Point start, int dx, int dy)
    {
        int x = start.X + dx;
        int y = start.Y + dy;
        if (!WorldGen.InWorld(x, y, 2))
            return '!';

        if (dy < 0)
        {
            int columnCost = VerticalColumnCost(map, x, y, start.Y - 1, allowDigging: false);
            if (columnCost >= CostImpassable)
                return 'V';
        }
        else if (dy > 0)
        {
            int columnCost = VerticalColumnCost(map, x, start.Y + 1, y, allowDigging: false);
            if (columnCost >= CostImpassable)
                return 'V';
        }

        if (CellCost(player, map, x, y, allowDigging: false) >= CostImpassable)
            return '#';

        if (!HasSupport(player, map, x, y))
            return 'o';

        return 'S';
    }

    private static bool IsSolidServerTile(int x, int y)
    {
        if (!WorldGen.InWorld(x, y, 2) || Main.tile == null)
            return false;

        ITile? tile = Main.tile[x, y];
        if (tile == null || !tile.active() || tile.inActive())
            return false;

        int type = tile.type;
        if (type < 0 || type >= Main.tileSolid.Length)
            return false;

        return Main.tileSolid[type];
    }

    private static void AppendTileRows(
        StringBuilder output, NavigationMap map,
        int minX, int maxX, int minY, int maxY)
    {
        minX = Math.Max(minX, map.MinX);
        maxX = Math.Min(maxX, map.MaxX);
        minY = Math.Max(minY, map.MinY);
        maxY = Math.Min(maxY, map.MaxY);

        for (int y = minY; y <= maxY; y++)
        {
            if (y != minY) output.Append('/');
            output.Append(y).Append(':');
            for (int x = minX; x <= maxX; x++)
                output.Append(TileGlyph(map.Get(x, y)));
        }
    }

    private static char TileGlyph(NavigationTile tile)
    {
        if (tile.IsLava) return '!';
        if (tile.IsClosedDoorBlocking) return 'D';
        if (tile.Rope && tile.Active && !tile.Actuated) return 'r';
        if (tile.IsPlatform) return '=';
        if (tile.IsBlockingSolid)
        {
            return tile.Shape switch
            {
                NavigationTileShape.HalfBlock => 'h',
                NavigationTileShape.SlopeDownRight => '/',
                NavigationTileShape.SlopeDownLeft => '\\',
                NavigationTileShape.SlopeUpRight => 'u',
                NavigationTileShape.SlopeUpLeft => 'v',
                _ => '#'
            };
        }

        if (tile.Liquid > 0) return '~';
        if (tile.Active && !tile.Actuated) return 't';
        return '.';
    }

    private static bool TryRelax(Player player, NavigationMap map, int cx, int cy, int dx, int dy, int extraCost, bool diagonal, bool falling,
        bool allowDigging, int minX, int minY, int maxX, int maxY, int w, int h,
        int[,] g, bool[,] closed, int[,] cameX, int[,] cameY,
        PriorityQueue<(int x, int y), int> open, int tx, int ty,
        int horizontalReachTiles, int verticalReachTiles)
    {
        int nx = cx + dx, ny = cy + dy;
        if (nx < 0 || nx >= w || ny < 0 || ny >= h) return false;
        if (closed[nx, ny]) return falling; // при падении продолжаем смотреть ниже

        int wx = nx + minX, wy = ny + minY;
        int cellCost = CellCost(player, map, wx, wy, allowDigging);
        if (cellCost >= CostImpassable) return false;

        // Genuine-client routes contain landing/walking cells only. A clear tile
        // in mid-air is not a valid waypoint that the player should try to walk to.
        if (!allowDigging && !HasSupport(player, map, wx, wy))
            return false;

        int moveCost = cellCost + extraCost;
        if (diagonal) moveCost = moveCost * 3 / 2 + extraCost / 2;
        if (moveCost < 1) moveCost = 1;

        int tentativeG = g[cx, cy] + moveCost;
        if (tentativeG < g[nx, ny])
        {
            g[nx, ny] = tentativeG;
            cameX[nx, ny] = cx;
            cameY[nx, ny] = cy;
            open.Enqueue((nx, ny), tentativeG + Heuristic(
                nx, ny, tx, ty, horizontalReachTiles, verticalReachTiles));
        }
        return true;
    }

    private static List<Point> Reconstruct(int[,] cameX, int[,] cameY,
        int sx, int sy, int cx, int cy, int minX, int minY)
    {
        var path = new List<Point>();
        int x = cx, y = cy;
        while (!(x == sx && y == sy))
        {
            path.Add(new Point(x + minX, y + minY));
            int px = cameX[x, y], py = cameY[x, y];
            if (px < 0) return path;
            x = px; y = py;
        }
        path.Reverse();
        return path;
    }

    private static int Heuristic(
        int x1, int y1, int x2, int y2,
        int horizontalReachTiles, int verticalReachTiles)
    {
        int dx = Math.Max(0, Math.Abs(x1 - x2) - horizontalReachTiles);
        int dy = Math.Max(0, Math.Abs(y1 - y2) - verticalReachTiles);
        return (dx + dy) * CostEmpty;
    }

    /// <summary>Cost of occupying a player-sized position in the captured tile map.</summary>
    private static int CellCost(Player player, NavigationMap map, int x, int y, bool allowDigging)
    {
        if (!WorldGen.InWorld(x, y, 1) || !WorldGen.InWorld(x, y - 1, 1))
            return CostImpassable;

        NavigationTile body = map.Get(x, y);
        NavigationTile head = map.Get(x, y - 1);
        if (body.IsLava || head.IsLava)
            return CostImpassable;

        Vector2 playerPosition = PlayerTopLeft(player, x, y);
        if (Collision.LavaCollision(playerPosition, player.width, player.height))
            return CostImpassable;

        if (!allowDigging)
        {
            // Use the captured vanilla tile shapes for the full player hitbox.
            // One-way platforms are handled separately by the support probe.
            if (HasClosedDoorInPlayerBounds(map, playerPosition, player.width, player.height))
                return CostImpassable;

            int clearanceHeight = Math.Max(1, player.height - 3);
            if (map.IntersectsSolid(playerPosition, player.width, clearanceHeight))
                return CostImpassable;

            return CostEmpty;
        }

        int cost = BodyPenalty(body, out bool imp, allowDigging);
        if (imp) return CostImpassable;
        int headCost = BodyPenalty(head, out imp, allowDigging);
        if (imp) return CostImpassable;
        cost += headCost;

        if (body.Liquid > 0 && !body.Active) cost += CostWater;
        return Math.Max(1, cost);
    }

    private static Vector2 PlayerTopLeft(Player player, int centerTileX, int centerTileY)
    {
        float centerX = centerTileX * 16f + 8f;
        float centerY = centerTileY * 16f + 8f;
        return new Vector2(centerX - player.width * 0.5f, centerY - player.height * 0.5f);
    }

    private static bool HasClosedDoorInPlayerBounds(
        NavigationMap map, Vector2 position, int width, int height)
    {
        int minX = (int)Math.Floor(position.X / 16f);
        int maxX = (int)Math.Floor((position.X + width - 1f) / 16f);
        int minY = (int)Math.Floor(position.Y / 16f);
        int maxY = (int)Math.Floor((position.Y + height - 1f) / 16f);

        for (int x = minX; x <= maxX; x++)
        {
            for (int y = minY; y <= maxY; y++)
            {
                if (map.Get(x, y).IsClosedDoorBlocking)
                    return true;
            }
        }

        return false;
    }

    private static int BodyPenalty(NavigationTile tile, out bool impassable, bool allowDigging)
    {
        impassable = false;
        if (tile.IsLava) { impassable = true; return CostImpassable; }
        if (!tile.Active || tile.Actuated) return 0;
        if (tile.IsPlatform || tile.Rope) return 0;
        if (tile.IsClosedDoorBlocking)
        {
            if (!allowDigging) { impassable = true; return CostImpassable; }
            return CostDoor;
        }
        if (tile.IsBlockingSolid)
        {
            if (!allowDigging) { impassable = true; return CostImpassable; }
            return CostDigSoft;
        }
        return 0;
    }

    private static int VerticalColumnCost(NavigationMap map, int x, int yStart, int yEnd, bool allowDigging)
    {
        int cost = 0;
        int low = Math.Min(yStart, yEnd);
        int high = Math.Max(yStart, yEnd);
        for (int y = low; y <= high; y++)
        {
            if (!WorldGen.InWorld(x, y, 1)) return CostImpassable;
            NavigationTile tile = map.Get(x, y);
            if (tile.IsLava) return CostImpassable;
            if (tile.IsClosedDoorBlocking) return CostImpassable;
            if (tile.IsPlatform || tile.Rope) continue;
            if (tile.IsBlockingSolid)
            {
                if (!allowDigging) return CostImpassable;
                cost += CostDigSoft;
            }
        }
        return cost;
    }

    /// <summary>
    /// Checks a narrow probe immediately below the projected player feet.
    /// The map tests full/half/slope geometry and one-way platform tops.
    /// </summary>
    private static bool HasSupport(Player player, NavigationMap map, int x, int y)
    {
        if (!WorldGen.InWorld(x, y + 2, 2))
            return false;

        Vector2 playerPosition = PlayerTopLeft(player, x, y);
        float feetY = playerPosition.Y + player.height;
        Vector2 probePosition = new(playerPosition.X, feetY - 1f);
        return map.HasSupportBelow(probePosition, player.width, 5);
    }

    private static bool Standable(Player player, NavigationMap map, int x, int y)
    {
        if (!WorldGen.InWorld(x, y, 2))
            return false;

        return CellCost(player, map, x, y, allowDigging: false) < CostImpassable &&
               HasSupport(player, map, x, y);
    }
}

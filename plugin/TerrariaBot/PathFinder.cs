using System;
using System.Collections.Generic;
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
    {
        if (!WorldGen.InWorld(start.X, start.Y, 1)) return null;
        if (!WorldGen.InWorld(target.X, target.Y, 1)) return null;

        if (start == target) return new List<Point>();

        int minX = Math.Max(1, Math.Min(start.X, target.X) - MaxSearchRadius);
        int maxX = Math.Min(Main.maxTilesX - 2, Math.Max(start.X, target.X) + MaxSearchRadius);
        int minY = Math.Max(2, Math.Min(start.Y, target.Y) - MaxSearchRadius);
        int maxY = Math.Min(Main.maxTilesY - 2, Math.Max(start.Y, target.Y) + MaxSearchRadius);

        int w = maxX - minX + 1;
        int h = maxY - minY + 1;
        if (w <= 0 || h <= 0) return null;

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

        int startCost = CellCost(start.X, start.Y, allowDigging);
        if (startCost >= CostImpassable) startCost = 0;

        var open = new PriorityQueue<(int x, int y), int>();
        g[sx, sy] = 0;
        open.Enqueue((sx, sy), Heuristic(sx, sy, tx, ty));

        int steps = 0;
        while (open.Count > 0 && steps++ < MaxSteps)
        {
            var (cx, cy) = open.Dequeue();
            if (closed[cx, cy]) continue;
            closed[cx, cy] = true;

            if (cx == tx && cy == ty)
                return Reconstruct(cameX, cameY, sx, sy, cx, cy, minX, minY);

            int wx = cx + minX, wy = cy + minY;

            for (int dx = -1; dx <= 1; dx++)
            {
                int nwx = wx + dx;
                if (nwx < minX || nwx > maxX) continue;

                // 1) горизонтальный шаг (dy = 0)
                TryRelax(plr, cx, cy, dx, 0, 0, dx != 0, false, allowDigging, minX, minY, maxX, maxY, w, h, g, closed, cameX, cameY, open, tx, ty);

                // 2) вверх: прыжок на 1–2 тайла (в т.ч. вертикально — верёвка/прыжок)
                for (int up = 1; up <= MaxJumpUp; up++)
                {
                    int targetY = wy - up;
                    int columnCost = VerticalColumnCost(nwx, targetY, wy - 1, allowDigging);
                    if (columnCost < CostImpassable)
                        TryRelax(plr, cx, cy, dx, -up, columnCost + up, dx != 0, false, allowDigging, minX, minY, maxX, maxY, w, h, g, closed, cameX, cameY, open, tx, ty);
                }

                // 3) вниз: падение/спуск до MaxFallDown тайлов через свободные клетки
                for (int down = 1; down <= MaxFallDown; down++)
                {
                    int targetY = wy + down;
                    if (targetY > maxY) break;
                    int columnCost = VerticalColumnCost(nwx, wy + 1, targetY, allowDigging);
                    if (columnCost >= CostImpassable) break;
                    if (!Standable(nwx, targetY)) continue;
                    if (!TryRelax(plr, cx, cy, dx, down, columnCost + down, dx != 0, true, allowDigging, minX, minY, maxX, maxY, w, h, g, closed, cameX, cameY, open, tx, ty))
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
                if (CellCost(candidate.X, candidate.Y, allowDigging: false) >= CostImpassable)
                    continue;
                if (!HasSupport(player, candidate.X, candidate.Y))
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

    private static bool TryRelax(Player player, int cx, int cy, int dx, int dy, int extraCost, bool diagonal, bool falling,
        bool allowDigging, int minX, int minY, int maxX, int maxY, int w, int h,
        int[,] g, bool[,] closed, int[,] cameX, int[,] cameY,
        PriorityQueue<(int x, int y), int> open, int tx, int ty)
    {
        int nx = cx + dx, ny = cy + dy;
        if (nx < 0 || nx >= w || ny < 0 || ny >= h) return false;
        if (closed[nx, ny]) return falling; // при падении продолжаем смотреть ниже

        int wx = nx + minX, wy = ny + minY;
        int cellCost = CellCost(wx, wy, allowDigging);
        if (cellCost >= CostImpassable) return false;

        // Genuine-client routes contain landing/walking cells only. A clear tile
        // in mid-air is not a valid waypoint that the player should try to walk to.
        if (!allowDigging && !HasSupport(player, wx, wy))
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
            open.Enqueue((nx, ny), tentativeG + Heuristic(nx, ny, tx, ty));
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

    private static int Heuristic(int x1, int y1, int x2, int y2)
    {
        int dx = Math.Abs(x1 - x2);
        int dy = Math.Abs(y1 - y2);
        return (dx + dy) * CostEmpty;
    }

    /// <summary>Лава в тайле (любой объём) — смертельно/непроходимо.</summary>
    private static bool IsLava(ITile t) => t != null && t.liquid > 0 && t.liquidType() == 1;

    /// <summary>Тайл, который физически блокирует тело (стена/земля): требует копки.</summary>
    private static bool IsBlockingSolid(ITile t)
    {
        if (t == null || !t.active()) return false;
        if (t.inActive()) return false;
        if (IsPlatformLike(t)) return false;
        if (Main.tileRope[t.type]) return false;
        if (TileID.Sets.ForAdvancedCollision.ClosedDoors[t.type]) return true; // дверь проходима, но с весом CostDoor
        if (!Main.tileSolid[t.type]) return false;
        if (Main.tileSolidTop[t.type]) return false;      // платформы/верстаки и т.п.
        return true;
    }

    /// <summary>Стоимость занятия клетки центром тела (x,y): учитывает саму клетку и голову (x,y-1).</summary>
    private static int CellCost(int x, int y, bool allowDigging)
    {
        if (!WorldGen.InWorld(x, y, 1) || !WorldGen.InWorld(x, y - 1, 1)) return CostImpassable;
        var body = Main.tile[x, y];
        var head = Main.tile[x, y - 1];
        if (body == null || head == null) return CostImpassable;
        if (IsLava(body) || IsLava(head)) return CostImpassable;

        int cost = BodyPenalty(body, out bool imp, allowDigging);
        if (imp) return CostImpassable;
        int headCost = BodyPenalty(head, out imp, allowDigging);
        if (imp) return CostImpassable;
        cost += headCost;

        // A 42px Terraria player also occupies the tile immediately below
        // its center cell. Include that row for the genuine client; otherwise
        // A* can route the body through the floor or the bottom of a one-tile wall.
        if (!allowDigging)
        {
            if (!WorldGen.InWorld(x, y + 1, 1)) return CostImpassable;
            var lowerBody = Main.tile[x, y + 1];
            if (lowerBody == null || IsLava(lowerBody)) return CostImpassable;
            int lowerCost = BodyPenalty(lowerBody, out imp, allowDigging: false);
            if (imp) return CostImpassable;
            cost += lowerCost;
        }

        if (body.liquid > 0 && !body.active()) cost += CostWater; // плавание медленнее
        return Math.Max(1, cost);
    }

    private static int BodyPenalty(ITile t, out bool impassable, bool allowDigging)
    {
        impassable = false;
        if (IsLava(t)) { impassable = true; return CostImpassable; }
        if (!t.active()) return 0;
        if (IsPlatformLike(t) || Main.tileRope[t.type]) return 0;
        if (TileID.Sets.ForAdvancedCollision.ClosedDoors[t.type])
        {
            if (!allowDigging) { impassable = true; return CostImpassable; }
            return CostDoor;
        }
        if (IsBlockingSolid(t))
        {
            if (!allowDigging) { impassable = true; return CostImpassable; }
            return CostDigSoft;
        }
        return 0; // растения, факелы, открытые двери, не-твёрдые тайлы
    }

    private static int VerticalColumnCost(int x, int yStart, int yEnd, bool allowDigging)
    {
        int cost = 0;
        int low = Math.Min(yStart, yEnd);
        int high = Math.Max(yStart, yEnd);
        for (int y = low; y <= high; y++)
        {
            if (!WorldGen.InWorld(x, y, 1)) return CostImpassable;
            var tile = Main.tile[x, y];
            if (tile == null || IsLava(tile)) return CostImpassable;
            if (TileID.Sets.ForAdvancedCollision.ClosedDoors[tile.type]) return CostImpassable;
            if (IsPlatformLike(tile) || Main.tileRope[tile.type]) continue;
            if (IsBlockingSolid(tile))
            {
                if (!allowDigging) return CostImpassable;
                cost += CostDigSoft;
            }
        }
        return cost;
    }

    /// <summary>
    /// For a center-cell route node, the player's feet must rest on the tile
    /// two rows below that cell. The +2 offset accounts for the 42px player
    /// height and the center coordinate used by PathFinder.
    /// </summary>
    private static bool HasSupport(Player player, int x, int y)
    {
        int supportY = y + 2;
        if (!WorldGen.InWorld(x, supportY, 2))
            return false;

        float centerX = x * 16f + 8f;
        int leftX = (int)Math.Floor((centerX - player.width * 0.5f + 3f) / 16f);
        int rightX = (int)Math.Floor((centerX + player.width * 0.5f - 3f) / 16f);
        return IsSupportTile(leftX, supportY) || IsSupportTile(rightX, supportY);
    }

    private static bool IsSupportTile(int x, int y)
    {
        if (!WorldGen.InWorld(x, y, 2))
            return false;

        ITile? tile = Main.tile[x, y];
        if (tile == null || !tile.active() || tile.inActive())
            return false;

        int type = tile.type;
        return (type < Main.tileSolid.Length && Main.tileSolid[type]) ||
               (type < Main.tileSolidTop.Length && Main.tileSolidTop[type]);
    }

    private static bool Standable(int x, int y)
    {
        if (!WorldGen.InWorld(x, y, 1) || !WorldGen.InWorld(x, y - 1, 1)) return false;
        var feet = Main.tile[x, y];
        var head = Main.tile[x, y - 1];
        if (feet == null || head == null) return false;
        if (IsLava(feet) || IsLava(head)) return false;
        if (TileID.Sets.ForAdvancedCollision.ClosedDoors[feet.type] ||
            TileID.Sets.ForAdvancedCollision.ClosedDoors[head.type]) return false;
        if (IsPlatformLike(feet) || Main.tileRope[feet.type]) return true;
        if (!IsBlockingSolid(head) && !IsBlockingSolid(feet)) return true;
        return Main.tileSolidTop[feet.type] && !IsBlockingSolid(head);
    }
}

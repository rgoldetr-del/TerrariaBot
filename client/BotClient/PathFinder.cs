// TerrariaBot: A* тела поверх TileGrid (порт серверного PathFinder, без типов Terraria).
using Microsoft.Xna.Framework;
namespace TerrariaBot.Client;

internal static class PathFinder
{
    private const int MaxSearchRadius = 120, MaxSteps = 20000;
    private const int CostEmpty = 1, CostDigSoft = 8, CostDoor = 2, CostWater = 2;
    private const int CostImpassable = int.MaxValue / 4;
    private const int MaxJumpUp = 2, MaxFallDown = 10;

    internal static List<Point>? FindPath(TileGrid grid, Point start, Point target)
    {
        if (!grid.InWorld(start.X, start.Y, 1) || !grid.InWorld(target.X, target.Y, 1))
            return null;
        if (start == target)
            return new List<Point>();

        // Серверный PathFinder ограничивает A* размерами мира. Не выделяем
        // массивы за краями мира и не ищем путь в невозможных координатах.
        int worldMaxX = grid.MaxTilesX - 2;
        int worldMaxY = grid.MaxTilesY - 2;
        if (worldMaxX < 1 || worldMaxY < 2)
            return null;

        int minX = Math.Max(1, Math.Min(start.X, target.X) - MaxSearchRadius);
        int maxX = Math.Min(worldMaxX, Math.Max(start.X, target.X) + MaxSearchRadius);
        int minY = Math.Max(2, Math.Min(start.Y, target.Y) - MaxSearchRadius);
        int maxY = Math.Min(worldMaxY, Math.Max(start.Y, target.Y) + MaxSearchRadius);
        if (start.X < minX || start.X > maxX || target.X < minX || target.X > maxX ||
            start.Y < minY || start.Y > maxY || target.Y < minY || target.Y > maxY)
            return null;

        int w = maxX - minX + 1;
        int h = maxY - minY + 1;
        if (w <= 0 || h <= 0)
            return null;
        var g = new int[w, h]; var closed = new bool[w, h];
        var cameX = new int[w, h]; var cameY = new int[w, h];
        for (int i = 0; i < w; i++) for (int j = 0; j < h; j++) { g[i, j] = int.MaxValue; cameX[i, j] = -1; cameY[i, j] = -1; }
        int sx = start.X - minX, sy = start.Y - minY, tx = target.X - minX, ty = target.Y - minY;
        var open = new PriorityQueue<(int x, int y), int>();
        g[sx, sy] = 0; open.Enqueue((sx, sy), Heur(sx, sy, tx, ty));
        int steps = 0;
        while (open.Count > 0 && steps++ < MaxSteps)
        {
            var (cx, cy) = open.Dequeue();
            if (closed[cx, cy]) continue;
            closed[cx, cy] = true;
            if (cx == tx && cy == ty) return Reconstruct(cameX, cameY, sx, sy, cx, cy, minX, minY);
            int wx = cx + minX, wy = cy + minY;
            for (int dx = -1; dx <= 1; dx++)
            {
                int nwx = wx + dx; if (nwx < minX || nwx > maxX) continue;
                Relax(grid, cx, cy, dx, 0, 0, dx != 0, false, minX, minY, w, h, g, closed, cameX, cameY, open, tx, ty);
                for (int up = 1; up <= MaxJumpUp; up++)
                {
                    int targetY = wy - up;
                    int columnCost = VerticalColumnCost(grid, nwx, targetY, wy - 1);
                    if (columnCost < CostImpassable)
                        Relax(grid, cx, cy, dx, -up, columnCost + up, dx != 0, false, minX, minY, w, h, g, closed, cameX, cameY, open, tx, ty);
                }
                for (int down = 1; down <= MaxFallDown; down++)
                {
                    int targetY = wy + down;
                    if (targetY > maxY) break;
                    int columnCost = VerticalColumnCost(grid, nwx, wy + 1, targetY);
                    if (columnCost >= CostImpassable) break;
                    if (!Standable(grid, nwx, targetY)) continue;
                    if (!Relax(grid, cx, cy, dx, down, columnCost + down, dx != 0, true, minX, minY, w, h, g, closed, cameX, cameY, open, tx, ty)) break;
                }
            }
        }
        return null;
    }

    private static bool Relax(TileGrid grid, int cx, int cy, int dx, int dy, int extra, bool diag, bool falling,
        int minX, int minY, int w, int h, int[,] g, bool[,] closed, int[,] cameX, int[,] cameY,
        PriorityQueue<(int x, int y), int> open, int tx, int ty)
    {
        int nx = cx + dx, ny = cy + dy;
        if (nx < 0 || nx >= w || ny < 0 || ny >= h) return false;
        if (closed[nx, ny]) return falling;
        int cc = CellCost(grid, nx + minX, ny + minY);
        if (cc >= CostImpassable) return false;
        int mc = cc + extra; if (diag) mc = mc * 3 / 2 + extra / 2; if (mc < 1) mc = 1;
        int tg = g[cx, cy] + mc;
        if (tg < g[nx, ny]) { g[nx, ny] = tg; cameX[nx, ny] = cx; cameY[nx, ny] = cy; open.Enqueue((nx, ny), tg + Heur(nx, ny, tx, ty)); }
        return true;
    }

    private static List<Point> Reconstruct(int[,] cx, int[,] cy, int sx, int sy, int x, int y, int minX, int minY)
    {
        var p = new List<Point>();
        while (!(x == sx && y == sy)) { p.Add(new Point(x + minX, y + minY)); int px = cx[x, y], py = cy[x, y]; if (px < 0) return p; x = px; y = py; }
        p.Reverse(); return p;
    }
    private static int Heur(int x1, int y1, int x2, int y2) => (Math.Abs(x1 - x2) + Math.Abs(y1 - y2)) * CostEmpty;

    private static bool Blocking(TileGrid g, in TileData t)
    {
        if (!TileGrid.IsActive(t)) return false;
        if (TileGrid.IsPlatform(t) || TileGrid.IsRope(t)) return false;
        if (TileGrid.IsDoor(t)) return true;
        return TileGrid.IsSolid(t) && !TileGrid.IsSolidTop(t);
    }
    private static int CellCost(TileGrid g, int x, int y)
    {
        if (!g.InWorld(x, y, 1) || !g.InWorld(x, y - 1, 1)) return CostImpassable;
        if (!g.TryGetTile(x, y, out var b) || !g.TryGetTile(x, y - 1, out var h)) return CostImpassable;
        if (TileGrid.IsLava(b) || TileGrid.IsLava(h)) return CostImpassable;
        int c = Pen(g, b, out bool i1); if (i1) return CostImpassable;
        int hc = Pen(g, h, out bool i2); if (i2) return CostImpassable;
        c += hc;
        if (b.Liquid > 0 && !TileGrid.IsActive(b)) c += CostWater;
        return Math.Max(1, c);
    }
    private static int Pen(TileGrid g, in TileData t, out bool imp)
    {
        imp = false;
        if (TileGrid.IsLava(t)) { imp = true; return CostImpassable; }
        if (!TileGrid.IsActive(t)) return 0;
        if (TileGrid.IsPlatform(t) || TileGrid.IsRope(t)) return 0;
        if (TileGrid.IsDoor(t)) return CostDoor;
        if (Blocking(g, t)) return CostDigSoft;
        return 0;
    }
    private static int VerticalColumnCost(TileGrid g, int x, int yStart, int yEnd)
    {
        int cost = 0;
        int low = Math.Min(yStart, yEnd);
        int high = Math.Max(yStart, yEnd);
        for (int y = low; y <= high; y++)
        {
            if (!g.InWorld(x, y, 1) || !g.TryGetTile(x, y, out var tile)) return CostImpassable;
            if (TileGrid.IsLava(tile)) return CostImpassable;
            if (TileGrid.IsDoor(tile)) return CostImpassable;
            if (TileGrid.IsPlatform(tile) || TileGrid.IsRope(tile)) continue;
            if (Blocking(g, tile)) cost += CostDigSoft;
        }
        return cost;
    }

    private static bool Standable(TileGrid g, int x, int y)
    {
        if (!g.InWorld(x, y, 1) || !g.InWorld(x, y - 1, 1)) return false;
        if (!g.TryGetTile(x, y, out var feet) || !g.TryGetTile(x, y - 1, out var head)) return false;
        if (TileGrid.IsLava(feet) || TileGrid.IsLava(head)) return false;
        if (TileGrid.IsDoor(feet) || TileGrid.IsDoor(head)) return false;
        // Closed doors are obstacles, not standable surfaces; mirror server Standable().
        if (TileGrid.IsPlatform(feet) || TileGrid.IsRope(feet)) return true;
        if (!Blocking(g, head) && !Blocking(g, feet)) return true;
        return TileGrid.IsSolidTop(feet) && !Blocking(g, head);
    }
}
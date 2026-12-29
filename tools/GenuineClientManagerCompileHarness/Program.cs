using FakePlayer;

internal static class Program
{
    private static int Main()
    {
        try
        {
            RunSelfTest();
            RunPathfinderSelfTest();
            Console.WriteLine("Genuine client navigation selftest passed (bounded steering, A* obstacle detour, solid-wall rejection).");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Genuine client steering selftest failed: " + ex);
            return 1;
        }
    }

    private static void RunSelfTest()
    {
        DateTime now = new(2026, 12, 29, 12, 0, 0, DateTimeKind.Utc);
        var empty = new GenuineSteeringMemory(DateTime.MinValue, DateTime.MinValue);

        GenuineSteeringPlan right = GenuineClientSteering.Compute(
            100, 100, 300, 100, 20, grounded: true, obstacleAhead: false, now: now, memory: empty);
        Require(right.Input.Right && !right.Input.Left && !right.Input.Jump,
            "open route should move right without jumping");

        GenuineSteeringPlan left = GenuineClientSteering.Compute(
            300, 100, 100, 100, 20, grounded: true, obstacleAhead: false, now: now, memory: empty);
        Require(left.Input.Left && !left.Input.Right, "target to the left should move left");

        GenuineSteeringPlan obstacle = GenuineClientSteering.Compute(
            100, 100, 300, 100, 20, grounded: true, obstacleAhead: true, now: now, memory: empty);
        Require(obstacle.Input.Right && obstacle.Input.Jump,
            "grounded obstacle should trigger a short jump pulse");

        GenuineSteeringPlan held = GenuineClientSteering.Compute(
            100, 100, 300, 100, 20, grounded: true, obstacleAhead: true,
            now: now.AddMilliseconds(80), memory: obstacle.Memory);
        Require(held.Input.Jump, "jump pulse should remain active before its deadline");

        GenuineSteeringPlan released = GenuineClientSteering.Compute(
            100, 100, 300, 100, 20, grounded: true, obstacleAhead: true,
            now: now.AddMilliseconds(120), memory: obstacle.Memory);
        Require(!released.Input.Jump, "jump pulse must release after 110 ms");

        GenuineSteeringPlan cooldown = GenuineClientSteering.Compute(
            100, 100, 300, 100, 20, grounded: true, obstacleAhead: true,
            now: now.AddMilliseconds(500), memory: released.Memory);
        Require(!cooldown.Input.Jump, "jump must not retrigger during cooldown");

        GenuineSteeringPlan retry = GenuineClientSteering.Compute(
            100, 100, 300, 100, 20, grounded: true, obstacleAhead: true,
            now: now.AddMilliseconds(700), memory: released.Memory);
        Require(retry.Input.Jump, "grounded obstacle may request a new pulse after cooldown");

        GenuineSteeringPlan airborne = GenuineClientSteering.Compute(
            100, 100, 300, 100, 20, grounded: false, obstacleAhead: true,
            now: now.AddSeconds(2), memory: empty);
        Require(!airborne.Input.Jump, "airborne character must not receive another jump pulse");

        GenuineSteeringPlan targetAbove = GenuineClientSteering.Compute(
            100, 100, 100, 20, 20, grounded: true, obstacleAhead: false, now, empty);
        Require(targetAbove.Input.Jump, "higher target should allow a grounded jump pulse");

        GenuineSteeringPlan targetAboveFar = GenuineClientSteering.Compute(
            100, 100, 500, 20, 20, grounded: true, obstacleAhead: false, now, empty);
        Require(targetAboveFar.Input.Right && !targetAboveFar.Input.Jump,
            "higher target far away should not cause repeated hopping before horizontal approach");

        GenuineSteeringPlan atTarget = GenuineClientSteering.Compute(
            100, 100, 110, 105, 20, grounded: true, obstacleAhead: false, now, empty);
        Require(!atTarget.Input.Left && !atTarget.Input.Right && !atTarget.Input.Jump,
            "inside horizontal stop distance should release horizontal movement");

        Require(!GenuineClientSteering.ShouldSelectHotbar(9, 2, 9, 2),
            "same order and same slot should not pulse hotbar again");
        Require(GenuineClientSteering.ShouldSelectHotbar(9, 2, 9, 4),
            "updated gather args must reselect a changed tool slot even with the same order seq");
        Require(GenuineClientSteering.ShouldSelectHotbar(9, 2, 10, 2),
            "a new order must select its hotbar slot even when the slot is unchanged");
    }

    private static void RunPathfinderSelfTest()
    {
        Terraria.Main.maxTilesX = 64;
        Terraria.Main.maxTilesY = 32;
        Terraria.Main.tile = new Terraria.Tile?[64, 32];
        Array.Clear(Terraria.Main.tileSolid, 0, Terraria.Main.tileSolid.Length);
        Array.Clear(Terraria.Main.tileSolidTop, 0, Terraria.Main.tileSolidTop.Length);
        Array.Clear(Terraria.Main.tileRope, 0, Terraria.Main.tileRope.Length);
        Array.Clear(Terraria.ID.TileID.Sets.ForAdvancedCollision.ClosedDoors, 0,
            Terraria.ID.TileID.Sets.ForAdvancedCollision.ClosedDoors.Length);
        Terraria.Main.tileSolid[1] = true;

        for (int x = 0; x < 64; x++)
        {
            for (int y = 0; y < 32; y++)
                Terraria.Main.tile[x, y] = new Terraria.Tile();
            Terraria.Main.tile[x, 25] = new Terraria.Tile { type = 1, HasTile = true };
        }

        // A one-tile obstacle blocks the direct corridor. A no-dig route must jump
        // around it via clear cells instead of including a waypoint inside the block.
        Terraria.Main.tile[20, 23] = new Terraria.Tile { type = 1, HasTile = true };
        var player = new Terraria.Player
        {
            position = new Microsoft.Xna.Framework.Vector2(5 * 16 + 8 - 10, 24 * 16 + 8 - 21)
        };
        var start = new Microsoft.Xna.Framework.Point(5, 24);
        var target = new Microsoft.Xna.Framework.Point(40, 24);
        var route = PathFinder.FindPath(player, start, target, allowDigging: false);
        Require(route != null && route.Count > 0, "no-dig A* should route around a one-tile obstacle");
        foreach (var point in route!)
        {
            var feet = Terraria.Main.tile[point.X, point.Y]!;
            var head = Terraria.Main.tile[point.X, point.Y - 1]!;
            Require(!(feet.active() && Terraria.Main.tileSolid[feet.type]) &&
                    !(head.active() && Terraria.Main.tileSolid[head.type]),
                $"no-dig route entered solid tile at {point}");
        }

        // A full-height wall has no clear route. Dig-capable legacy A* may pass
        // through it, while the genuine-client policy must reject that route.
        for (int y = 2; y <= 30; y++)
            Terraria.Main.tile[30, y] = new Terraria.Tile { type = 1, HasTile = true };
        var farTarget = new Microsoft.Xna.Framework.Point(50, 24);
        var safeRoute = PathFinder.FindPath(player, start, farTarget, allowDigging: false);
        Require(safeRoute == null, "no-dig A* must reject a full-height solid barrier");
        var legacyRoute = PathFinder.FindPath(player, start, farTarget, allowDigging: true);
        Require(legacyRoute != null, "legacy dig-capable A* should keep its prior ability to plan through breakable solids");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}

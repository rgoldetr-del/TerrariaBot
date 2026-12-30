using FakePlayer;

internal static class Program
{
    private static int Main()
    {
        try
        {
            RunSelfTest();
            RunPathfinderSelfTest();
            RunNavigationGeometrySelfTest();
            RunGatherApproachSelfTest();
            Console.WriteLine("Genuine client navigation selftest passed (steering, A* obstacle routing, hammered geometry and grounded gather approach).");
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
        var empty = new GenuineSteeringMemory(
            DateTime.MinValue, DateTime.MinValue, false, false, DateTime.MinValue);

        GenuineSteeringPlan right = GenuineClientSteering.Compute(
            100, 100, 300, 100, 0f, 20, grounded: true, obstacleAhead: false, now, empty);
        Require(right.Input.Right && !right.Input.Left && !right.Input.Jump,
            "open route should move right without jumping");

        GenuineSteeringPlan left = GenuineClientSteering.Compute(
            300, 100, 100, 100, 0f, 20, grounded: true, obstacleAhead: false, now, empty);
        Require(left.Input.Left && !left.Input.Right, "target to the left should move left");

        GenuineSteeringPlan obstacle = GenuineClientSteering.Compute(
            100, 100, 300, 100, 0f, 20, grounded: true, obstacleAhead: true, now, empty);
        Require(obstacle.Input.Right && obstacle.Input.Jump && !obstacle.Memory.ClimbJumpHeld,
            "grounded one-block obstacle should trigger a short jump press");

        GenuineSteeringPlan pulseHeld = GenuineClientSteering.Compute(
            100, 100, 300, 100, 0f, 20, grounded: true, obstacleAhead: true,
            now.AddMilliseconds(80), obstacle.Memory);
        Require(pulseHeld.Input.Jump, "short jump press should remain active before its deadline");

        GenuineSteeringPlan pulseReleased = GenuineClientSteering.Compute(
            100, 100, 300, 100, 0f, 20, grounded: true, obstacleAhead: true,
            now.AddMilliseconds(120), obstacle.Memory);
        Require(!pulseReleased.Input.Jump, "short jump press must release after 110 ms");

        GenuineSteeringPlan cooldown = GenuineClientSteering.Compute(
            100, 100, 300, 100, 0f, 20, grounded: true, obstacleAhead: true,
            now.AddMilliseconds(500), pulseReleased.Memory);
        Require(!cooldown.Input.Jump, "short jump must not retrigger during cooldown");

        GenuineSteeringPlan retry = GenuineClientSteering.Compute(
            100, 100, 300, 100, 0f, 20, grounded: true, obstacleAhead: true,
            now.AddMilliseconds(700), pulseReleased.Memory);
        Require(retry.Input.Jump, "grounded obstacle may request another short press after cooldown");

        GenuineSteeringPlan airborneObstacle = GenuineClientSteering.Compute(
            100, 100, 300, 100, -2f, 20, grounded: false, obstacleAhead: true,
            now.AddSeconds(2), empty);
        Require(!airborneObstacle.Input.Jump, "airborne character must not receive a fresh short jump press");

        GenuineSteeringPlan smallRise = GenuineClientSteering.Compute(
            100, 100, 100, 84, 0f, 20, grounded: true, obstacleAhead: false, now, empty);
        Require(smallRise.Input.Jump && !smallRise.Memory.ClimbJumpHeld,
            "a one-tile height change should use a short press, not a long hold");

        GenuineSteeringPlan twoTileRise = GenuineClientSteering.Compute(
            100, 100, 100, 68, 0f, 20, grounded: true, obstacleAhead: false, now, empty);
        Require(twoTileRise.Input.Jump && twoTileRise.Memory.ClimbJumpHeld,
            "a two-tile A* climb step should hold Jump during ascent");

        GenuineSteeringPlan highClimbStart = GenuineClientSteering.Compute(
            100, 120, 100, 20, 0f, 20, grounded: true, obstacleAhead: false, now, empty);
        Require(highClimbStart.Input.Jump && highClimbStart.Memory.ClimbJumpHeld,
            "a tall climb should begin by holding Jump");

        GenuineSteeringPlan highClimbAscent = GenuineClientSteering.Compute(
            100, 90, 100, 20, -4f, 20, grounded: false, obstacleAhead: false,
            now.AddMilliseconds(100), highClimbStart.Memory);
        Require(highClimbAscent.Input.Jump &&
                highClimbAscent.Memory.ClimbJumpHeld &&
                highClimbAscent.Memory.ClimbJumpAirborne,
            "Jump should remain held while the player is ascending");

        GenuineSteeringPlan apexRelease = GenuineClientSteering.Compute(
            100, 55, 100, 20, 0.2f, 20, grounded: false, obstacleAhead: false,
            now.AddMilliseconds(300), highClimbAscent.Memory);
        Require(!apexRelease.Input.Jump && !apexRelease.Memory.ClimbJumpHeld,
            "held Jump must release when the real player reaches the jump apex");

        GenuineSteeringPlan noAirborneRepeat = GenuineClientSteering.Compute(
            100, 80, 100, 20, 1.5f, 20, grounded: false, obstacleAhead: false,
            now.AddMilliseconds(450), apexRelease.Memory);
        Require(!noAirborneRepeat.Input.Jump,
            "a climb retry must wait until Terraria reports that the player is grounded");

        GenuineSteeringPlan chainedClimb = GenuineClientSteering.Compute(
            100, 120, 100, 20, 0f, 20, grounded: true, obstacleAhead: false,
            now.AddMilliseconds(700), noAirborneRepeat.Memory);
        Require(chainedClimb.Input.Jump && chainedClimb.Memory.ClimbJumpHeld,
            "a tall climb should start another held jump after landing");

        GenuineSteeringPlan reachedHeight = GenuineClientSteering.Compute(
            100, 25, 100, 20, -1f, 20, grounded: false, obstacleAhead: false,
            now.AddMilliseconds(800), chainedClimb.Memory);
        Require(!reachedHeight.Input.Jump && !reachedHeight.Memory.ClimbJumpHeld,
            "held Jump should release as soon as the requested height is reached");

        GenuineSteeringPlan failedLaunchTimeout = GenuineClientSteering.Compute(
            100, 120, 100, 20, 0f, 20, grounded: true, obstacleAhead: false,
            now.AddMilliseconds(1000), highClimbStart.Memory);
        Require(!failedLaunchTimeout.Input.Jump && !failedLaunchTimeout.Memory.ClimbJumpHeld,
            "sustained Jump must have a safety timeout if the client never leaves the ground");

        GenuineSteeringPlan targetAboveFar = GenuineClientSteering.Compute(
            100, 100, 500, 20, 0f, 20, grounded: true, obstacleAhead: false, now, empty);
        Require(targetAboveFar.Input.Right && !targetAboveFar.Input.Jump,
            "higher target far away should not cause repeated hopping before horizontal approach");

        GenuineSteeringPlan atTarget = GenuineClientSteering.Compute(
            100, 100, 110, 105, 0f, 20, grounded: true, obstacleAhead: false, now, empty);
        Require(!atTarget.Input.Left && !atTarget.Input.Right && !atTarget.Input.Jump,
            "inside horizontal stop distance should release horizontal movement");

        float brakingStop = GenuineClientSteering.GetBrakingStopDistance(20f, 30f, 4f);
        Require(brakingStop >= 35f && brakingStop <= 36f,
            "moving toward a waypoint should increase the stopping margin");
        Require(GenuineClientSteering.GetBrakingStopDistance(20f, 30f, -4f) == 20f,
            "velocity away from a waypoint must not enlarge its stopping margin");
        Require(GenuineClientSteering.GetBrakingStopDistance(20f, 80f, 4f) < 80f,
            "braking margin must not stop the player too early on a long segment");

        var compacted = GenuineClientSteering.CompactRoute(
            new Microsoft.Xna.Framework.Point(5, 23),
            new[]
            {
                new Microsoft.Xna.Framework.Point(6, 23),
                new Microsoft.Xna.Framework.Point(7, 23),
                new Microsoft.Xna.Framework.Point(8, 23),
                new Microsoft.Xna.Framework.Point(8, 22),
                new Microsoft.Xna.Framework.Point(8, 21),
                new Microsoft.Xna.Framework.Point(9, 20)
            });
        Require(compacted.Count == 3 &&
                compacted[0] == new Microsoft.Xna.Framework.Point(8, 23) &&
                compacted[1] == new Microsoft.Xna.Framework.Point(8, 21) &&
                compacted[2] == new Microsoft.Xna.Framework.Point(9, 20),
            "route compaction should keep corners while removing redundant straight-line cells");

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

        // The player is standing on the floor at row 25: with a 42px hitbox,
        // its center is in tile row 23 and the supporting floor is two rows below.
        var player = new Terraria.Player
        {
            position = new Microsoft.Xna.Framework.Vector2(5 * 16 + 8 - 10, 25 * 16 - 42)
        };
        var start = new Microsoft.Xna.Framework.Point(5, 23);
        var target = new Microsoft.Xna.Framework.Point(40, 23);

        // A one-tile block is an actual landing surface. A real-client route may
        // step onto its top and down again, but must include the body-clearance row.
        Terraria.Main.tile[20, 24] = new Terraria.Tile { type = 1, HasTile = true };
        var route = PathFinder.FindPath(player, start, target, allowDigging: false);
        Require(route != null && route.Count > 0, "no-dig A* should route around a one-tile obstacle");
        Require(route!.Contains(new Microsoft.Xna.Framework.Point(20, 22)),
            "one-block obstacle route should include the supported landing cell on top");
        var routeMap = NavigationMap.Capture(1, 1, 62, 30);
        foreach (var point in route)
        {
            var playerTopLeft = new Microsoft.Xna.Framework.Vector2(
                point.X * 16f + 8f - player.width * 0.5f,
                point.Y * 16f + 8f - player.height * 0.5f);
            Require(!routeMap.IntersectsSolid(playerTopLeft, player.width, player.height - 3),
                $"no-dig route entered the player's shape-aware collision footprint at {point}");

            var feetProbe = new Microsoft.Xna.Framework.Vector2(
                playerTopLeft.X,
                playerTopLeft.Y + player.height - 1f);
            Require(routeMap.HasSupportBelow(feetProbe, player.width, 5),
                $"no-dig route included an unsupported airborne waypoint at {point}");
        }

        // A gap with no landing tiles is not walkable air: A* must reject it rather
        // than instructing the client to run horizontally through empty space.
        for (int x = 12; x <= 18; x++)
            Terraria.Main.tile[x, 25] = new Terraria.Tile();
        var gapRoute = PathFinder.FindPath(player, start, target, allowDigging: false);
        Require(gapRoute == null, "no-dig A* must reject a long unsupported gap");
        for (int x = 12; x <= 18; x++)
            Terraria.Main.tile[x, 25] = new Terraria.Tile { type = 1, HasTile = true };

        // A full-height wall has no clear route. Dig-capable legacy A* may pass
        // through it, while the genuine-client policy must reject that route.
        for (int y = 2; y <= 30; y++)
            Terraria.Main.tile[30, y] = new Terraria.Tile { type = 1, HasTile = true };
        var farTarget = new Microsoft.Xna.Framework.Point(50, 23);
        var safeRoute = PathFinder.FindPath(player, start, farTarget, allowDigging: false);
        Require(safeRoute == null, "no-dig A* must reject a full-height solid barrier");
        var legacyRoute = PathFinder.FindPath(player, start, farTarget, allowDigging: true);
        Require(legacyRoute != null, "legacy dig-capable A* should keep its prior ability to plan through breakable solids");
    }

    private static void RunGatherApproachSelfTest()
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

        // A tree target is two tiles above the player's grounded center.
        // The player must approach from the ground, not try to stand beside
        // the trunk at its unsupported height.
        Terraria.Main.tile[40, 21] = new Terraria.Tile { type = 2, HasTile = true };
        var player = new Terraria.Player
        {
            position = new Microsoft.Xna.Framework.Vector2(5 * 16 + 8 - 10, 25 * 16 - 42)
        };
        var start = new Microsoft.Xna.Framework.Point(5, 23);
        var target = new Microsoft.Xna.Framework.Point(40, 21);

        var route = GenuineClientManager.FindApproachPath(player, start, target);
        Require(route != null && route.Count > 0,
            "gather approach should find a grounded route when the resource tile is above the floor");

        var stance = route![^1];
        Require(Math.Abs(stance.X - target.X) == 7 &&
                Math.Abs(stance.Y - target.Y) <= 7,
            "gather approach should use the reachable edge of the seven-tile range instead of requiring a fixed near-target stance");

        var map = NavigationMap.Capture(1, 1, 62, 30);
        var playerTopLeft = new Microsoft.Xna.Framework.Vector2(
            stance.X * 16f + 8f - player.width * 0.5f,
            stance.Y * 16f + 8f - player.height * 0.5f);
        Require(!map.IntersectsSolid(playerTopLeft, player.width, player.height - 3),
            "gather approach stance must leave the player's hitbox clear");
        Require(map.HasSupportBelow(
                new Microsoft.Xna.Framework.Vector2(playerTopLeft.X, playerTopLeft.Y + player.height - 1f),
                player.width, 5),
            "gather approach stance must be supported by the floor");

        string diagnostic = PathFinder.DescribeApproachFailure(player, start, target, player.position.X, player.position.Y);
        Require(diagnostic.Contains("startSupport=True") &&
                diagnostic.Contains("tilesStart=") &&
                diagnostic.Contains("stanceStart=") &&
                diagnostic.Contains("firstHops=") &&
                diagnostic.Contains("steeringGrounded=") &&
                diagnostic.Contains("tilesGoal="),
            "failed-route diagnostics should expose tile geometry, first-hop rejection reasons and grounded state");
    }

    private static void RunNavigationGeometrySelfTest()
    {
        Terraria.Main.tileSolid[1] = true;

        var half = NavigationTile.Capture(new Terraria.Tile
        {
            type = 1,
            HasTile = true,
            HalfBrick = true
        });
        Require(half.Shape == NavigationTileShape.HalfBlock,
            "hammered half-block must retain its half-block geometry");
        Require(!half.IntersectsLocalRect(0f, 0f, 16f, 7f),
            "the empty upper half of a half-block must remain traversable");
        Require(half.IntersectsLocalRect(0f, 9f, 16f, 16f),
            "the lower half of a half-block must block the player");

        var downRight = CaptureSlope(1);
        Require(downRight.Shape == NavigationTileShape.SlopeDownRight &&
                downRight.IntersectsLocalRect(0f, 12f, 4f, 16f) &&
                !downRight.IntersectsLocalRect(12f, 0f, 16f, 4f),
            "slope 1 must preserve its lower-left triangle");

        var downLeft = CaptureSlope(2);
        Require(downLeft.Shape == NavigationTileShape.SlopeDownLeft &&
                downLeft.IntersectsLocalRect(12f, 12f, 16f, 16f) &&
                !downLeft.IntersectsLocalRect(0f, 0f, 4f, 4f),
            "slope 2 must preserve its lower-right triangle");

        var upRight = CaptureSlope(3);
        Require(upRight.Shape == NavigationTileShape.SlopeUpRight &&
                upRight.IntersectsLocalRect(0f, 0f, 4f, 4f) &&
                !upRight.IntersectsLocalRect(12f, 12f, 16f, 16f),
            "slope 3 must preserve its upper-left triangle");

        var upLeft = CaptureSlope(4);
        Require(upLeft.Shape == NavigationTileShape.SlopeUpLeft &&
                upLeft.IntersectsLocalRect(12f, 0f, 16f, 4f) &&
                !upLeft.IntersectsLocalRect(0f, 12f, 4f, 16f),
            "slope 4 must preserve its upper-right triangle");
    }

    private static NavigationTile CaptureSlope(byte slope)
        => NavigationTile.Capture(new Terraria.Tile
        {
            type = 1,
            HasTile = true,
            Slope = slope
        });

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}

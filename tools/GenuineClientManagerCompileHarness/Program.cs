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
            RunGatherSurfaceApproachSelfTest();
            RunSurfaceNavigationSelfTest();
            RunSlopeNavigationSelfTest();
            RunSurfaceHazardSelfTest();
            RunLongDistanceSegmentationSelfTest();
            Console.WriteLine("Genuine client navigation selftest passed (surface graph, walk/jump/run-up/fall/platform/rope transitions, steering and tile geometry).");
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
            DateTime.MinValue, DateTime.MinValue, false, false, DateTime.MinValue, 0f, 0f);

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

        GenuineSteeringPlan shortRouteJumpStart = GenuineClientSteering.Compute(
            100, 100, 150, 100, 0f, 0f, grounded: true, obstacleAhead: false,
            now, empty, jumpRequested: true);
        Require(shortRouteJumpStart.Input.Jump && shortRouteJumpStart.Memory.ClimbJumpHeld,
            "even a short graph-planned horizontal jump must hold Jump to match the validated full vanilla arc");

        GenuineSteeringPlan levelJumpStart = GenuineClientSteering.Compute(
            100, 100, 240, 100, 0f, 0f, grounded: true, obstacleAhead: false,
            now, empty, jumpRequested: true);
        Require(levelJumpStart.Input.Jump && levelJumpStart.Memory.ClimbJumpHeld,
            "long same-height surface jump must hold Jump at takeoff");

        GenuineSteeringPlan levelJumpAscent = GenuineClientSteering.Compute(
            120, 95, 240, 100, -4f, 0f, grounded: false, obstacleAhead: false,
            now.AddMilliseconds(100), levelJumpStart.Memory, jumpRequested: true);
        Require(levelJumpAscent.Input.Jump && levelJumpAscent.Memory.ClimbJumpAirborne,
            "same-height jump must keep Jump held during ascent instead of releasing because the target is level");

        GenuineSteeringPlan levelJumpApex = GenuineClientSteering.Compute(
            140, 95, 240, 100, 0.2f, 0f, grounded: false, obstacleAhead: false,
            now.AddMilliseconds(250), levelJumpAscent.Memory, jumpRequested: true);
        Require(!levelJumpApex.Input.Jump && !levelJumpApex.Memory.ClimbJumpHeld,
            "same-height jump must release Jump at the observed apex");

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

        Require(!GenuineClientSteering.IsRunUpReady(8f, 0f, 2.0f, 1, grounded: true),
            "a run-up waypoint must not launch before the validated minimum horizontal speed");
        Require(GenuineClientSteering.IsRunUpReady(8f, 0f, 2.6f, 1, grounded: true),
            "a rightward run-up should launch only after reaching the take-off window at speed");
        Require(GenuineClientSteering.IsRunUpReady(-4f, 0f, -2.6f, -1, grounded: true),
            "a leftward run-up should use the signed horizontal velocity");
        Require(!GenuineClientSteering.IsRunUpReady(8f, 0f, -2.6f, 1, grounded: true) &&
                !GenuineClientSteering.IsRunUpReady(8f, 0f, 2.6f, 1, grounded: false),
            "opposite velocity or an airborne stance must never satisfy the launch gate");
        Require(GenuineClientSteering.SteerForRunUp(20f, 1, grounded: true).Right &&
                GenuineClientSteering.SteerForRunUp(-20f, -1, grounded: true).Left,
            "run-up steering must accelerate in the direction of the following jump");
        Require(GenuineClientSteering.SteerForRunUp(-12f, 1, grounded: true).Left,
            "run-up steering must correct a missed take-off marker instead of running farther off the ledge");
        Require(!GenuineClientSteering.SteerForRunUp(20f, 1, grounded: false).Right,
            "run-up steering must wait for a real grounded state");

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

        // This A* is only a candidate prefilter now. Its reach bounds must not
        // undercut what the genuine surface graph can execute for a naked body.
        ResetSurfaceWorld();
        Terraria.Main.tileSolidTop[2] = true;
        for (int x = 0; x < 96; x++)
            Terraria.Main.tile[x, 40] = new Terraria.Tile { type = 1, HasTile = true };
        for (int x = 30; x <= 36; x++)
            Terraria.Main.tile[x, 34] = new Terraria.Tile { type = 2, HasTile = true };
        var tallPrefilterPlayer = PlayerOnFloor(10, 40);
        var sixTilePrefilter = PathFinder.FindPath(
            tallPrefilterPlayer, new Microsoft.Xna.Framework.Point(10, 38),
            new Microsoft.Xna.Framework.Point(33, 32), allowDigging: false);
        Require(sixTilePrefilter != null,
            "legacy candidate prefilter must not reject a six-tile rise the naked surface graph can execute");

        // Candidate prefilter must also allow the surface graph's safe 20-tile
        // drop budget, while the live graph performs the exact ballistic check.
        ResetSurfaceWorld();
        Terraria.Main.tileSolidTop[2] = true;
        for (int x = 20; x <= 40; x++)
        {
            Terraria.Main.tile[x, 10] = new Terraria.Tile { type = 2, HasTile = true };
            Terraria.Main.tile[x, 28] = new Terraria.Tile { type = 1, HasTile = true };
        }
        var longDropPrefilterPlayer = PlayerOnFloor(30, 10);
        var longDropPrefilter = PathFinder.FindPath(
            longDropPrefilterPlayer, new Microsoft.Xna.Framework.Point(30, 8),
            new Microsoft.Xna.Framework.Point(30, 26), allowDigging: false);
        Require(longDropPrefilter != null,
            "legacy candidate prefilter must not reject an 18-tile safe platform drop handled by the surface graph");
    }

    private static void RunGatherSurfaceApproachSelfTest()
    {
        ResetSurfaceWorld();
        for (int x = 0; x < 96; x++)
            Terraria.Main.tile[x, 25] = new Terraria.Tile { type = 1, HasTile = true };

        // Tree trunk is a non-solid resource target two tiles above the floor.
        Terraria.Main.tile[40, 21] = new Terraria.Tile { type = 2, HasTile = true };
        var player = PlayerOnFloor(5, 25);
        float targetX = 40 * 16f + 8f;
        float targetY = 21 * 16f + 8f;
        var route = SurfaceNavigator.FindRoute(
            player, player.position.X, player.position.Y, 0f, 0f,
            targetX, targetY, 112f, 112f);

        var candidatePrefilter = PathFinder.FindPathToRange(
            player, new Microsoft.Xna.Framework.Point(5, 23),
            new Microsoft.Xna.Framework.Point(40, 21),
            horizontalReachTiles: 7, verticalReachTiles: 7,
            out int candidateExpanded);
        Require(candidatePrefilter != null && candidateExpanded > 0,
            "legacy no-dig goal prefilter must choose a supported stance in range of a solid tree resource");

        var alreadyInReach = PathFinder.FindPathToRange(
            player, new Microsoft.Xna.Framework.Point(5, 23),
            new Microsoft.Xna.Framework.Point(11, 23),
            horizontalReachTiles: 7, verticalReachTiles: 7,
            out int alreadyInReachExpanded);
        Require(alreadyInReach != null && alreadyInReach.Count == 0 && alreadyInReachExpanded == 0,
            "resource prefilter must accept the current stance when already inside interaction range");

        Require(route != null && route.Waypoints.Count > 0,
            "surface graph must find a grounded gather stance for a tree above the floor");

        SurfaceWaypoint stance = route!.Waypoints[^1];
        Require(Math.Abs(stance.CenterX - targetX) <= 112f &&
                Math.Abs((stance.FootY - player.height * 0.5f) - targetY) <= 112f,
            "gather route must end inside the same seven-tile axis-aligned range used by the action");
        Require(stance.FootY == 25 * 16f &&
                stance.MoveKind == SurfaceMoveKind.Walk,
            "tree approach must stop on the actual floor instead of trying to stand at trunk height");
    }

    private static void RunSurfaceNavigationSelfTest()
    {
        // A long, clear floor corridor should remain a walk route. It must not
        // generate dozens of optional jumps between supported surface nodes.
        ResetSurfaceWorld();
        for (int x = 0; x < 96; x++)
            Terraria.Main.tile[x, 40] = new Terraria.Tile { type = 1, HasTile = true };
        var corridorPlayer = PlayerOnFloor(10, 40);
        var corridorRoute = SurfaceNavigator.FindRoute(
            corridorPlayer, corridorPlayer.position.X, corridorPlayer.position.Y, 0f, 0f,
            70 * 16f + 8f, 38 * 16f + 8f, 12f, 16f);
        Require(corridorRoute != null &&
                corridorRoute.Waypoints.Count > 0 &&
                corridorRoute.Waypoints.All(x => x.MoveKind == SurfaceMoveKind.Walk),
            "long supported floor corridor must be planned as continuous Walk edges without unnecessary jump arcs");

        // The live pose overlaps the only supporting block by exactly 2px.
        // The shared collision probe must agree with the route planner, which can
        // now begin from a marginal/airborne pose and find the lower landing.
        ResetSurfaceWorld();
        Terraria.Main.tile[20, 40] = new Terraria.Tile { type = 1, HasTile = true };
        for (int x = 21; x <= 24; x++)
            Terraria.Main.tile[x, 40] = new Terraria.Tile();
        for (int x = 22; x <= 30; x++)
            Terraria.Main.tile[x, 43] = new Terraria.Tile { type = 1, HasTile = true };

        var edgePlayer = new Terraria.Player
        {
            position = new Microsoft.Xna.Framework.Vector2(20 * 16 + 14, 40 * 16 - 42)
        };
        Require(GenuineClientManager.IsGrounded(
                edgePlayer, edgePlayer.position.X, edgePlayer.position.Y, 0f),
            "grounded control must use the same full-width collision probe as route support, including a 2px edge overlap");
        Require(!GenuineClientManager.IsGrounded(
                edgePlayer, edgePlayer.position.X, edgePlayer.position.Y, -1f) &&
                !GenuineClientManager.IsGrounded(
                    edgePlayer, edgePlayer.position.X, edgePlayer.position.Y, 1f),
            "upward or downward client velocity must override residual support overlap when deciding grounded state");
        Require(!GenuineClientManager.IsGrounded(
                edgePlayer, edgePlayer.position.X, edgePlayer.position.Y, 1f),
            "positive client vertical velocity must override a marginal 2px map support and report airborne");
        var edgeRoute = SurfaceNavigator.FindRoute(
            edgePlayer, edgePlayer.position.X, edgePlayer.position.Y, 0f, 0f,
            25 * 16f + 8f, 43 * 16f + 8f - 21f, 12f, 12f);
        Require(edgeRoute != null && edgeRoute.Waypoints.Count > 0,
            "surface graph must recover from a genuine start pose with only a 2px edge support and find the lower landing surface");
        Require(edgeRoute!.Waypoints[^1].MoveKind is SurfaceMoveKind.Fall or SurfaceMoveKind.Walk,
            "edge recovery should terminate on a grounded landing stance");
        var fallingEdgeRoute = SurfaceNavigator.FindRoute(
            edgePlayer, edgePlayer.position.X, edgePlayer.position.Y, 0f, 1f,
            25 * 16f + 8f, 43 * 16f + 8f - 21f, 12f, 12f);
        Require(fallingEdgeRoute != null && fallingEdgeRoute.StartedAirborne,
            "positive client vertical velocity must mark an edge departure airborne even while the tile probe still detects two pixels of support");

        // An airborne start must land on a real lower surface before the graph
        // is allowed to request a later jump. It must not "jump from the air"
        // merely because the initial tile probe still overlaps the ledge.
        ResetSurfaceWorld();
        Terraria.Main.tileSolidTop[2] = true;
        Terraria.Main.tile[20, 40] = new Terraria.Tile { type = 1, HasTile = true };
        for (int x = 22; x <= 38; x++)
            Terraria.Main.tile[x, 43] = new Terraria.Tile { type = 1, HasTile = true };
        for (int x = 32; x <= 38; x++)
            Terraria.Main.tile[x, 37] = new Terraria.Tile { type = 2, HasTile = true };
        var airborneLaunchPlayer = new Terraria.Player
        {
            position = new Microsoft.Xna.Framework.Vector2(20 * 16 + 14, 40 * 16 - 42)
        };
        var fallThenJumpRoute = SurfaceNavigator.FindRoute(
            airborneLaunchPlayer, airborneLaunchPlayer.position.X,
            airborneLaunchPlayer.position.Y, 0f, 1f,
            35 * 16f + 8f, 35 * 16f + 8f, 12f, 16f);
        Require(fallThenJumpRoute != null,
            "surface graph must recover an airborne edge start and route through the lower landing to the raised platform");
        int firstFallIndex = -1;
        int firstJumpIndex = -1;
        for (int i = 0; i < fallThenJumpRoute!.Waypoints.Count; i++)
        {
            if (firstFallIndex < 0 && fallThenJumpRoute.Waypoints[i].MoveKind == SurfaceMoveKind.Fall)
                firstFallIndex = i;
            if (firstJumpIndex < 0 && fallThenJumpRoute.Waypoints[i].MoveKind == SurfaceMoveKind.Jump)
                firstJumpIndex = i;
        }
        Require(firstFallIndex >= 0 && firstJumpIndex > firstFallIndex,
            "an airborne start must execute a fall/landing transition before any subsequent jump edge");

        // Even if the geometric support probe clips a full-width floor, positive
        // post-physics vertical velocity must prevent a direct launch from node 0.
        ResetSurfaceWorld();
        Terraria.Main.tileSolidTop[2] = true;
        for (int x = 0; x < 96; x++)
            Terraria.Main.tile[x, 40] = new Terraria.Tile { type = 1, HasTile = true };
        for (int x = 30; x <= 36; x++)
            Terraria.Main.tile[x, 34] = new Terraria.Tile { type = 2, HasTile = true };
        var velocityAirbornePlayer = PlayerOnFloor(30, 40);
        var velocityAirborneRoute = SurfaceNavigator.FindRoute(
            velocityAirbornePlayer, velocityAirbornePlayer.position.X,
            velocityAirbornePlayer.position.Y, 0f, 1f,
            33 * 16f + 8f, 32 * 16f + 8f, 12f, 16f);
        Require(velocityAirborneRoute != null && velocityAirborneRoute.StartedAirborne &&
                velocityAirborneRoute.Waypoints.Count > 0 &&
                velocityAirborneRoute.Waypoints[0].MoveKind != SurfaceMoveKind.Jump,
            "positive vertical velocity must block the first jump edge even when the map probe still reports full floor support");

        // An isolated one-block obstacle requires a jump, not walking through solid.
        ResetSurfaceWorld();
        for (int x = 0; x < 96; x++)
            Terraria.Main.tile[x, 40] = new Terraria.Tile { type = 1, HasTile = true };
        Terraria.Main.tile[25, 39] = new Terraria.Tile { type = 1, HasTile = true };
        var lowPlayer = PlayerOnFloor(10, 40);
        var obstacleRoute = SurfaceNavigator.FindRoute(
            lowPlayer, lowPlayer.position.X, lowPlayer.position.Y, 0f, 0f,
            38 * 16f + 8f, 40 * 16f - 21f, 12f, 16f,
            out string obstacleDiagnostic);
        string obstacleMoves = obstacleRoute == null
            ? "route=null"
            : "moves=" + string.Join(",", obstacleRoute.Waypoints.Select(
                x => $"{x.MoveKind}@{x.CenterX:0},{x.FootY:0}"));
        Require(obstacleRoute != null &&
                obstacleRoute.Waypoints.All(x =>
                    x.MoveKind is SurfaceMoveKind.Walk or SurfaceMoveKind.Jump),
            "surface graph must cross a one-tile obstacle only by a collision-checked vanilla walk/step-up or jump edge; " +
            obstacleDiagnostic + " " + obstacleMoves);

        var obstacleMap = NavigationMap.Capture(1, 1, 94, 62);
        foreach (var waypoint in obstacleRoute!.Waypoints)
        {
            var topLeft = new Microsoft.Xna.Framework.Vector2(
                waypoint.CenterX - lowPlayer.width * 0.5f,
                waypoint.FootY - lowPlayer.height);
            Require(!obstacleMap.IntersectsSolid(topLeft, lowPlayer.width, lowPlayer.height - 2) &&
                    obstacleMap.HasSupportBelow(
                        new Microsoft.Xna.Framework.Vector2(topLeft.X, topLeft.Y + lowPlayer.height - 1f),
                        lowPlayer.width, 4),
                $"one-block obstacle route contains an unsupported or colliding stance at {waypoint}");
        }

        // A long horizontal gap requires a run-up followed by a real jump.
        ResetSurfaceWorld();
        for (int x = 0; x <= 19; x++)
            Terraria.Main.tile[x, 40] = new Terraria.Tile { type = 1, HasTile = true };
        for (int x = 27; x < 96; x++)
            Terraria.Main.tile[x, 40] = new Terraria.Tile { type = 1, HasTile = true };
        var gapPlayer = PlayerOnFloor(10, 40);
        var gapRoute = SurfaceNavigator.FindRoute(
            gapPlayer, gapPlayer.position.X, gapPlayer.position.Y, 0f, 0f,
            37 * 16f + 8f, 40 * 16f - 21f, 12f, 16f);
        Require(gapRoute != null &&
                gapRoute.Waypoints.Any(x => x.MoveKind == SurfaceMoveKind.RunUp) &&
                gapRoute.Waypoints.Any(x => x.MoveKind == SurfaceMoveKind.Jump),
            "long jump across a gap must include an explicit collision-checked run-up waypoint");

        // The bare character reaches 98.07px (6.12 tiles), not seven full
        // tiles. A one-way platform at row 34 is a valid six-tile landing.
        ResetSurfaceWorld();
        Terraria.Main.tileSolidTop[2] = true;
        for (int x = 0; x < 96; x++)
            Terraria.Main.tile[x, 40] = new Terraria.Tile { type = 1, HasTile = true };
        for (int x = 30; x <= 36; x++)
            Terraria.Main.tile[x, 34] = new Terraria.Tile { type = 2, HasTile = true };
        var tallJumpPlayer = PlayerOnFloor(33, 40);
        var sixTileJumpRoute = SurfaceNavigator.FindRoute(
            tallJumpPlayer, tallJumpPlayer.position.X, tallJumpPlayer.position.Y, 0f, 0f,
            33 * 16f + 8f, 34 * 16f - 21f, 12f, 16f);
        Require(sixTileJumpRoute != null &&
                sixTileJumpRoute.Waypoints.Any(x => x.MoveKind == SurfaceMoveKind.Jump),
            "bare-character surface graph must plan a six-tile vertical jump within its 6.12-tile base reach");

        // Seven full tiles are above the unassisted jump reach and must be
        // rejected unless the character later receives a mobility upgrade.
        // Remove the six-tile platform so it cannot act as an intermediate step.
        for (int x = 30; x <= 36; x++)
        {
            Terraria.Main.tile[x, 34] = new Terraria.Tile();
            Terraria.Main.tile[x, 33] = new Terraria.Tile { type = 2, HasTile = true };
        }
        var sevenTileJumpRoute = SurfaceNavigator.FindRoute(
            tallJumpPlayer, tallJumpPlayer.position.X, tallJumpPlayer.position.Y, 0f, 0f,
            33 * 16f + 8f, 33 * 16f - 21f, 12f, 16f);
        Require(sevenTileJumpRoute == null,
            "bare-character surface graph must reject a seven-tile vertical rise above the vanilla jump envelope");

        // Platform drop-through is a dedicated movement edge and may not be
        // mistaken for walking through a one-way platform.
        ResetSurfaceWorld();
        Terraria.Main.tileSolidTop[2] = true;
        for (int x = 20; x <= 40; x++)
            Terraria.Main.tile[x, 30] = new Terraria.Tile { type = 2, HasTile = true };
        for (int x = 20; x <= 40; x++)
            Terraria.Main.tile[x, 40] = new Terraria.Tile { type = 1, HasTile = true };
        var platformPlayer = PlayerOnFloor(30, 30);
        var platformRoute = SurfaceNavigator.FindRoute(
            platformPlayer, platformPlayer.position.X, platformPlayer.position.Y, 0f, 0f,
            30 * 16f + 8f, 40 * 16f - 21f, 12f, 16f);
        Require(platformRoute != null &&
                platformRoute.Waypoints.Any(x => x.MoveKind == SurfaceMoveKind.DropThrough),
            "route through a one-way platform must explicitly request Down+Jump drop-through");

        // A fall must land on the first intermediate platform, then issue a
        // second drop-through instead of pretending that the lower floor is hit.
        ResetSurfaceWorld();
        Terraria.Main.tileSolidTop[2] = true;
        for (int x = 25; x <= 35; x++)
        {
            Terraria.Main.tile[x, 30] = new Terraria.Tile { type = 2, HasTile = true };
            Terraria.Main.tile[x, 34] = new Terraria.Tile { type = 2, HasTile = true };
            Terraria.Main.tile[x, 40] = new Terraria.Tile { type = 1, HasTile = true };
        }
        var stackedPlatformPlayer = PlayerOnFloor(30, 30);
        var stackedPlatformRoute = SurfaceNavigator.FindRoute(
            stackedPlatformPlayer, stackedPlatformPlayer.position.X, stackedPlatformPlayer.position.Y, 0f, 0f,
            30 * 16f + 8f, 40 * 16f - 21f, 12f, 16f);
        Require(stackedPlatformRoute != null &&
                stackedPlatformRoute.Waypoints.Count(x => x.MoveKind == SurfaceMoveKind.DropThrough) >= 2,
            "fall planning must stop at the first intermediate platform and plan a separate drop-through from it");

        // If navigation begins during an existing jump arc, the initial fall
        // estimate must use the live upward velocity and still allow a safe
        // platform drop after the character regains its footing.
        ResetSurfaceWorld();
        Terraria.Main.tileSolidTop[2] = true;
        for (int x = 20; x <= 40; x++)
        {
            Terraria.Main.tile[x, 10] = new Terraria.Tile { type = 2, HasTile = true };
            Terraria.Main.tile[x, 28] = new Terraria.Tile { type = 1, HasTile = true };
        }
        var risingStartPlayer = PlayerOnFloor(30, 10);
        var risingStartRoute = SurfaceNavigator.FindRoute(
            risingStartPlayer, risingStartPlayer.position.X, risingStartPlayer.position.Y,
            0f, -5f, 30 * 16f + 8f, 28 * 16f - 21f, 12f, 16f);
        Require(risingStartRoute != null && risingStartRoute.StartedAirborne &&
                risingStartRoute.Waypoints.Any(x => x.MoveKind == SurfaceMoveKind.DropThrough),
            "safe fall planning must account for a live upward start velocity and retain the separate platform drop-through action");

        // Rope links a lower floor to an elevated landing surface without assuming
        // wings, hooks, potions or any other mobility effect.
        ResetSurfaceWorld();
        Terraria.Main.tileRope[3] = true;
        for (int x = 25; x <= 35; x++)
            Terraria.Main.tile[x, 40] = new Terraria.Tile { type = 1, HasTile = true };
        for (int y = 21; y <= 39; y++)
            Terraria.Main.tile[30, y] = new Terraria.Tile { type = 3, HasTile = true };
        for (int x = 29; x <= 33; x++)
            Terraria.Main.tile[x, 20] = new Terraria.Tile { type = 2, HasTile = true };
        Terraria.Main.tileSolidTop[2] = true;
        var capturedRope = NavigationTile.Capture(Terraria.Main.tile[30, 21]);
        Require(capturedRope.Active && capturedRope.Rope,
            "server navigation snapshot must recognize an active rope tile");
        var capturedPlatform = NavigationTile.Capture(Terraria.Main.tile[30, 20]);
        Require(capturedPlatform.IsPlatform && capturedPlatform.IsSupportSurface,
            "server navigation snapshot must recognize a one-way platform as a support surface");
        var ropePlayer = PlayerOnFloor(30, 40);
        var ropeRoute = SurfaceNavigator.FindRoute(
            ropePlayer, ropePlayer.position.X, ropePlayer.position.Y, 0f, 0f,
            30 * 16f + 8f, 20 * 16f - 21f, 12f, 16f,
            out string ropeDiagnostic);
        string ropeMoves = ropeRoute == null
            ? "route=null"
            : "moves=" + string.Join(",", ropeRoute.Waypoints.Select(x => x.MoveKind)) +
              " points=" + ropeRoute.Waypoints.Count;
        Require(ropeRoute != null &&
                ropeRoute.Waypoints.Any(x => x.MoveKind == SurfaceMoveKind.Climb),
            "surface graph must use a continuous rope to climb to an elevated platform; " +
            ropeDiagnostic + " " + ropeMoves);

        // A gap in the rope must disconnect the climb graph. The planner may not
        // bridge missing rope rows as if the character could hang in mid-air.
        Terraria.Main.tile[30, 30] = new Terraria.Tile();
        var brokenRopeRoute = SurfaceNavigator.FindRoute(
            ropePlayer, ropePlayer.position.X, ropePlayer.position.Y, 0f, 0f,
            30 * 16f + 8f, 20 * 16f - 21f, 12f, 16f);
        Require(brokenRopeRoute == null,
            "surface graph must reject a rope climb across a missing rope tile");

        // An 18-tile drop stays within the conservative safe budget and must
        // be planned using gravity plus the vanilla terminal fall speed.
        ResetSurfaceWorld();
        Terraria.Main.tileSolidTop[2] = true;
        for (int x = 20; x <= 40; x++)
        {
            Terraria.Main.tile[x, 10] = new Terraria.Tile { type = 2, HasTile = true };
            Terraria.Main.tile[x, 28] = new Terraria.Tile { type = 1, HasTile = true };
        }
        var safeDropPlayer = PlayerOnFloor(30, 10);
        var safeDropRoute = SurfaceNavigator.FindRoute(
            safeDropPlayer, safeDropPlayer.position.X, safeDropPlayer.position.Y, 0f, 0f,
            30 * 16f + 8f, 28 * 16f - 21f, 12f, 16f,
            out string safeDropDiagnostic);
        string safeDropMoves = safeDropRoute == null
            ? "route=null"
            : "moves=" + string.Join(",", safeDropRoute.Waypoints.Select(
                x => $"{x.MoveKind}@{x.CenterX:0},{x.FootY:0}"));
        Require(safeDropRoute != null &&
                safeDropRoute.Waypoints.Any(x => x.MoveKind == SurfaceMoveKind.DropThrough),
            "surface graph must plan a safe 18-tile platform drop using the capped vanilla fall-speed profile; " +
            safeDropDiagnostic + " " + safeDropMoves);

        // A 25-tile vertical fall is above the conservative 20-tile navigation
        // budget (320px). Do not trade an accessible lower floor for fall damage.
        ResetSurfaceWorld();
        Terraria.Main.tileSolidTop[2] = true;
        for (int x = 20; x <= 40; x++)
        {
            Terraria.Main.tile[x, 10] = new Terraria.Tile { type = 2, HasTile = true };
            Terraria.Main.tile[x, 35] = new Terraria.Tile { type = 1, HasTile = true };
        }
        var highDropPlayer = PlayerOnFloor(30, 10);
        var highDropRoute = SurfaceNavigator.FindRoute(
            highDropPlayer, highDropPlayer.position.X, highDropPlayer.position.Y, 0f, 0f,
            30 * 16f + 8f, 35 * 16f - 21f, 12f, 16f);
        Require(highDropRoute == null,
            "surface graph must reject a 25-tile fall that exceeds the 320px bare-character safe-drop budget");

        // A full-height solid wall remains impassable for a bare character.
        ResetSurfaceWorld();
        for (int x = 0; x < 96; x++)
            Terraria.Main.tile[x, 40] = new Terraria.Tile { type = 1, HasTile = true };
        for (int y = 1; y < 63; y++)
            Terraria.Main.tile[25, y] = new Terraria.Tile { type = 1, HasTile = true };
        var blockedPlayer = PlayerOnFloor(10, 40);
        var blockedRoute = SurfaceNavigator.FindRoute(
            blockedPlayer, blockedPlayer.position.X, blockedPlayer.position.Y, 0f, 0f,
            40 * 16f + 8f, 40 * 16f - 21f, 12f, 16f);
        Require(blockedRoute == null,
            "surface graph must reject a full-height solid barrier when no jump/landing path exists");
    }

    private static void RunSlopeNavigationSelfTest()
    {
        // Down-right slope connects a high floor on the left to a low floor
        // on the right. The player-sized stance must clear the solid triangle.
        ResetSurfaceWorld();
        for (int x = 10; x <= 19; x++)
            Terraria.Main.tile[x, 40] = new Terraria.Tile { type = 1, HasTile = true };
        Terraria.Main.tile[20, 40] = new Terraria.Tile { type = 1, HasTile = true, Slope = 1 };
        for (int x = 21; x <= 38; x++)
            Terraria.Main.tile[x, 41] = new Terraria.Tile { type = 1, HasTile = true };
        var downRightPlayer = PlayerOnFloor(15, 40);
        var downRightRoute = SurfaceNavigator.FindRoute(
            downRightPlayer, downRightPlayer.position.X, downRightPlayer.position.Y, 0f, 0f,
            28 * 16f + 8f, 41 * 16f - 21f, 12f, 16f,
            out string downRightDiagnostic);
        string downRightMoves = downRightRoute == null
            ? "route=null"
            : "moves=" + string.Join(",", downRightRoute.Waypoints.Select(
                x => $"{x.MoveKind}@{x.CenterX:0},{x.FootY:0}"));
        Require(downRightRoute != null &&
                downRightRoute.Waypoints.All(x => x.MoveKind == SurfaceMoveKind.Walk),
            "surface graph must walk down a hammered down-right slope without clipping the triangular solid; " +
            downRightDiagnostic + " " + downRightMoves);

        // Down-left slope is the mirror image: a low floor on the left and
        // a high floor on the right.
        ResetSurfaceWorld();
        for (int x = 10; x <= 19; x++)
            Terraria.Main.tile[x, 41] = new Terraria.Tile { type = 1, HasTile = true };
        Terraria.Main.tile[20, 40] = new Terraria.Tile { type = 1, HasTile = true, Slope = 2 };
        for (int x = 21; x <= 38; x++)
            Terraria.Main.tile[x, 40] = new Terraria.Tile { type = 1, HasTile = true };
        var downLeftPlayer = PlayerOnFloor(15, 41);
        var downLeftRoute = SurfaceNavigator.FindRoute(
            downLeftPlayer, downLeftPlayer.position.X, downLeftPlayer.position.Y, 0f, 0f,
            28 * 16f + 8f, 40 * 16f - 21f, 12f, 16f,
            out string downLeftDiagnostic);
        string downLeftMoves = downLeftRoute == null
            ? "route=null"
            : "moves=" + string.Join(",", downLeftRoute.Waypoints.Select(
                x => $"{x.MoveKind}@{x.CenterX:0},{x.FootY:0}"));
        Require(downLeftRoute != null &&
                downLeftRoute.Waypoints.All(x => x.MoveKind == SurfaceMoveKind.Walk),
            "surface graph must walk up a hammered down-left slope without clipping the triangular solid; " +
            downLeftDiagnostic + " " + downLeftMoves);
    }

    private static void RunLongDistanceSegmentationSelfTest()
    {
        const int width = 256;
        const int height = 64;
        Terraria.Main.maxTilesX = width;
        Terraria.Main.maxTilesY = height;
        Terraria.Main.tile = new Terraria.Tile?[width, height];
        Array.Clear(Terraria.Main.tileSolid, 0, Terraria.Main.tileSolid.Length);
        Array.Clear(Terraria.Main.tileSolidTop, 0, Terraria.Main.tileSolidTop.Length);
        Array.Clear(Terraria.Main.tileRope, 0, Terraria.Main.tileRope.Length);
        Array.Clear(Terraria.ID.TileID.Sets.ForAdvancedCollision.ClosedDoors, 0,
            Terraria.ID.TileID.Sets.ForAdvancedCollision.ClosedDoors.Length);
        Terraria.Main.tileSolid[1] = true;
        for (int x = 0; x < width; x++)
        {
            for (int y = 0; y < height; y++)
                Terraria.Main.tile[x, y] = new Terraria.Tile();
            Terraria.Main.tile[x, 40] = new Terraria.Tile { type = 1, HasTile = true };
        }

        var player = PlayerOnFloor(10, 40);
        float actualTargetX = 180 * 16f + 8f;
        float actualTargetY = 40 * 16f - 21f;
        var firstSegment = SurfaceNavigator.FindRoute(
            player, player.position.X, player.position.Y, 0f, 0f,
            actualTargetX, actualTargetY, 12f, 16f);
        Require(firstSegment != null && firstSegment.IsIntermediateSegment,
            "a target farther than the local planning horizon must produce an intermediate segment");
        Require(firstSegment!.Waypoints.Count > 0 &&
                firstSegment.Waypoints[^1].CenterX < actualTargetX - 1000f,
            "the first surface route must end at its local frontier, not pretend it reached a distant target");

        SurfaceWaypoint firstLanding = firstSegment.Waypoints[^1];
        var secondPlayer = new Terraria.Player();
        float secondClientX = firstLanding.CenterX - secondPlayer.width * 0.5f;
        float secondClientY = firstLanding.FootY - secondPlayer.height;
        var secondSegment = SurfaceNavigator.FindRoute(
            secondPlayer, secondClientX, secondClientY, 0f, 0f,
            actualTargetX, actualTargetY, 12f, 16f);
        Require(secondSegment != null && !secondSegment.IsIntermediateSegment,
            "after reaching the first segment endpoint, replanning from live position must resolve the final target");
        Require(secondSegment!.Waypoints.Count > 0 &&
                Math.Abs(secondSegment.Waypoints[^1].CenterX - actualTargetX) <= 12f,
            "the final segment must terminate inside the requested target range");
    }

    private static void RunSurfaceHazardSelfTest()
    {
        // A closed door is a blocking obstacle even when the tile type is not
        // registered as an ordinary solid block.
        ResetSurfaceWorld();
        Terraria.ID.TileID.Sets.ForAdvancedCollision.ClosedDoors[4] = true;
        for (int x = 0; x < 96; x++)
            Terraria.Main.tile[x, 40] = new Terraria.Tile { type = 1, HasTile = true };
        for (int y = 2; y <= 62; y++)
            Terraria.Main.tile[25, y] = new Terraria.Tile { type = 4, HasTile = true };
        var doorPlayer = PlayerOnFloor(10, 40);
        var doorRoute = SurfaceNavigator.FindRoute(
            doorPlayer, doorPlayer.position.X, doorPlayer.position.Y, 0f, 0f,
            40 * 16f + 8f, 40 * 16f - 21f, 12f, 16f);
        Require(doorRoute == null,
            "surface graph must treat a closed door as blocking even when its tile type is not a solid block");

        // Actuated solids are nonblocking in Terraria. The graph must not
        // invent a wall or omit a valid straight route through them.
        ResetSurfaceWorld();
        for (int x = 0; x < 96; x++)
            Terraria.Main.tile[x, 40] = new Terraria.Tile { type = 1, HasTile = true };
        for (int y = 2; y <= 62; y++)
            Terraria.Main.tile[25, y] = new Terraria.Tile
            {
                type = 1,
                HasTile = true,
                Inactive = true
            };
        var actuatedPlayer = PlayerOnFloor(10, 40);
        var actuatedRoute = SurfaceNavigator.FindRoute(
            actuatedPlayer, actuatedPlayer.position.X, actuatedPlayer.position.Y, 0f, 0f,
            40 * 16f + 8f, 40 * 16f - 21f, 12f, 16f);
        Require(actuatedRoute != null &&
                actuatedRoute.Waypoints.All(x => x.MoveKind == SurfaceMoveKind.Walk),
            "surface graph must ignore actuated blocks and preserve the supported straight route");

        // Lava remains hazardous even when the underlying floor is solid.
        // A broad lava field wider than the bare character's jump envelope
        // must not be treated as walkable support or a safe landing region.
        ResetSurfaceWorld();
        for (int x = 0; x < 25; x++)
            Terraria.Main.tile[x, 40] = new Terraria.Tile { type = 1, HasTile = true };
        for (int x = 25; x <= 43; x++)
            Terraria.Main.tile[x, 40] = new Terraria.Tile
            {
                type = 1,
                HasTile = true,
                liquid = byte.MaxValue,
                LiquidType = 1
            };
        for (int x = 44; x < 96; x++)
            Terraria.Main.tile[x, 40] = new Terraria.Tile { type = 1, HasTile = true };
        var lavaPlayer = PlayerOnFloor(10, 40);
        var lavaRoute = SurfaceNavigator.FindRoute(
            lavaPlayer, lavaPlayer.position.X, lavaPlayer.position.Y, 0f, 0f,
            60 * 16f + 8f, 40 * 16f - 21f, 12f, 16f);
        Require(lavaRoute == null,
            "surface graph must reject a broad lava field wider than the bare-character jump envelope");
    }

    private static void ResetSurfaceWorld()
    {
        Terraria.Main.maxTilesX = 96;
        Terraria.Main.maxTilesY = 64;
        Terraria.Main.tile = new Terraria.Tile?[96, 64];
        Array.Clear(Terraria.Main.tileSolid, 0, Terraria.Main.tileSolid.Length);
        Array.Clear(Terraria.Main.tileSolidTop, 0, Terraria.Main.tileSolidTop.Length);
        Array.Clear(Terraria.Main.tileRope, 0, Terraria.Main.tileRope.Length);
        Array.Clear(Terraria.ID.TileID.Sets.ForAdvancedCollision.ClosedDoors, 0,
            Terraria.ID.TileID.Sets.ForAdvancedCollision.ClosedDoors.Length);
        Terraria.Main.tileSolid[1] = true;
        Terraria.Main.tileSolidTop[2] = false;
        Terraria.Main.tileRope[3] = true;
        for (int x = 0; x < 96; x++)
            for (int y = 0; y < 64; y++)
                Terraria.Main.tile[x, y] = new Terraria.Tile();
    }

    private static Terraria.Player PlayerOnFloor(int centerTileX, int supportTileY)
        => new()
        {
            position = new Microsoft.Xna.Framework.Vector2(
                centerTileX * 16 + 8 - 10,
                supportTileY * 16 - 42)
        };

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

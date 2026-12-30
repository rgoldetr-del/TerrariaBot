using FakePlayer;

internal static class Program
{
    private static int Main()
    {
        try
        {
            RunSelfTest();
            RunJumpPhysicsModelSelfTest();
            RunJumpHorizontalReachSelfTest();
            RunRunUpLaunchWindowSelfTest();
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
        var empty = new GenuineSteeringMemory(DateTime.MinValue, false, false, DateTime.MinValue);

        GenuineSteeringPlan right = GenuineClientSteering.Compute(
            100, 300, 0f, 20, grounded: true, now, empty);
        Require(right.Input.Right && !right.Input.Left && !right.Input.Jump,
            "a Walk waypoint should move right without requesting a jump");

        GenuineSteeringPlan left = GenuineClientSteering.Compute(
            300, 100, 0f, 20, grounded: true, now, empty);
        Require(left.Input.Left && !left.Input.Right && !left.Input.Jump,
            "a Walk waypoint should move left without requesting a jump");

        GenuineSteeringPlan atTarget = GenuineClientSteering.Compute(
            100, 110, 0f, 20, grounded: true, now, empty);
        Require(!atTarget.Input.Left && !atTarget.Input.Right && !atTarget.Input.Jump,
            "inside the waypoint stop distance the controller must release horizontal movement");

        GenuineSteeringPlan noReactiveJump = GenuineClientSteering.Compute(
            100, 300, 0f, 20, grounded: true, now, empty, jumpRequested: false);
        Require(!noReactiveJump.Input.Jump,
            "the controller must never invent a jump without a graph-planned Jump edge");

        GenuineSteeringPlan shortRouteJumpStart = GenuineClientSteering.Compute(
            100, 150, 0f, 0f, grounded: true, now, empty, jumpRequested: true);
        Require(shortRouteJumpStart.Input.Jump && shortRouteJumpStart.Memory.JumpHeld,
            "a short graph-planned Jump edge must hold the real Jump key");

        GenuineSteeringPlan levelJumpStart = GenuineClientSteering.Compute(
            100, 240, 0f, 0f, grounded: true, now, empty, jumpRequested: true);
        Require(levelJumpStart.Input.Jump && levelJumpStart.Memory.JumpHeld,
            "a long same-height surface jump must hold Jump at takeoff");

        GenuineSteeringPlan levelJumpAscent = GenuineClientSteering.Compute(
            120, 240, -4f, 0f, grounded: false,
            now.AddMilliseconds(100), levelJumpStart.Memory, jumpRequested: true);
        Require(levelJumpAscent.Input.Jump &&
                levelJumpAscent.Memory.JumpHeld &&
                levelJumpAscent.Memory.JumpAirborne,
            "Jump must remain held while the real client is ascending");

        // Even after passing the target's vertical coordinate, the validated
        // held-jump profile remains active until the measured apex.
        GenuineSteeringPlan targetHeightBeforeApex = GenuineClientSteering.Compute(
            130, 240, -1.5f, 0f, grounded: false,
            now.AddMilliseconds(200), levelJumpAscent.Memory, jumpRequested: true);
        Require(targetHeightBeforeApex.Input.Jump && targetHeightBeforeApex.Memory.JumpHeld,
            "passing the destination height before the apex must not shorten the validated jump arc");

        GenuineSteeringPlan levelJumpApex = GenuineClientSteering.Compute(
            140, 240, 0.2f, 0f, grounded: false,
            now.AddMilliseconds(300), targetHeightBeforeApex.Memory, jumpRequested: true);
        Require(!levelJumpApex.Input.Jump && !levelJumpApex.Memory.JumpHeld,
            "Jump must release only at the observed apex for a level jump");

        GenuineSteeringPlan airborneNoRestart = GenuineClientSteering.Compute(
            150, 240, 1.5f, 0f, grounded: false,
            now.AddMilliseconds(450), levelJumpApex.Memory, jumpRequested: true);
        Require(!airborneNoRestart.Input.Jump,
            "a graph-planned jump must not restart while the character remains airborne");

        GenuineSteeringPlan afterLanding = GenuineClientSteering.Compute(
            160, 240, 0f, 0f, grounded: true,
            now.AddMilliseconds(700), airborneNoRestart.Memory, jumpRequested: true);
        Require(afterLanding.Input.Jump && afterLanding.Memory.JumpHeld,
            "a new jump edge may start only after grounded telemetry and the retry delay");

        GenuineSteeringPlan failedLaunchTimeout = GenuineClientSteering.Compute(
            100, 150, 0f, 0f, grounded: true,
            now.AddMilliseconds(1000), shortRouteJumpStart.Memory, jumpRequested: true);
        Require(!failedLaunchTimeout.Input.Jump && !failedLaunchTimeout.Memory.JumpHeld,
            "a graph jump must release after the safety timeout if Terraria never starts the jump");

        float brakingStop = GenuineClientSteering.GetBrakingStopDistance(20f, 30f, 4f);
        Require(brakingStop >= 35f && brakingStop <= 36f,
            "motion toward a waypoint should increase the stopping margin");
        Require(GenuineClientSteering.GetBrakingStopDistance(20f, 30f, -4f) == 20f,
            "velocity away from a waypoint must not enlarge the stopping margin");
        Require(GenuineClientSteering.GetBrakingStopDistance(20f, 80f, 4f) < 80f,
            "braking margin must not stop the player too early on a long segment");

        Require(GenuineClientSteering.ResourceInteractionRangePixels == 80f,
            "resource routes and gather input must use the conservative five-tile interaction envelope");
        Require(GenuineClientSteering.ShouldInterruptWorkOrder("gather", hostileNearby: true, emergencyHealing: false) &&
                GenuineClientSteering.ShouldInterruptWorkOrder("mine", hostileNearby: false, emergencyHealing: true),
            "gathering/mining must yield to a nearby hostile or an emergency heal");
        Require(!GenuineClientSteering.ShouldInterruptWorkOrder("explore", hostileNearby: false, emergencyHealing: false) &&
                !GenuineClientSteering.ShouldInterruptWorkOrder("fight", hostileNearby: true, emergencyHealing: true) &&
                !GenuineClientSteering.ShouldInterruptWorkOrder("goto", hostileNearby: true, emergencyHealing: true),
            "safe work should remain stable, while an active fight or explicit goto must not be stolen by work interruption");

        float stalledWaypointStop = GenuineClientSteering.GetWaypointBrakingStopDistance(
            18f, 16.8f, 0f);
        Require(stalledWaypointStop < 16.8f &&
                stalledWaypointStop == GenuineClientSteering.WaypointHorizontalArrivalTolerance - 1f,
            "a stopped player 16.8px from a waypoint must not sit inside an 18px braking dead zone outside the 14px arrival envelope");
        GenuineSteeringPlan stalledWaypointRecovery = GenuineClientSteering.Compute(
            100f, 116.8f, 0f, stalledWaypointStop,
            grounded: true, now, empty);
        Require(stalledWaypointRecovery.Input.Right,
            "the controller must keep driving toward an unconsumed waypoint when horizontal progress has stopped");

        float lowSpeedWaypointStop = GenuineClientSteering.GetWaypointBrakingStopDistance(
            18f, 16.8f, 0.4f);
        Require(lowSpeedWaypointStop < 16.8f,
            "a nearly stationary player must also escape the waypoint dead zone");

        float movingWaypointStop = GenuineClientSteering.GetWaypointBrakingStopDistance(
            18f, 30f, 4f);
        Require(movingWaypointStop == GenuineClientSteering.GetBrakingStopDistance(18f, 30f, 4f) &&
                movingWaypointStop > 30f,
            "momentum-based braking must remain enabled while the player is moving toward the waypoint");

        Require(!GenuineClientSteering.IsRunUpReady(8f, 0f, 2.0f, 1, grounded: true),
            "a run-up must not launch before reaching the required horizontal speed");
        Require(GenuineClientSteering.IsRunUpReady(8f, 0f, 2.6f, 1, grounded: true),
            "rightward run-up should launch only inside the take-off window at speed");
        Require(GenuineClientSteering.IsRunUpReady(-4f, 0f, -2.6f, -1, grounded: true),
            "leftward run-up should use signed horizontal velocity");
        Require(!GenuineClientSteering.IsRunUpReady(8f, 0f, -2.6f, 1, grounded: true) &&
                !GenuineClientSteering.IsRunUpReady(8f, 0f, 2.6f, 1, grounded: false),
            "opposite velocity or an airborne stance must never satisfy the launch gate");
        Require(GenuineClientSteering.SteerForRunUp(20f, 1, grounded: true).Right &&
                GenuineClientSteering.SteerForRunUp(-20f, -1, grounded: true).Left,
            "run-up steering must accelerate in the direction of the following jump");
        Require(GenuineClientSteering.SteerForRunUp(-12f, 1, grounded: true).Left,
            "run-up steering must correct a missed take-off marker instead of running off the ledge");
        Require(!GenuineClientSteering.SteerForRunUp(20f, 1, grounded: false).Right,
            "run-up steering must wait for a real grounded state");

        Require(!GenuineClientSteering.ShouldSelectHotbar(9, 2, 9, 2),
            "same order and slot should not pulse hotbar again");
        Require(GenuineClientSteering.ShouldSelectHotbar(9, 2, 9, 4),
            "changed gather tool should reselect the slot even when order sequence is unchanged");
        Require(GenuineClientSteering.ShouldSelectHotbar(9, 2, 10, 2),
            "a new order must select its hotbar slot even when the slot is unchanged");

        Require(!GenuineClientSteering.ShouldTerminateRouteAfterPlanningFailure(2) &&
                GenuineClientSteering.ShouldTerminateRouteAfterPlanningFailure(3),
            "a route with no valid graph path must stop retrying after three failed plans");
        Require(!GenuineClientSteering.ShouldTerminateRouteAfterStuckReplan(3) &&
                GenuineClientSteering.ShouldTerminateRouteAfterStuckReplan(4),
            "a stalled physical route must stop after its bounded recovery budget");
        Require(GenuineClientSteering.IsAdapterInputBlocked("blocked") &&
                GenuineClientSteering.IsAdapterInputBlocked("BLOCKED") &&
                !GenuineClientSteering.IsAdapterInputBlocked("active") &&
                !GenuineClientSteering.IsAdapterInputBlocked("active_use_blocked"),
            "only a full adapter block must pause navigation; partial use-item blocking must preserve movement");
    }

    private static void RunJumpPhysicsModelSelfTest()
    {
        Require(Math.Abs(SurfaceNavigator.BaseJumpHeightPixels - 98.07f) < 0.001f,
            "the discrete vanilla base-jump phases (16 held ticks, then 11 gravity ticks) must sum to 98.07px");
    }

    private static void RunJumpHorizontalReachSelfTest()
    {
        float fromRest = SurfaceNavigator.CalculateBaseJumpHorizontalDistance(0f, 31f);
        float fromLaunchSpeed = SurfaceNavigator.CalculateBaseJumpHorizontalDistance(2.5f, 31f);
        Require(Math.Abs(fromRest - 39.68f) < 0.001f,
            "a jump without a run-up must use vanilla 0.08px/tick² acceleration from rest (39.68px in 31 frames)");
        Require(Math.Abs(fromLaunchSpeed - 77.5f) < 0.001f,
            "a validated 2.5px/tick run-up launch must retain the conservative constant-speed reach envelope");

        // A bare character at rest cannot jump diagonally across this gap while
        // rising almost six tiles: the vertical flight is only about 30 frames,
        // and horizontal acceleration covers less than 40px. The previous
        // dx/2.5 shortcut incorrectly admitted this 64px transition.
        ResetSurfaceWorld();
        Terraria.Main.tileSolidTop[2] = true;
        // Two adjacent floor tiles give the start a stable player-sized stance,
        // but the 32px support corridor is too short to manufacture a 48px run-up.
        Terraria.Main.tile[19, 40] = new Terraria.Tile { type = 1, HasTile = true };
        Terraria.Main.tile[20, 40] = new Terraria.Tile { type = 1, HasTile = true };
        for (int x = 24; x <= 30; x++)
            Terraria.Main.tile[x, 34] = new Terraria.Tile { type = 2, HasTile = true };

        var player = PlayerOnFloor(19, 40);
        player.position = new Microsoft.Xna.Framework.Vector2(
            player.position.X + 8f, player.position.Y); // Center the 20px hitbox at the floor tile's right edge.
        float targetCenterX = 24 * 16f;
        float targetCenterY = 34 * 16f - player.height * 0.5f;
        var fromRestRoute = SurfaceNavigator.FindRoute(
            player, player.position.X, player.position.Y, 0f, 0f,
            targetCenterX, targetCenterY, 12f, 16f, out string restDiagnostic);
        Require(fromRestRoute == null,
            "surface graph must reject a 64px near-maximum-rise jump from rest when vanilla air acceleration can cover only about 40px; " +
            restDiagnostic + (fromRestRoute == null ? string.Empty : " route=[" +
                string.Join(";", fromRestRoute.Waypoints) + "]"));

        var launchedRoute = SurfaceNavigator.FindRoute(
            player, player.position.X, player.position.Y, 2.5f, 0f,
            targetCenterX, targetCenterY, 12f, 16f, out string launchedDiagnostic);
        Require(launchedRoute != null &&
                launchedRoute.Waypoints.Any(x => x.MoveKind == SurfaceMoveKind.Jump),
            "the same jump may be accepted when live telemetry confirms launch speed from a stable stance; " +
            launchedDiagnostic);
    }

    private static void RunRunUpLaunchWindowSelfTest()
    {
        Require(Math.Abs(GenuineClientSteering.RunUpLaunchTolerancePixels - 18f) < 0.001f,
            "planner and controller must share the same 18px run-up launch window");
        Require(Math.Abs(SurfaceNavigator.CalculateEarliestRunUpLaunchOffset(48f, 0f) - 42.18f) < 0.001f,
            "from rest, a 48px run-up must retain enough supported runway to reach 2.5px/tick");
        Require(Math.Abs(SurfaceNavigator.CalculateEarliestRunUpLaunchOffset(48f, 2.5f) - 30f) < 0.001f,
            "with launch speed already ready, the controller may start at the 18px window boundary");
        Require(SurfaceNavigator.CalculateEarliestRunUpLaunchOffset(0f, 0f) == 0f,
            "a transition without a RunUp marker must not manufacture a run-up distance");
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
            37 * 16f + 8f, 40 * 16f - 21f, 12f, 16f,
            out string gapDiagnostic);
        Require(gapRoute != null &&
                gapRoute.Waypoints.Any(x => x.MoveKind == SurfaceMoveKind.RunUp) &&
                gapRoute.Waypoints.Any(x => x.MoveKind == SurfaceMoveKind.Jump),
            "long jump across a gap must include an explicit collision-checked run-up waypoint; " +
            gapDiagnostic + (gapRoute == null ? string.Empty : " route=[" +
                string.Join(";", gapRoute.Waypoints) + "]"));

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

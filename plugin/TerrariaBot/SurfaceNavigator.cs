using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using Terraria;

namespace FakePlayer;

internal enum SurfaceMoveKind : byte
{
    Walk,
    RunUpStart,
    RunUp,
    Takeoff,
    Jump,
    Fall,
    DropThrough,
    Climb
}

internal readonly record struct SurfaceWaypoint(
    float CenterX,
    float FootY,
    SurfaceMoveKind MoveKind,
    float MinimumLaunchSpeed = 0f);

internal readonly record struct SurfaceRouteEdge(
    float FromCenterX,
    float FromFootY,
    float ToCenterX,
    float ToFootY,
    SurfaceMoveKind MoveKind,
    bool RequiresEngineConfirmation = false,
    float LandingCenterX = float.NaN,
    float LandingFootY = float.NaN)
{
    // ToCenter/ToFoot retain the graph node used by stable learning keys.
    // A jump may land at a one-pixel edge-contact stance; live waypoint mapping
    // and engine evidence use that actual contact coordinate instead.
    internal float EffectiveLandingCenterX =>
        float.IsFinite(LandingCenterX) ? LandingCenterX : ToCenterX;
    internal float EffectiveLandingFootY =>
        float.IsFinite(LandingFootY) ? LandingFootY : ToFootY;
}

internal sealed class SurfaceRouteResult
{
    internal IReadOnlyList<SurfaceWaypoint> Waypoints { get; }
    internal IReadOnlyList<SurfaceRouteEdge> TransitionEdges { get; }
    internal int ExpandedNodes { get; }
    internal int SurfaceCount { get; }
    internal bool StartedAirborne { get; }
    internal bool IsIntermediateSegment { get; }
    internal bool IsPartialFrontier { get; }
    internal bool IsEngineVerificationSegment { get; }
    internal int EngineVerifiedCandidateEdges =>
        TransitionEdges.Count(edge => edge.RequiresEngineConfirmation);
    internal string PathTrace { get; }
    internal int MapMinX { get; }
    internal int MapMinY { get; }
    internal int MapMaxX { get; }
    internal int MapMaxY { get; }
    internal ulong WorldFingerprint { get; }

    internal SurfaceRouteResult(
        IReadOnlyList<SurfaceWaypoint> waypoints,
        IReadOnlyList<SurfaceRouteEdge> transitionEdges,
        int expandedNodes,
        int surfaceCount,
        bool startedAirborne,
        bool isIntermediateSegment,
        bool isPartialFrontier,
        bool isEngineVerificationSegment,
        string pathTrace,
        NavigationMap map)
    {
        Waypoints = waypoints;
        TransitionEdges = transitionEdges;
        ExpandedNodes = expandedNodes;
        SurfaceCount = surfaceCount;
        StartedAirborne = startedAirborne;
        IsIntermediateSegment = isIntermediateSegment;
        IsPartialFrontier = isPartialFrontier;
        IsEngineVerificationSegment = isEngineVerificationSegment;
        PathTrace = pathTrace;
        MapMinX = map.MinX;
        MapMinY = map.MinY;
        MapMaxX = map.MaxX;
        MapMaxY = map.MaxY;
        WorldFingerprint = map.Fingerprint;
    }
}

/// <summary>
/// Surface-graph navigation for the genuine Terraria client.
/// Nodes are player-sized stances on actual block/platform surfaces (plus rope
/// traversal points), not tile-center cells. Body clearance and solid support
/// use Terraria's collision kernel. Ordinary edges pass strict geometric checks;
/// explicitly tagged provisional jump edges are hypotheses and must be confirmed
/// by the live client's real movement before learning marks them good.
/// This class plans only; it never writes Player.position or Player.velocity.
/// </summary>
internal static class SurfaceNavigator
{
    private const int HorizontalCellStep = 8;
    private const int SurfaceNodeSampleStep = 4;
    private const int MaxExpandedNodes = 25000;
    private const int MaxSurfaceNodes = 18000;
    private const float MaxSegmentSpanPixels = 96f * 16f;
    // Long-trip segments may terminate at a nearby reachable stance instead
    // of requiring the exact point on the straight line to the distant goal.
    // The next segment is then replanned from the observed client pose.
    private const float IntermediateSegmentHorizontalDetourPixels = 32f * 16f;
    private const float IntermediateSegmentVerticalDetourPixels = 12f * 16f;
    private const float MaximumVerticalWaypointArrivalTolerance = 12f;
    private const float BaseJumpSpeed = 5.01f;
    private const int BaseJumpDuration = 15;
    private const float GravityEnvelope = 0.4f;
    private const float BaseRunAcceleration = 0.08f;
    private const int HeldJumpTicks = BaseJumpDuration + 1;
    private const int DecelerationJumpTicks = 11;
    private const float JumpPhaseOneSpeed = BaseJumpSpeed - GravityEnvelope;
    private const float JumpPhaseTwoStartSpeed = BaseJumpSpeed - GravityEnvelope * 2f;
    private const float JumpPhaseOneHeight = HeldJumpTicks * JumpPhaseOneSpeed;
    // Derive the apex from the discrete vanilla phases instead of keeping a
    // second hard-coded copy of the 98.07px base-jump result.
    private static readonly float MaxJumpHeight = CalculateBaseJumpApexHeight();
    private const float JumpApexTime = HeldJumpTicks + DecelerationJumpTicks;

    internal static float BaseJumpHeightPixels => MaxJumpHeight;

    private static float CalculateBaseJumpApexHeight()
    {
        float height = JumpPhaseOneHeight;
        for (float upwardSpeed = JumpPhaseTwoStartSpeed;
             upwardSpeed > 0f;
             upwardSpeed -= GravityEnvelope)
        {
            height += upwardSpeed;
        }
        return height;
    }

    internal static float CalculateBaseJumpHorizontalDistance(float initialSpeed, float frames)
    {
        if (!float.IsFinite(initialSpeed) || !float.IsFinite(frames) || frames <= 0f)
            return 0f;

        // Model horizontal movement from the speed actually observed at takeoff.
        // A RunUp waypoint may move the takeoff pose closer to the edge, but
        // it never adds hypothetical launch speed or increases jump range.
        return GenuineClientSteering.CalculateRunDistance(
            initialSpeed, frames, BaseRunAcceleration, RunSpeedEnvelope);
    }
    private const float MaxJumpHorizontal = 176f;
    private const float JumpLandingBacktrackProbePixels = 8f;
    private const float MaxSafeDrop = 320f;
    private const float WalkHeightDelta = 18f;
    private const float MaximumRunUpDistance = 64f;
    // Base naked-client run cap observed by the genuine 1.4.6.2 adapter.
    // Keep the minimum launch gate separate: air control continues accelerating
    // from 2.5 px/tick toward the 3.0 px/tick run cap.
    private const float RunSpeedEnvelope = 3f;
    private const float MinimumRunUpLaunchSpeed = GenuineClientSteering.MinimumRunUpLaunchSpeed;
    // A short but genuinely supported runway can still improve a jump even
    // when it cannot reach the preferred 2px/tick run-up speed gate.
    private const float MinimumSupportedRunUpSpeed = 1.0f;
    // Terraria collision accepts a genuine one-pixel AABB overlap at the
    // landing edge. Requiring a wider overlap shortens the validated jump range
    // and incorrectly rejects the vanilla ten-tile gap. EdgeSupport still
    // requires an actual support sample and PoseClear still rejects body contact.
    private const float LandingEdgeOverlapPixels = 1f;
    // Provisional jumps use live steering, not the strict analytical arc test.
    // Aim a few pixels into solid support to tolerate a final braking tick.
    private const float EngineCandidateLandingOverlapPixels = 4f;
    private const float MaxFallSpeed = 10f;
    private const float MaxFallFrames = 90f;
    // Provisional jump candidates are deliberately much more expensive than
    // edges that pass the strict analytical filter. They are considered only
    // when production explicitly enables live-engine confirmation.
    private const float EngineVerifiedJumpPenalty = 2048f;
    private const float EngineVerifiedJumpFailurePenalty = 64f;
    private const int MaxEngineVerifiedJumpCandidateAttempts = 128;
    private readonly record struct Node(
        float X,
        float FootY,
        int SupportX,
        int SupportY,
        bool Platform,
        bool Rope,
        bool Slope,
        bool EdgeSupport = false);

    internal static SurfaceRouteResult? FindRoute(
        Player player,
        float clientX,
        float clientY,
        float velocityX,
        float velocityY,
        float targetX,
        float targetY,
        float rangeX,
        float rangeY)
        => FindRoute(player, clientX, clientY, velocityX, velocityY,
            targetX, targetY, rangeX, rangeY, out _);

    internal static SurfaceRouteResult? FindRoute(
        Player player,
        float clientX,
        float clientY,
        float velocityX,
        float velocityY,
        float targetX,
        float targetY,
        float rangeX,
        float rangeY,
        out string diagnostic,
        NavigationLearningSnapshot? learning = null,
        bool allowPartialFrontier = false,
        bool allowEngineVerifiedJumps = false,
        bool forceEngineVerifiedJumpCandidates = false)
    {
        diagnostic = "invalid input";
        if (player == null || player.width <= 0 || player.height <= 0 ||
            !float.IsFinite(clientX) || !float.IsFinite(clientY) ||
            !float.IsFinite(velocityX) || !float.IsFinite(velocityY) ||
            !float.IsFinite(targetX) || !float.IsFinite(targetY))
            return null;

        float startCenterX = clientX + player.width * 0.5f;
        float startFootY = clientY + player.height;
        float startCenterY = startFootY - player.height * 0.5f;
        float originalTargetX = targetX;
        float originalTargetY = targetY;
        float deltaTargetX = targetX - startCenterX;
        float deltaTargetY = targetY - startCenterY;
        float targetSpan = Math.Max(Math.Abs(deltaTargetX), Math.Abs(deltaTargetY));
        bool intermediateSegment = targetSpan > MaxSegmentSpanPixels;

        // Waypoint consumption happens before the client checks the original
        // target envelope. Require the final graph node to sit inside that
        // envelope by at least the largest possible terminal waypoint tolerance.
        float terminalRangeX = GenuineClientSteering.GetRouteTerminalRange(
            rangeX, GenuineClientSteering.WaypointHorizontalArrivalTolerance);
        float terminalRangeY = GenuineClientSteering.GetRouteTerminalRange(
            rangeY, MaximumVerticalWaypointArrivalTolerance);
        if (intermediateSegment)
        {
            // A route segment can use an alternate nearby landing surface if
            // the direct-line point is blocked by a wall, gap or hazardous area.
            // Keep the target envelope inside the map's 72-tile horizontal and
            // 40-tile vertical search margins, and require forward progress by
            // retaining the 96-tile segment anchor.
            terminalRangeX = Math.Max(
                terminalRangeX, IntermediateSegmentHorizontalDetourPixels);
            terminalRangeY = Math.Max(
                terminalRangeY, IntermediateSegmentVerticalDetourPixels);

            float scale = MaxSegmentSpanPixels / targetSpan;
            targetX = startCenterX + deltaTargetX * scale;
            targetY = startCenterY + deltaTargetY * scale;
        }

        if (!WorldGen.InWorld((int)(startCenterX / 16f), (int)(startFootY / 16f), 4))
        {
            diagnostic = "start outside navigation bounds";
            return null;
        }

        int minX = Math.Max(1, (int)Math.Floor(Math.Min(startCenterX, targetX) / 16f) - 72);
        int maxX = Math.Min(Main.maxTilesX - 2, (int)Math.Ceiling(Math.Max(startCenterX, targetX) / 16f) + 72);
        int minY = Math.Max(2, (int)Math.Floor(Math.Min(startFootY, targetY) / 16f) - 40);
        int maxY = Math.Min(Main.maxTilesY - 2, (int)Math.Ceiling(Math.Max(startFootY, targetY) / 16f) + 40);
        if (maxX <= minX || maxY <= minY)
        {
            diagnostic = "empty navigation bounds";
            return null;
        }

        NavigationMap map = NavigationMap.Capture(minX - 2, minY - 3, maxX + 2, maxY + 3);
        var nodes = new List<Node>(4096);
        var columns = new Dictionary<int, List<int>>();
        var unique = new HashSet<long>();

        // Node 0 is the exact live client pose. It may be marginally supported or
        // airborne; transitions out of it are checked with the same swept-body
        // tests as every other edge. This removes the old "must begin on a tile"
        // assumption that stranded the bot at map edges.
        bool startOnRope = IntersectsRope(
            player, map, clientX, clientY);
        FindSupportTile(map, startCenterX, startFootY, player.width,
            out int startSupportX, out int startSupportY, out bool startPlatform, out bool startSlope);
        if (startOnRope)
        {
            // Preserve real rope contact on the exact live-pose node.
            startSupportX = -1;
            startSupportY = -1;
            startPlatform = false;
            startSlope = false;
        }
        AddNode(nodes, columns, unique,
            new Node(startCenterX, startFootY, startSupportX, startSupportY,
                startPlatform, startOnRope, startSlope), force: true);

        BuildSurfaceNodes(player, map, nodes, columns, unique);
        int surfaceNodes = nodes.Count - 1;
        BuildRopeNodes(player, map, nodes, columns, unique);
        int ropeNodes = nodes.Count - surfaceNodes - 1;

        if (nodes.Count <= 1)
        {
            diagnostic = $"nodes=0 surfaceNodes={surfaceNodes} ropeNodes={ropeNodes}";
            return null;
        }

        bool startedAirborne = IsAirborneStart(player, map,
            clientX, clientY, velocityY);

        int count = nodes.Count;
        var costs = new float[count];
        var parents = new int[count];
        var parentMoves = new SurfaceMoveKind[count];
        var parentRequiresEngineConfirmation = new bool[count];
        var closed = new bool[count];
        Array.Fill(costs, float.PositiveInfinity);
        Array.Fill(parents, -1);
        // Lazy A*: an edge is queued with its cheapest possible cost and the physics
        // checks run only if it can still improve the node when dequeued.
        // From = -1 marks a node whose cost is already validated.
        var open = new PriorityQueue<(int Node, int From), float>();
        costs[0] = 0f;
        open.Enqueue((0, -1), Heuristic(nodes[0], targetX, targetY, terminalRangeX, terminalRangeY));

        int expanded = 0;
        int goalIndex = -1;
        int walkEdges = 0;
        int jumpEdges = 0;
        int fallEdges = 0;
        int climbEdges = 0;
        var expandedTrail = new List<string>(8);
        string lastFallRejection = string.Empty;
        int candidatePairs = 0;
        int geometricPrunes = 0;
        int costPrunes = 0;
        int transitionAttempts = 0;
        int transitionRejections = 0;
        int engineCandidateAttempts = 0;
        var rejectionCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        var bestRejectedEdges = new List<(float Score, string Detail)>(4);
        float bestReachableScore = float.PositiveInfinity;
        string nearestReachableNode = "none";
        while (open.Count > 0 && expanded < MaxExpandedNodes)
        {
            (int queuedIndex, int pendingFrom) = open.Dequeue();
            if (closed[queuedIndex])
                continue;

            if (pendingFrom >= 0)
            {
                int currentIndex = pendingFrom;
                int nextIndex = queuedIndex;
                Node from = nodes[currentIndex];
                Node next = nodes[nextIndex];
                if (costs[currentIndex] + MinimumTransitionCost(from, next, learning) >= costs[nextIndex])
                    continue;

                    float edgeVelocityX = currentIndex == 0 ? velocityX : 0f;
                float edgeVelocityY = currentIndex == 0 ? velocityY : 0f;
                transitionAttempts++;
                bool allowCandidateForEdge = allowEngineVerifiedJumps &&
                    engineCandidateAttempts < MaxEngineVerifiedJumpCandidateAttempts;
                if (!TryTransition(player, map, from, next,
                    edgeVelocityX, edgeVelocityY,
                    learning, allowCandidateForEdge,
                    forceEngineVerifiedJumpCandidates,
                    out SurfaceMoveKind move, out float moveCost,
                    out string transitionRejection,
                    out bool requiresEngineConfirmation,
                    out bool engineCandidateAttempted))
                {
                    if (engineCandidateAttempted)
                        engineCandidateAttempts++;
                    transitionRejections++;
                    if (transitionRejection.StartsWith("fall:", StringComparison.Ordinal) ||
                        transitionRejection.StartsWith("jump:", StringComparison.Ordinal))
                        lastFallRejection = transitionRejection;

                    int separator = transitionRejection.IndexOf(':');
                    string rejectionKind = separator > 0
                        ? transitionRejection[..separator]
                        : "transition";
                    rejectionCounts.TryGetValue(rejectionKind, out int rejectedCount);
                    rejectionCounts[rejectionKind] = rejectedCount + 1;

                    string fromSurface = from.Rope ? "rope" : from.Platform ? "platform" :
                        from.Slope ? "slope" : from.EdgeSupport ? "edge" : "solid";
                    string toSurface = next.Rope ? "rope" : next.Platform ? "platform" :
                        next.Slope ? "slope" : next.EdgeSupport ? "edge" : "solid";
                    float edgeScore = Heuristic(next, targetX, targetY, terminalRangeX, terminalRangeY);
                    string edgeDetail =
                        $"{rejectionKind} {from.X:0},{from.FootY:0}[{fromSurface}@{from.SupportX},{from.SupportY}]" +
                        $">{next.X:0},{next.FootY:0}[{toSurface}@{next.SupportX},{next.SupportY}]" +
                        $" dx={next.X - from.X:0.0} dy={next.FootY - from.FootY:0.0}" +
                        $" score={edgeScore:0.0} reason=({transitionRejection})";
                    bestRejectedEdges.Add((edgeScore, edgeDetail));
                    bestRejectedEdges.Sort(static (left, right) => left.Score.CompareTo(right.Score));
                    if (bestRejectedEdges.Count > 4)
                        bestRejectedEdges.RemoveAt(bestRejectedEdges.Count - 1);
                    continue;
                }

                if (engineCandidateAttempted)
                    engineCandidateAttempts++;

                // A live airborne pose is not a valid jump launch surface,
                // even if a broad tile probe still sees some overlap. It must
                // first reach a stable landing node and then take a new jump edge.
                if (currentIndex == 0 && startedAirborne && move == SurfaceMoveKind.Jump)
                    continue;

                switch (move)
                {
                    case SurfaceMoveKind.Walk: walkEdges++; break;
                    case SurfaceMoveKind.Jump: jumpEdges++; break;
                    case SurfaceMoveKind.Fall:
                    case SurfaceMoveKind.DropThrough: fallEdges++; break;
                    case SurfaceMoveKind.Climb: climbEdges++; break;
                }

                float landingAdjustment = learning?.GetLandingCostAdjustment(
                    next.X, next.FootY, move.ToString()) ?? 0f;
                float transitionAdjustment = learning?.GetTransitionCostAdjustment(
                    from.X, from.FootY, next.X, next.FootY, move.ToString()) ?? 0f;
                // Learning can only reprioritize transitions that already passed
                // the swept-body, support, jump/fall and hazard checks above.
                float engineVerificationPenalty = requiresEngineConfirmation
                    ? EngineVerifiedJumpPenalty
                    : 0f;
                float tentative = costs[currentIndex] +
                    Math.Max(1f, moveCost + landingAdjustment +
                        transitionAdjustment + engineVerificationPenalty);
                if (tentative >= costs[nextIndex])
                    continue;

                costs[nextIndex] = tentative;
                parents[nextIndex] = currentIndex;
                parentMoves[nextIndex] = move;
                parentRequiresEngineConfirmation[nextIndex] = requiresEngineConfirmation;
                open.Enqueue((nextIndex, -1), tentative +
                    Heuristic(next, targetX, targetY, terminalRangeX, terminalRangeY));
                continue;
            }

            int expandedIndex = queuedIndex;
            closed[expandedIndex] = true;
            expanded++;

            Node current = nodes[expandedIndex];
            float reachableScore = Heuristic(
                current, targetX, targetY, terminalRangeX, terminalRangeY);
            if (reachableScore < bestReachableScore)
            {
                bestReachableScore = reachableScore;
                string surface = current.Rope ? "rope" : current.Platform ? "platform" :
                    current.Slope ? "slope" : current.EdgeSupport ? "edge" : "solid";
                nearestReachableNode =
                    $"{current.X:0},{current.FootY:0}[{surface}@{current.SupportX},{current.SupportY}]";
            }
            if (expandedTrail.Count == 8)
                expandedTrail.RemoveAt(0);
            expandedTrail.Add($"{expandedIndex}@{current.X:0},{current.FootY:0}");
            if (expandedIndex != 0 && IsGoal(current, targetX, targetY, terminalRangeX, terminalRangeY))
            {
                goalIndex = expandedIndex;
                break;
            }

            int column = (int)Math.Floor(current.X / HorizontalCellStep);
            for (int offset = -22; offset <= 22; offset++)
            {
                if (!columns.TryGetValue(column + offset, out List<int>? candidates))
                    continue;

                foreach (int nextIndex in candidates)
                {
                    if (nextIndex == expandedIndex || closed[nextIndex])
                        continue;

                    candidatePairs++;
                    Node next = nodes[nextIndex];
                    float dx = next.X - current.X;
                    float dy = next.FootY - current.FootY;
                    if (Math.Abs(dx) > MaxJumpHorizontal + 1f ||
                        dy < -MaxJumpHeight - MaximumRunUpDistance - 1f ||
                        dy > MaxSafeDrop + 1f)
                    {
                        geometricPrunes++;
                        continue;
                    }

                    float optimistic = costs[expandedIndex] +
                        MinimumTransitionCost(current, next, learning);
                    if (optimistic >= costs[nextIndex])
                    {
                        costPrunes++;
                        continue;
                    }

                    open.Enqueue((nextIndex, expandedIndex), optimistic +
                        Heuristic(next, targetX, targetY, terminalRangeX, terminalRangeY));
                }
            }
        }

        bool partialFrontier = false;
        float partialFrontierScore = float.PositiveInfinity;
        if (goalIndex < 0 && allowPartialFrontier)
        {
            // Receding-horizon fallback: choose only a stance that the strict
            // transition validator has already reached from the live start.
            // The client executes this bounded segment, then replans from its
            // observed vanilla pose. An optimistic/unvalidated edge is never
            // inserted merely to make the graph appear connected.
            float startScore = Heuristic(
                nodes[0], targetX, targetY, terminalRangeX, terminalRangeY);
            int frontierIndex = -1;
            for (int index = 1; index < count; index++)
            {
                if (!closed[index])
                    continue;

                Node candidate = nodes[index];
                float dx = candidate.X - startCenterX;
                float dy = candidate.FootY - startFootY;
                if (MathF.Sqrt(dx * dx + dy * dy) < 20f)
                    continue;

                float score = Heuristic(
                    candidate, targetX, targetY, terminalRangeX, terminalRangeY);
                if (score >= startScore - 0.5f)
                    continue;

                if (score < partialFrontierScore - 0.001f ||
                    (Math.Abs(score - partialFrontierScore) <= 0.001f &&
                     (frontierIndex < 0 || costs[index] < costs[frontierIndex])))
                {
                    partialFrontierScore = score;
                    frontierIndex = index;
                }
            }

            if (frontierIndex >= 0)
            {
                goalIndex = frontierIndex;
                partialFrontier = true;
            }
        }

        if (goalIndex < 0)
        {
            int goalStanceCount = 0;
            int reachableGoalStanceCount = 0;
            for (int index = 1; index < count; index++)
            {
                if (!IsGoal(nodes[index], targetX, targetY, terminalRangeX, terminalRangeY))
                    continue;
                goalStanceCount++;
                if (closed[index])
                    reachableGoalStanceCount++;
            }

            string nearbyNodes = string.Join(";", nodes
                .Where(node => Math.Abs(node.X - targetX) <= 120f)
                .Select(node => $"{node.X:0},{node.FootY:0}{(node.Rope ? "R" : node.Platform ? "P" : node.Slope ? "S" : "")}"));
            string rejectionSummary = string.Join(",", rejectionCounts
                .OrderByDescending(pair => pair.Value)
                .ThenBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => $"{pair.Key}:{pair.Value}"));
            string rejectedFrontier = bestRejectedEdges.Count == 0
                ? "none"
                : string.Join(" | ", bestRejectedEdges.Select(edge => edge.Detail));
            diagnostic = $"expanded={expanded}/{count} surfaceNodes={surfaceNodes} ropeNodes={ropeNodes} " +
                $"segmented={intermediateSegment} partialFrontier=false " +
                $"originalTarget=({originalTargetX:0},{originalTargetY:0}) " +
                $"segmentTarget=({targetX:0},{targetY:0}) requestedRange=({rangeX:0},{rangeY:0}) " +
                $"terminalRange=({terminalRangeX:0},{terminalRangeY:0}) " +
                $"edges(walk/jump/fall/climb)={walkEdges}/{jumpEdges}/{fallEdges}/{climbEdges} " +
                $"graph(candidatePairs/geometryPruned/costPruned)={candidatePairs}/{geometricPrunes}/{costPrunes} " +
                $"transitions(attempted/rejected)={transitionAttempts}/{transitionRejections} " +
            $"engineCandidateAttempts={engineCandidateAttempts}/{MaxEngineVerifiedJumpCandidateAttempts} " +
                $"goalStances(reachable/total)={reachableGoalStanceCount}/{goalStanceCount} " +
                $"nearestReachable={nearestReachableNode} rejectedFrontier=[{rejectedFrontier}] " +
                $"rejectionKinds=[{rejectionSummary}] openRemaining={open.Count} " +
                $"trail=[{string.Join(";", expandedTrail)}] nearby=[{nearbyNodes}] " +
                $"lastFallRejection=({lastFallRejection})";
            return null;
        }

        // Every jump ends the current planning horizon. Even a strict jump can
        // land at the one-pixel edge-contact pose rather than the graph node center.
        // Execute only through the first jump, observe the real Terraria pose, and
        // plan the next edge from that observed landing. A provisional edge also
        // carries an explicit engine-verification marker in the returned route.
        bool jumpLandingSegment = false;
        bool engineVerificationSegment = false;
        int firstJumpTarget = -1;
        bool firstJumpIsEngineCandidate = false;
        if (goalIndex > 0)
        {
            int cursor = goalIndex;
            while (cursor > 0)
            {
                if (parentMoves[cursor] == SurfaceMoveKind.Jump)
                {
                    firstJumpTarget = cursor;
                    firstJumpIsEngineCandidate =
                        parentRequiresEngineConfirmation[cursor];
                }
                cursor = parents[cursor];
            }
        }
        if (firstJumpTarget > 0)
        {
            goalIndex = firstJumpTarget;
            jumpLandingSegment = true;
            engineVerificationSegment = firstJumpIsEngineCandidate;
        }

        List<SurfaceWaypoint> route = Reconstruct(
            player, map, nodes, parents, parentMoves,
            parentRequiresEngineConfirmation, goalIndex, velocityX);
        var pathTrace = new List<string>();
        var transitionEdges = new List<SurfaceRouteEdge>();
        int traceIndex = goalIndex;
        while (traceIndex > 0)
        {
            int parentIndex = parents[traceIndex];
            Node source = nodes[parentIndex];
            Node destination = nodes[traceIndex];
            bool requiresEngineConfirmation = parentRequiresEngineConfirmation[traceIndex];
            Node routeDestination = destination;
            if (parentMoves[traceIndex] == SurfaceMoveKind.Jump &&
                TryBuildEdgeLandingNode(
                    player, map, destination, Math.Sign(destination.X - source.X),
                    out Node edgeLanding,
                    requiresEngineConfirmation
                        ? EngineCandidateLandingOverlapPixels
                        : LandingEdgeOverlapPixels))
                routeDestination = edgeLanding;
            pathTrace.Add(
                $"{parentMoves[traceIndex]}{(requiresEngineConfirmation ? "[engine]" : string.Empty)}" +
                $"@{source.X:0},{source.FootY:0}>{routeDestination.X:0},{routeDestination.FootY:0}");
            transitionEdges.Add(new SurfaceRouteEdge(
                source.X, source.FootY,
                destination.X, destination.FootY,
                parentMoves[traceIndex],
                requiresEngineConfirmation,
                routeDestination.X,
                routeDestination.FootY));
            traceIndex = parentIndex;
        }
        pathTrace.Reverse();
        transitionEdges.Reverse();

        int engineVerifiedCandidateEdges = transitionEdges.Count(
            edge => edge.RequiresEngineConfirmation);
        diagnostic = $"expanded={expanded}/{count} surfaceNodes={surfaceNodes} ropeNodes={ropeNodes} " +
            $"segmented={intermediateSegment || partialFrontier || jumpLandingSegment} " +
            $"partialFrontier={partialFrontier} jumpLandingSegment={jumpLandingSegment} " +
            $"engineVerificationSegment={engineVerificationSegment} " +
            $"engineVerifiedCandidates={engineVerifiedCandidateEdges} " +
            $"engineCandidateAttempts={engineCandidateAttempts}/{MaxEngineVerifiedJumpCandidateAttempts} " +
            $"frontierScore={(partialFrontier ? partialFrontierScore.ToString("0.0") : "n/a")} " +
            $"originalTarget=({originalTargetX:0},{originalTargetY:0}) " +
            $"segmentTarget=({targetX:0},{targetY:0})";
        return new SurfaceRouteResult(route, transitionEdges, expanded, count,
            startedAirborne, intermediateSegment || partialFrontier || jumpLandingSegment,
            partialFrontier, engineVerificationSegment,
            string.Join(";", pathTrace), map);
    }

    internal static bool TryFindSafeRecoveryRoute(
        Player player,
        float clientX,
        float clientY,
        float velocityX,
        float velocityY,
        IReadOnlyList<NavigationSafeSpot> safeSpots,
        NavigationLearningSnapshot? learning,
        out NavigationSafeSpot selectedSpot,
        out Point selectedTarget,
        out SurfaceRouteResult? selectedRoute,
        out string diagnostic)
    {
        selectedSpot = default;
        selectedTarget = default;
        selectedRoute = null;
        diagnostic = "no remembered safe surface is currently reachable";
        if (player == null || safeSpots == null || safeSpots.Count == 0 ||
            !float.IsFinite(clientX) || !float.IsFinite(clientY) ||
            !float.IsFinite(velocityX) || !float.IsFinite(velocityY))
            return false;

        float currentCenterX = clientX + player.width * 0.5f;
        float currentFootY = clientY + player.height;
        var attempted = new HashSet<(int X, int Y)>();
        var failures = new List<string>();

        foreach (NavigationSafeSpot safeSpot in safeSpots.Take(16))
        {
            if (!float.IsFinite(safeSpot.CenterX) || !float.IsFinite(safeSpot.FootY) ||
                safeSpot.UpdatedUtc == DateTime.MinValue)
                continue;
            if (Math.Abs(safeSpot.CenterX - currentCenterX) <= 28f &&
                Math.Abs(safeSpot.FootY - currentFootY) <= 40f)
                continue;

            int tileX = (int)Math.Floor((safeSpot.CenterX - 8f) / 16f);
            int tileY = (int)Math.Floor(
                (safeSpot.FootY - player.height * 0.5f - 8f) / 16f);
            if (!attempted.Add((tileX, tileY)) ||
                !WorldGen.InWorld(tileX, tileY, 4))
                continue;

            SurfaceRouteResult? route = FindRoute(
                player, clientX, clientY, velocityX, velocityY,
                tileX * 16f + 8f, tileY * 16f + 8f,
                28f, 40f, out string routeDiagnostic, learning);
            if (route != null)
            {
                selectedSpot = safeSpot;
                selectedTarget = new Point(tileX, tileY);
                selectedRoute = route;
                diagnostic = $"selected remembered safe surface ({safeSpot.CenterX:0.0},{safeSpot.FootY:0.0}) " +
                             $"successes={safeSpot.Successes} failures={safeSpot.Failures} " +
                             $"checked={attempted.Count}";
                return true;
            }

            if (failures.Count < 4)
                failures.Add($"({tileX},{tileY}):{routeDiagnostic}");
        }

        if (failures.Count > 0)
            diagnostic = "no reachable remembered safe surface; " + string.Join(" | ", failures);
        return false;
    }

    internal static bool HasWorldChanged(
        int minX, int minY, int maxX, int maxY, ulong expectedFingerprint)
    {
        if (minX < 1 || minY < 1 || maxX >= Main.maxTilesX - 1 ||
            maxY >= Main.maxTilesY - 1 || maxX < minX || maxY < minY)
            return true;

        NavigationMap current = NavigationMap.Capture(minX, minY, maxX, maxY);
        return current.Fingerprint != expectedFingerprint;
    }

    internal static bool IsPlayerOnRope(Player player, float clientX, float clientY)
    {
        if (player == null || player.width <= 0 || player.height <= 0 ||
            !float.IsFinite(clientX) || !float.IsFinite(clientY))
            return false;

        int minX = (int)Math.Floor(clientX / 16f);
        int maxX = (int)Math.Floor((clientX + player.width - 0.001f) / 16f);
        int minY = (int)Math.Floor(clientY / 16f);
        int maxY = (int)Math.Floor((clientY + player.height - 0.001f) / 16f);
        NavigationMap map = NavigationMap.Capture(minX, minY, maxX, maxY);
        return IntersectsRope(player, map, clientX, clientY);
    }

    private static bool IntersectsRope(
        Player player,
        NavigationMap map,
        float clientX,
        float clientY)
    {
        float right = clientX + player.width;
        float bottom = clientY + player.height;
        int minX = (int)Math.Floor(clientX / 16f);
        int maxX = (int)Math.Floor((right - 0.001f) / 16f);
        int minY = (int)Math.Floor(clientY / 16f);
        int maxY = (int)Math.Floor((bottom - 0.001f) / 16f);

        for (int x = minX; x <= maxX; x++)
        {
            for (int y = minY; y <= maxY; y++)
            {
                NavigationTile tile = map.Get(x, y);
                if (!tile.Active || tile.Actuated || !tile.Rope)
                    continue;

                float tileLeft = x * 16f;
                float tileTop = y * 16f;
                if (right > tileLeft && clientX < tileLeft + 16f &&
                    bottom > tileTop && clientY < tileTop + 16f)
                    return true;
            }
        }

        return false;
    }

    private static void BuildSurfaceNodes(
        Player player,
        NavigationMap map,
        List<Node> nodes,
        Dictionary<int, List<int>> columns,
        HashSet<long> unique)
    {
        // Four-pixel samples include edge stances down to the same one-pixel
        // positive overlap accepted by Terraria's solid-tile landing model.
        // The graph still buckets nodes into 8px columns for bounded neighbor lookup.
        float startX = map.MinX * 16f + 2f;
        float endX = (map.MaxX + 1) * 16f - 2f;

        for (float centerX = startX; centerX <= endX; centerX += SurfaceNodeSampleStep)
        {
            float left = centerX - player.width * 0.5f;
            float right = centerX + player.width * 0.5f;
            int leftTile = (int)Math.Floor(left / 16f);
            int rightTile = (int)Math.Floor((right - 0.001f) / 16f);

            for (int supportX = leftTile; supportX <= rightTile; supportX++)
            {
                float tileLeft = supportX * 16f;
                float overlap = Math.Min(right, tileLeft + 16f) - Math.Max(left, tileLeft);
                if (!GenuineClientSteering.HasRequiredSurfaceSupportOverlap(
                    overlap, LandingEdgeOverlapPixels))
                    continue;

                float localX = Math.Clamp(centerX - tileLeft, 0.25f, 15.75f);
                for (int supportY = map.MinY; supportY <= map.MaxY; supportY++)
                {
                    NavigationTile tile = map.Get(supportX, supportY);
                    if (!TryGetSurfaceOffset(tile, localX, out float surfaceOffset, out bool platform, out bool slope))
                        continue;

                    float footY = supportY * 16f + surfaceOffset;
                    if (!WorldGen.InWorld(supportX, supportY, 2))
                        continue;

                    footY = HighestSurfaceUnderHitbox(
                        map, centerX, player.width, footY);
                    var candidate = new Node(centerX, footY, supportX, supportY, platform, false, slope);
                    if (!HasStableSupport(player, map, candidate))
                    {
                        // A player can stand on a narrow ledge while only one of
                        // the three foot probes overlaps it. Keep this as an explicit
                        // edge stance; movement edges still revalidate continuous support.
                        candidate = candidate with { EdgeSupport = true };
                        if (!HasStableSupport(player, map, candidate))
                            continue;
                    }
                    if (!PoseClear(player, map, candidate.X, candidate.FootY,
                        candidate.SupportX, candidate.SupportY))
                        continue;

                    AddNode(nodes, columns, unique, candidate, force: false);
                    if (nodes.Count >= MaxSurfaceNodes)
                        return;
                }
            }
        }
    }

    private static void BuildRopeNodes(
        Player player,
        NavigationMap map,
        List<Node> nodes,
        Dictionary<int, List<int>> columns,
        HashSet<long> unique)
    {
        // Rope collision is tile-based. Generate exactly one stance at each
        // rope tile's center; 8px sampling also created boundary stances where
        // the player's center could sit just outside the rope tile and never grab it.
        for (int tileX = map.MinX; tileX <= map.MaxX; tileX++)
        {
            float centerX = tileX * 16f + 8f;
            for (int y = map.MinY; y <= map.MaxY; y++)
            {
                NavigationTile tile = map.Get(tileX, y);
                if (!tile.Active || tile.Actuated || !tile.Rope)
                    continue;

                float footY = y * 16f + 8f;
                var ropeNode = new Node(centerX, footY, -1, -1, false, true, false);
                if (!PoseClear(player, map, centerX, footY, -1, -1))
                    continue;

                AddNode(nodes, columns, unique, ropeNode, force: false);
                if (nodes.Count >= MaxSurfaceNodes)
                    return;
            }
        }
    }

    private static void AddNode(
        List<Node> nodes,
        Dictionary<int, List<int>> columns,
        HashSet<long> unique,
        Node node,
        bool force)
    {
        // Keep 4px edge stances distinct while grouping them into 8px search columns.
        int columnKey = (int)Math.Floor(node.X / HorizontalCellStep);
        int uniqueXKey = (int)Math.Floor(node.X / SurfaceNodeSampleStep);
        int yKey = (int)Math.Round(node.FootY / 4f);
        long surfaceFlags =
            (node.Platform ? 1L : 0L) |
            (node.Rope ? 2L : 0L) |
            (node.Slope ? 4L : 0L) |
            (node.EdgeSupport ? 8L : 0L);
        // Two geometrically coincident stances may have different transition
        // semantics (e.g. a slope next to a rope, or a platform over a block).
        // Keep those nodes distinct instead of silently losing a drop/climb edge.
        long key = ((long)uniqueXKey << 40) | ((long)yKey << 8) | surfaceFlags;
        if (!force && !unique.Add(key))
            return;
        if (force)
            unique.Add(key);

        int index = nodes.Count;
        nodes.Add(node);
        if (!columns.TryGetValue(columnKey, out List<int>? bucket))
        {
            bucket = new List<int>();
            columns.Add(columnKey, bucket);
        }
        bucket.Add(index);
    }

    // Lower bound of every cost TryTransition can return for this pair.
    private static float MinimumTransitionCost(
        Node from, Node to, NavigationLearningSnapshot? learning)
    {
        float dx = Math.Abs(to.X - from.X);
        float dy = to.FootY - from.FootY;
        float best;
        float jump = 24f + dx / 8f + Math.Max(0f, -dy) / 10f;
        if (to.Rope)
            best = 12f + Math.Abs(dy) / 16f + dx / 8f;
        else if (from.Rope)
            best = jump;
        else
        {
            best = dy <= 8f ? jump : 10f + dy / 16f + dx / 12f;
            if (Math.Abs(dy) <= WalkHeightDelta)
                best = Math.Min(best, dx / 8f + Math.Abs(dy) / 12f);
        }

        // Learned rewards lower a cost by at most 4 for landing plus 4 for transition.
        return Math.Max(1f, learning == null ? best : best - 8f);
    }

    private static bool TryTransition(
        Player player,
        NavigationMap map,
        Node from,
        Node to,
        float liveVelocityX,
        float liveVelocityY,
        NavigationLearningSnapshot? learning,
        bool allowEngineVerifiedJumps,
        bool forceEngineVerifiedJumpCandidates,
        out SurfaceMoveKind move,
        out float cost,
        out string rejection,
        out bool requiresEngineConfirmation,
        out bool engineCandidateAttempted)
    {
        move = SurfaceMoveKind.Walk;
        cost = 0f;
        rejection = string.Empty;
        requiresEngineConfirmation = false;
        engineCandidateAttempted = false;

        float dx = to.X - from.X;
        float dy = to.FootY - from.FootY;
        // Rope entry and vertical travel are Climb edges. Leaving a rope for a
        // supported surface is a real jump, not simultaneous horizontal+vertical
        // rope steering: Terraria keeps the player attached to the rope while
        // Up/Right are pressed together at a side platform.
        if (to.Rope)
        {
            if (!CanClimb(player, map, from, to))
            {
                rejection = "climb: no clear rope connection";
                return false;
            }

            move = SurfaceMoveKind.Climb;
            cost = 12f + Math.Abs(dy) / 16f + Math.Abs(dx) / 8f;
            return true;
        }

        if (from.Rope)
        {
            string ropeJumpRejection = "rope exit is outside the jump envelope";
            if (dy <= 8f && dy >= -MaxJumpHeight &&
                Math.Abs(dx) <= MaxJumpHorizontal &&
                !forceEngineVerifiedJumpCandidates &&
                CanJump(player, map, from, to, liveVelocityX, out ropeJumpRejection))
            {
                move = SurfaceMoveKind.Jump;
                cost = 24f + Math.Abs(dx) / 8f + Math.Max(0f, -dy) / 10f;
                return true;
            }

            float failurePenalty = learning?.GetTransitionCostAdjustment(
                from.X, from.FootY, to.X, to.FootY, SurfaceMoveKind.Jump.ToString()) ?? 0f;
            string engineCandidateRejection = "not attempted";
            if (allowEngineVerifiedJumps &&
                failurePenalty < EngineVerifiedJumpFailurePenalty &&
                dy <= 8f && dy >= -MaxJumpHeight &&
                Math.Abs(dx) <= MaxJumpHorizontal)
            {
                engineCandidateAttempted = true;
                if (CanJumpEngineCandidate(
                    player, map, from, to,
                    out engineCandidateRejection))
                {
                    move = SurfaceMoveKind.Jump;
                    requiresEngineConfirmation = true;
                    cost = 24f + Math.Abs(dx) / 8f + Math.Max(0f, -dy) / 10f;
                    return true;
                }
            }

            rejection = "rope exit jump: " + ropeJumpRejection +
                (failurePenalty >= EngineVerifiedJumpFailurePenalty
                    ? $"; live-engine failure penalty={failurePenalty:0.0}"
                    : string.Empty);
            return false;
        }

        // Prefer one collision-checked continuous walk edge across the whole
        // local horizon. This avoids testing dozens of ballistic jumps between
        // points on the same supported floor.
        if (Math.Abs(dx) <= MaxJumpHorizontal && Math.Abs(dy) <= WalkHeightDelta &&
            CanWalk(player, map, from, to))
        {
            move = SurfaceMoveKind.Walk;
            cost = Math.Max(1f, Math.Abs(dx) / 8f + Math.Abs(dy) / 12f);
            return true;
        }

        // Jump edges may land higher, level with, or slightly below the launch
        // surface. Same-height jumps are essential for crossing gaps and blocks.
        if (dy <= 8f && dy >= -MaxJumpHeight - MaximumRunUpDistance &&
            Math.Abs(dx) <= MaxJumpHorizontal &&
            !from.Rope && HasStableSupport(player, map, from))
        {
            string jumpRejection = forceEngineVerifiedJumpCandidates
                ? "strict analytical jump disabled by engine-oracle scenario"
                : string.Empty;
            if (!forceEngineVerifiedJumpCandidates &&
                CanJump(player, map, from, to, liveVelocityX, out jumpRejection))
            {
                move = SurfaceMoveKind.Jump;
                float launchPenalty = Math.Abs(liveVelocityX) < 1.5f && Math.Abs(dx) > 48f ? 12f : 0f;
                cost = 24f + Math.Abs(dx) / 8f + Math.Max(0f, -dy) / 10f + launchPenalty;
                return true;
            }

            float failurePenalty = learning?.GetTransitionCostAdjustment(
                from.X, from.FootY, to.X, to.FootY, SurfaceMoveKind.Jump.ToString()) ?? 0f;
            string engineCandidateRejection = "not attempted";
            if (allowEngineVerifiedJumps &&
                failurePenalty < EngineVerifiedJumpFailurePenalty)
            {
                engineCandidateAttempted = true;
                if (CanJumpEngineCandidate(
                    player, map, from, to,
                    out engineCandidateRejection))
                {
                    move = SurfaceMoveKind.Jump;
                    requiresEngineConfirmation = true;
                    float launchPenalty = Math.Abs(liveVelocityX) < 1.5f && Math.Abs(dx) > 48f ? 12f : 0f;
                    cost = 24f + Math.Abs(dx) / 8f + Math.Max(0f, -dy) / 10f + launchPenalty;
                    return true;
                }
            }

            rejection = "jump: " + jumpRejection +
                (failurePenalty >= EngineVerifiedJumpFailurePenalty
                    ? $"; live-engine failure penalty={failurePenalty:0.0}"
                    : string.Empty) +
                (allowEngineVerifiedJumps ? $"; engine candidate=({engineCandidateRejection})" : string.Empty);
        }

        if (dy > 8f && dy <= MaxSafeDrop)
        {
            if (CanFall(
                player, map, from, to, liveVelocityX, liveVelocityY,
                out string fallRejection, out bool runsOffSupport))
            {
                move = from.Platform && !runsOffSupport
                    ? SurfaceMoveKind.DropThrough
                    : SurfaceMoveKind.Fall;
                cost = 10f + dy / 16f + Math.Abs(dx) / 12f;
                return true;
            }
            rejection = "fall: " + fallRejection;
            return false;
        }

        if (string.IsNullOrEmpty(rejection))
            rejection = $"no walk/jump/fall/climb transition matched dx={dx:0.0} dy={dy:0.0}";
        return false;
    }

    private static bool CanWalk(Player player, NavigationMap map, Node from, Node to)
    {
        int samples = Math.Max(2, (int)Math.Ceiling(Math.Abs(to.X - from.X) / 4f));
        float previousFootY = from.FootY;
        for (int i = 0; i <= samples; i++)
        {
            float u = i / (float)samples;
            float x = Lerp(from.X, to.X, u);
            float expectedFootY = Lerp(from.FootY, to.FootY, u);

            // A walking edge follows the actual support contour beneath the
            // entire moving hitbox. Linear interpolation alone floats above a
            // flat edge or clips a slope when the body first overlaps its tile.
            float footY = HighestSurfaceUnderHitbox(
                map, x, player.width, expectedFootY);
            if (Math.Abs(footY - expectedFootY) > WalkHeightDelta + 4f ||
                // Also bound the real per-sample surface change. Otherwise a
                // long interpolated edge can disguise a two-block wall (32px)
                // as a gradual one-block step because its endpoint is only
                // 16px higher than the start.
                Math.Abs(footY - previousFootY) > WalkHeightDelta + 4f)
                return false;

            previousFootY = footY;
            FindSupportTile(map, x, footY, player.width,
                out int supportX, out int supportY,
                out bool supportIsPlatform, out _);
            if (!PoseClear(player, map, x, footY, supportX, supportY))
                return false;
            if (!map.HasSupportBelow(
                    new Vector2(x - player.width * 0.5f, footY - 1f),
                    player.width, 4) ||
                (!supportIsPlatform && !HasVanillaSolidSupport(player, x, footY)))
                return false;
        }
        return true;
    }

    private static bool CanJumpEngineCandidate(
        Player player,
        NavigationMap map,
        Node from,
        Node to,
        out string rejection)
    {
        rejection = string.Empty;
        if (player == null || to.Rope)
        {
            rejection = "invalid player or rope landing";
            return false;
        }

        float totalDx = to.X - from.X;
        int direction = Math.Sign(totalDx);
        if (direction == 0)
        {
            rejection = "zero horizontal displacement";
            return false;
        }

        // This is candidate generation, not a prediction of the true jump arc.
        // First resolve the same one-pixel solid-edge landing that vanilla
        // collision can accept, then bound the *actual contact pose* span. Do not
        // demand center-to-center overlap or reuse the strict ballistic range.
        Node landing = TryBuildEdgeLandingNode(
            player, map, to, direction, out Node edgeLanding,
            EngineCandidateLandingOverlapPixels)
            ? edgeLanding
            : to;
        float flightDistance = Math.Abs(landing.X - from.X);
        if (flightDistance > MaxJumpHorizontal)
        {
            rejection = $"horizontal candidate contact span {flightDistance:0.0}px exceeds bounded primitive {MaxJumpHorizontal:0.0}px";
            return false;
        }

        float rise = Math.Max(0f, from.FootY - landing.FootY);
        if (rise > MaxJumpHeight)
        {
            rejection = $"vertical rise {rise:0.0}px exceeds measured bare jump envelope {MaxJumpHeight:0.0}px";
            return false;
        }
        // A jump candidate may use an ordinary supported take-off without
        // analytically checking the launch arc. The live client will decide
        // whether steering/input produces a real take-off and landing. We still
        // require an actual collision-clear destination stance and safe terrain.

        if (!HasStableSupport(player, map, landing) ||
            !PoseClear(player, map, landing.X, landing.FootY,
                landing.SupportX, landing.SupportY))
        {
            rejection = "destination stance is not engine-collision-clear and supported";
            return false;
        }

        // No unknown tiles or lava may be hidden inside the candidate's possible
        // flight envelope. Solid obstacles inside this envelope are deliberately
        // left to the live Terraria client: this is a provisional edge, not a
        // claim that an analytical parabola is the source of truth.
        float left = Math.Min(from.X, landing.X) - player.width * 0.5f;
        float right = Math.Max(from.X, landing.X) + player.width * 0.5f;
        float top = from.FootY - MaxJumpHeight - player.height;
        float bottom = Math.Max(from.FootY, landing.FootY) + 4f;
        var flightEnvelope = new Vector2(left, top);
        int envelopeWidth = Math.Max(1, (int)Math.Ceiling(right - left));
        int envelopeHeight = Math.Max(1, (int)Math.Ceiling(bottom - top));
        if (map.IntersectsUnknown(flightEnvelope, envelopeWidth, envelopeHeight) ||
            map.IntersectsLava(flightEnvelope, envelopeWidth, envelopeHeight) ||
            Collision.LavaCollision(flightEnvelope, envelopeWidth, envelopeHeight))
        {
            rejection = "unknown terrain or lava intersects the bounded flight envelope";
            return false;
        }

        return true;
    }

    private static bool CanJump(
        Player player,
        NavigationMap map,
        Node from,
        Node to,
        float liveVelocityX,
        out string rejection)
    {
        rejection = string.Empty;
        // A rope is a valid jump launch surface, but never a landing surface.
        // The caller only offers this edge when the destination is a supported
        // block/platform stance and the swept vanilla jump arc is collision-clear.
        if (to.Rope)
        {
            rejection = "rope cannot be a jump landing";
            return false;
        }

        float totalDx = to.X - from.X;
        int runUpDirection = Math.Sign(totalDx);
        float requestedRunUp = from.Rope ? 0f : CalculateRunUpDistance(from, to);
        Node launch = from;
        Node runUpStart = from;
        float runUp = 0f;
        float initialHorizontalSpeed = Math.Clamp(
            Math.Max(0f, liveVelocityX * runUpDirection),
            0f, RunSpeedEnvelope);
        float launchHorizontalSpeed = initialHorizontalSpeed;

        string runUpFallback = string.Empty;
        if (requestedRunUp > 0f)
        {
            // Run-up happens on the safe surface BEHIND the take-off node.
            // Never move the launch pose forward into the gap to manufacture
            // distance. Search shorter supported corridors when the full
            // preferred runway does not fit the actual terrain.
            if (TryFindSupportedRunUpStart(
                player, map, from, runUpDirection, requestedRunUp,
                initialHorizontalSpeed, out runUpStart, out runUp))
            {
                launchHorizontalSpeed = GenuineClientSteering.CalculateRunSpeedAfterDistance(
                    initialHorizontalSpeed, BaseRunAcceleration,
                    RunSpeedEnvelope, runUp);
            }
            else
            {
                runUpFallback = "run-up unavailable behind take-off stance";
            }
        }

        Node landing = TryBuildEdgeLandingNode(player, map, to, Math.Sign(to.X - launch.X), out Node edgeLanding)
            ? edgeLanding
            : to;
        float flightDx = landing.X - launch.X;
        float flightDistance = Math.Abs(flightDx);
        float direction = Math.Sign(flightDx);
        float up = Math.Max(0f, launch.FootY - to.FootY);
        if (up > MaxJumpHeight)
        {
            rejection = $"vertical rise {up:0.0}px exceeds {MaxJumpHeight:0.0}px after run-up";
            return false;
        }

        // The bare character has one normal jump profile. Terraria holds upward
        // speed for jumpDuration+1 ticks, then applies gravity until the apex.
        // At each sample we evaluate that exact two-phase discrete profile; after
        // the apex, normal gravity carries the player toward the landing surface.
        // Horizontal reach is acceleration-limited when no RunUp waypoint exists.
        float dropAfterApex = MaxJumpHeight + (to.FootY - launch.FootY);
        if (dropAfterApex < -0.01f)
            return false;
        float landingTime = JumpApexTime +
            (float)Math.Sqrt(2f * Math.Max(0f, dropAfterApex) / GravityEnvelope);
        float availableHorizontalDistance =
            CalculateBaseJumpHorizontalDistance(launchHorizontalSpeed, landingTime + 1f);

        // Terraria can catch the descending player on a solid tile corner while
        // horizontal and vertical collision are resolved in the same update. The
        // center-to-center ballistic estimate therefore needs the bounded sweep
        // window already covered by the ten-tile positive / eleven-tile negative
        // control tests. Never grant it on one-way platforms or slopes.
        float diagonalLandingAllowance =
            GenuineClientSteering.GetSolidEdgeLandingSweepAllowance(
                RunSpeedEnvelope, solidSupport: !to.Platform && !to.Slope);
        if (!GenuineClientSteering.CanReachJumpLanding(
                availableHorizontalDistance, flightDistance, diagonalLandingAllowance))
        {
            rejection = (runUpFallback.Length == 0 ? string.Empty : runUpFallback + "; ") +
                $"horizontal reach {availableHorizontalDistance:0.0}px + diagonal solid-edge allowance {diagonalLandingAllowance:0.0}px < required {flightDistance:0.0}px (edgeLanding={landing.X:0.0}, node={to.X:0.0}, overlap={LandingEdgeOverlapPixels:0.0}px, launch={launch.X:0.0}, runUp={runUp:0.0}, speed={launchHorizontalSpeed:0.00})";
            return false;
        }

        // Validate only the free-flight arc up to the predicted landing time.
        // Beyond this point Terraria resolves the tile collision and clamps the
        // player's vertical position; continuing the ballistic parabola would
        // test positions the real client cannot occupy after touching the surface.
        int samples = Math.Max(12, (int)Math.Ceiling(landingTime));
        bool arcClear = true;
        float previousFootY = launch.FootY;
        for (int i = 1; i <= samples; i++)
        {
            float u = i / (float)samples;
            float time = landingTime * u;
            float upwardDisplacement;
            if (time <= HeldJumpTicks)
            {
                upwardDisplacement = JumpPhaseOneSpeed * time;
            }
            else if (time <= JumpApexTime)
            {
                float decelerationTicks = time - HeldJumpTicks;
                upwardDisplacement = JumpPhaseOneHeight +
                    JumpPhaseTwoStartSpeed * decelerationTicks -
                    0.5f * GravityEnvelope * decelerationTicks * (decelerationTicks - 1f);
            }
            else
            {
                float fallingTicks = time - JumpApexTime;
                upwardDisplacement = MaxJumpHeight -
                    0.5f * GravityEnvelope * fallingTicks * fallingTicks;
            }

            float horizontalProgress = Math.Min(
                flightDistance,
                CalculateBaseJumpHorizontalDistance(launchHorizontalSpeed, time));
            float x = launch.X + direction * horizontalProgress;
            float footY = launch.FootY - upwardDisplacement;

            // Platforms can be passed while rising, but the first platform
            // crossed while descending catches the player. Do not route to a
            // lower landing through an intermediate one-way platform.
            if (CrossesOneWayPlatform(
                map, x, player.width, previousFootY, footY,
                launch.FootY, to.FootY))
            {
                rejection = $"arc crosses intermediate one-way platform at sample={i}/{samples} x={x:0.0}";
                arcClear = false;
                break;
            }

            FindSupportTile(map, x, footY, player.width,
                out int supportX, out int supportY, out _, out _);
            if (i < samples * 0.18f)
            {
                supportX = launch.SupportX;
                supportY = launch.SupportY;
            }
            else if (i > samples * 0.86f)
            {
                supportX = landing.SupportX;
                supportY = landing.SupportY;
            }

            if (!PoseClear(player, map, x, footY, supportX, supportY))
            {
                rejection = $"arc body/hazard collision at sample={i}/{samples} x={x:0.0} foot={footY:0.0}";
                arcClear = false;
                break;
            }
            previousFootY = footY;
        }

        if (!arcClear)
        {
            if (runUpFallback.Length > 0)
                rejection = runUpFallback + "; direct jump rejected: " + rejection;
            return false;
        }
        if (!HasStableSupport(player, map, landing))
        {
            rejection = $"landing x={landing.X:0.0} foot={landing.FootY:0.0} has no stable support";
            if (runUpFallback.Length > 0)
                rejection = runUpFallback + "; direct jump rejected: " + rejection;
            return false;
        }
        if (!PoseClear(player, map, landing.X, landing.FootY, landing.SupportX, landing.SupportY))
        {
            rejection = $"landing x={landing.X:0.0} foot={landing.FootY:0.0} is not pose-clear";
            return false;
        }

        // A landing node immediately beside a wall is technically collision-free,
        // but the live controller can arrive one or two pixels short, be caught
        // by the wall, and then reverse back into it on the next airborne update.
        // Require the player-sized body to have been clear 8px before the landing
        // point in the direction of travel. This moves the selected landing stance
        // beyond narrow obstacle lips without changing the vanilla jump physics.
        if (Math.Abs(totalDx) > 0.01f)
        {
            float approachProbeX = landing.X -
                Math.Sign(totalDx) * JumpLandingBacktrackProbePixels;
            if (!PoseClear(
                player, map, approachProbeX, landing.FootY,
                landing.SupportX, landing.SupportY))
            {
                rejection = $"landing at x={landing.X:0.0} has less than " +
                    $"{JumpLandingBacktrackProbePixels:0}px approach clearance";
                return false;
            }
        }

        return true;
    }

    private static bool CanFall(
        Player player,
        NavigationMap map,
        Node from,
        Node to,
        float initialHorizontalVelocity,
        float initialVerticalVelocity,
        out string rejection,
        out bool runsOffSupport)
    {
        rejection = string.Empty;
        runsOffSupport = false;
        // Landing on a rope is not a physical landing. Rope access is modeled by
        // dedicated climb edges only.
        if (to.Rope)
        {
            rejection = "rope cannot be landing";
            return false;
        }

        float dx = to.X - from.X;
        float direction = Math.Sign(dx);
        float launchX = from.X;
        float launchFootY = from.FootY;
        float runOffDistance = 0f;

        bool startsSupported = map.HasSupportBelow(
            new Vector2(from.X - player.width * 0.5f, from.FootY - 1f),
            player.width, 4);
        // A one-way platform can be dropped through when the destination is
        // close below. For a long horizontal transfer, however, the character
        // must walk to the platform edge and fall from there; a vertical
        // Down+Jump pulse cannot cover that horizontal distance.
        bool platformNeedsRunOff = from.Platform && Math.Abs(dx) > 48f;
        if (startsSupported && (!from.Platform || platformNeedsRunOff))
        {
            if (direction == 0f)
            {
                rejection = "solid support requires a horizontal ledge exit";
                return false;
            }

            if (!TryFindRunOffLaunch(
                player, map, from, direction,
                out launchX, out launchFootY, out runOffDistance,
                out rejection))
                return false;

            runsOffSupport = runOffDistance > 0f;
        }

        float drop = to.FootY - launchFootY;
        float flightDx = to.X - launchX;
        float initialFallSpeed = startsSupported
            ? 0f
            : Math.Clamp(initialVerticalVelocity, -MaxFallSpeed, MaxFallSpeed);
        if (drop <= 8f)
        {
            rejection = $"fall launch does not descend: drop={drop:0.0}";
            return false;
        }

        float accelerationTime = (MaxFallSpeed - initialFallSpeed) / GravityEnvelope;
        float accelerationDistance =
            initialFallSpeed * accelerationTime +
            0.5f * GravityEnvelope * accelerationTime * accelerationTime;
        float timeToTarget = (
            -initialFallSpeed +
            (float)Math.Sqrt(initialFallSpeed * initialFallSpeed + 2f * GravityEnvelope * drop)) /
            GravityEnvelope;
        float frames = timeToTarget <= accelerationTime
            ? timeToTarget
            : accelerationTime + (drop - accelerationDistance) / MaxFallSpeed;

        float horizontalDirection = Math.Sign(flightDx);
        if (horizontalDirection != 0f && direction != 0f &&
            horizontalDirection != direction)
        {
            rejection = $"landing target is before the ledge exit: runOff={runOffDistance:0.0} flightDx={flightDx:0.0}";
            return false;
        }

        float edgeSpeed = Math.Clamp(
            initialHorizontalVelocity * direction, 0f, RunSpeedEnvelope);
        if (runOffDistance > 0f)
            edgeSpeed = GetHorizontalSpeedAfterRunOff(runOffDistance, edgeSpeed);

        float availableHorizontal = CalculateBaseJumpHorizontalDistance(edgeSpeed, frames);
        if (frames <= 0f || frames > MaxFallFrames ||
            Math.Abs(flightDx) > availableHorizontal + 12f)
        {
            rejection = $"fall envelope drop={drop:0.0} runOff={runOffDistance:0.0} " +
                $"frames={frames:0.0} flightDx={flightDx:0.0} reach={availableHorizontal:0.0}";
            return false;
        }

        int samples = Math.Max(8, (int)Math.Ceiling(frames));
        float previousFootY = launchFootY;
        for (int i = 1; i <= samples; i++)
        {
            float u = i / (float)samples;
            float time = frames * u;
            float x = Lerp(launchX, to.X, u);
            float fallDistance = time <= accelerationTime
                ? initialFallSpeed * time + 0.5f * GravityEnvelope * time * time
                : accelerationDistance + MaxFallSpeed * (time - accelerationTime);
            float footY = launchFootY + fallDistance;
            if (CrossesOneWayPlatform(
                map, x, player.width, previousFootY, footY,
                launchFootY, to.FootY))
            {
                rejection = $"intermediate platform sample={i}/{samples} foot={footY:0.0}";
                return false;
            }

            FindSupportTile(map, x, footY, player.width,
                out int supportX, out int supportY, out _, out _);
            if (i > samples * 0.88f)
            {
                supportX = to.SupportX;
                supportY = to.SupportY;
            }

            if (!PoseClear(player, map, x, footY, supportX, supportY))
            {
                rejection = $"body collision sample={i}/{samples} x={x:0.0} foot={footY:0.0}";
                return false;
            }
            previousFootY = footY;
        }

        bool supported = HasStableSupport(player, map, to);
        if (!supported)
            rejection = $"no stable landing x={to.X:0.0} foot={to.FootY:0.0}";
        return supported;
    }

    private static bool TryFindRunOffLaunch(
        Player player,
        NavigationMap map,
        Node from,
        float direction,
        out float launchX,
        out float launchFootY,
        out float runOffDistance,
        out string rejection)
    {
        launchX = from.X;
        launchFootY = from.FootY;
        runOffDistance = 0f;
        rejection = string.Empty;
        float previousFootY = from.FootY;

        // Walk along the real support contour until the complete foot probe
        // clears the ledge. The game still performs every movement tick; this
        // only validates the run-off phase before the ballistic fall.
        const float maxRunOffDistance = 64f;
        for (int step = 1; step <= (int)maxRunOffDistance; step++)
        {
            float x = from.X + direction * step;
            float footY = HighestSurfaceUnderHitbox(
                map, x, player.width, previousFootY);
            if (Math.Abs(footY - previousFootY) > WalkHeightDelta + 4f)
            {
                rejection = $"run-off surface discontinuity at x={x:0.0}";
                return false;
            }

            FindSupportTile(map, x, footY, player.width,
                out int supportX, out int supportY, out _, out _);
            if (!PoseClear(player, map, x, footY, supportX, supportY))
            {
                rejection = $"run-off body collision at x={x:0.0} foot={footY:0.0}";
                return false;
            }

            bool stillSupported = map.HasSupportBelow(
                new Vector2(x - player.width * 0.5f, footY - 1f),
                player.width, 4);
            if (!stillSupported)
            {
                launchX = x;
                launchFootY = footY;
                runOffDistance = step;
                return true;
            }

            previousFootY = footY;
        }

        rejection = $"no clear ledge exit within {maxRunOffDistance:0}px";
        return false;
    }

    private static float GetHorizontalSpeedAfterRunOff(
        float runOffDistance,
        float initialSpeed)
    {
        float speed = Math.Clamp(initialSpeed, 0f, RunSpeedEnvelope);
        float travelled = 0f;
        int ticks = 0;
        while (travelled < runOffDistance && ticks < (int)MaxFallFrames)
        {
            speed = Math.Min(RunSpeedEnvelope, speed + BaseRunAcceleration);
            float stepDistance = speed;
            if (stepDistance <= 0.001f)
                break;

            float remaining = runOffDistance - travelled;
            if (stepDistance >= remaining)
            {
                travelled = runOffDistance;
                break;
            }

            travelled += stepDistance;
            ticks++;
        }

        return speed;
    }

    private static bool CrossesOneWayPlatform(
        NavigationMap map,
        float centerX,
        int playerWidth,
        float previousFootY,
        float currentFootY,
        float allowedSourceY,
        float allowedTargetY)
    {
        if (currentFootY <= previousFootY + 0.001f)
            return false;

        float left = centerX - playerWidth * 0.5f;
        float right = centerX + playerWidth * 0.5f;
        int minX = (int)Math.Floor(left / 16f);
        int maxX = (int)Math.Floor((right - 0.001f) / 16f);
        int minY = (int)Math.Floor((previousFootY + 0.001f) / 16f);
        int maxY = (int)Math.Floor((currentFootY + 0.001f) / 16f);

        for (int x = minX; x <= maxX; x++)
        {
            for (int y = minY; y <= maxY; y++)
            {
                NavigationTile tile = map.Get(x, y);
                if (!tile.IsPlatform)
                    continue;

                float surfaceY = y * 16f;
                if (Math.Abs(surfaceY - allowedSourceY) <= 2f ||
                    Math.Abs(surfaceY - allowedTargetY) <= 2f)
                    continue;

                float tileLeft = x * 16f;
                if (right > tileLeft && left < tileLeft + 16f)
                    return true;
            }
        }

        return false;
    }

    private static bool CanClimb(Player player, NavigationMap map, Node from, Node to)
    {
        // Rope-to-rope edges stay inside one column. Entering or exiting a rope
        // may need a wider horizontal sweep so the complete player hitbox clears
        // the side of a one-way platform instead of climbing straight into its
        // underside. The swept corridor and actual support endpoint remain
        // mandatory, so this does not permit an unsupported horizontal transfer.
        float maxHorizontal = from.Rope && to.Rope ? 16f : 40f;
        if (Math.Abs(to.X - from.X) > maxHorizontal ||
            Math.Abs(to.FootY - from.FootY) > 40f)
            return false;

        // Both endpoints on a rope must belong to the same actual rope column,
        // and every intervening tile row must contain rope. Never bridge a gap.
        if (from.Rope && to.Rope)
        {
            int fromTileX = (int)Math.Floor(from.X / 16f);
            int toTileX = (int)Math.Floor(to.X / 16f);
            if (fromTileX != toTileX)
                return false;

            int fromTileY = (int)Math.Floor(from.FootY / 16f);
            int toTileY = (int)Math.Floor(to.FootY / 16f);
            for (int y = Math.Min(fromTileY, toTileY); y <= Math.Max(fromTileY, toTileY); y++)
            {
                NavigationTile ropeTile = map.Get(fromTileX, y);
                if (!ropeTile.Active || ropeTile.Actuated || !ropeTile.Rope)
                    return false;
            }
        }

        // When entering or leaving a rope, validate the rope endpoint itself;
        // the other endpoint must already be a real supported surface.
        if (from.Rope != to.Rope)
        {
            Node ropeNode = from.Rope ? from : to;
            int ropeX = (int)Math.Floor(ropeNode.X / 16f);
            int ropeY = (int)Math.Floor(ropeNode.FootY / 16f);
            NavigationTile endpoint = map.Get(ropeX, ropeY);
            if (!endpoint.Active || endpoint.Actuated || !endpoint.Rope)
                return false;
        }

        return IsClimbCorridorClear(player, map, from, to);
    }

    private static bool IsClimbCorridorClear(
        Player player, NavigationMap map, Node from, Node to)
    {
        float span = Math.Max(Math.Abs(to.X - from.X), Math.Abs(to.FootY - from.FootY));
        int samples = Math.Max(2, (int)Math.Ceiling(span / 4f));
        for (int i = 0; i <= samples; i++)
        {
            float u = i / (float)samples;
            float centerX = Lerp(from.X, to.X, u);
            float footY = Lerp(from.FootY, to.FootY, u);
            if (!PoseClear(player, map, centerX, footY, -1, -1))
                return false;
        }

        return true;
    }

    private static bool TryGetSurfaceOffset(
        NavigationTile tile,
        float localX,
        out float offset,
        out bool platform,
        out bool slope)
    {
        offset = 0f;
        platform = false;
        slope = false;
        if (!tile.IsSupportSurface)
            return false;

        if (tile.SolidTop)
        {
            platform = true;
            offset = 0f;
            return true;
        }

        if (!tile.Solid)
            return false;

        switch (tile.Shape)
        {
            case NavigationTileShape.FullBlock:
                offset = 0f;
                return true;
            case NavigationTileShape.HalfBlock:
                offset = 8f;
                return true;
            case NavigationTileShape.SlopeDownRight:
                offset = localX;
                slope = true;
                return true;
            case NavigationTileShape.SlopeDownLeft:
                offset = 16f - localX;
                slope = true;
                return true;
            default:
                // Upside-facing slope triangles are ceilings/undersides, not
                // stable gravity-facing walking surfaces.
                return false;
        }
    }

    private static float HighestSurfaceUnderHitbox(
        NavigationMap map,
        float centerX,
        int playerWidth,
        float candidateFootY)
    {
        float left = centerX - playerWidth * 0.5f;
        float right = centerX + playerWidth * 0.5f;
        int minX = (int)Math.Floor(left / 16f);
        int maxX = (int)Math.Floor((right - 0.001f) / 16f);
        // The support point under the far edge of the hitbox can be up to
        // one player-width above the surface below its center (notably on slopes).
        // Include that full span, then let exact AABB collision validation reject
        // any apparent support that is actually an overhead obstruction.
        int minY = (int)Math.Floor((candidateFootY - WalkHeightDelta - 4f) / 16f);
        int maxY = (int)Math.Floor((candidateFootY + WalkHeightDelta + 4f) / 16f);
        float highest = float.PositiveInfinity;

        for (int x = minX; x <= maxX; x++)
        {
            float tileLeft = x * 16f;
            float overlapLeft = Math.Max(left, tileLeft);
            float overlapRight = Math.Min(right, tileLeft + 16f);
            if (overlapRight <= overlapLeft)
                continue;

            for (int y = minY; y <= maxY; y++)
            {
                NavigationTile tile = map.Get(x, y);
                if (!TryGetSurfaceOffset(
                    tile, (overlapLeft + overlapRight) * 0.5f - tileLeft,
                    out float offset, out _, out _))
                    continue;

                float localContact = tile.Shape switch
                {
                    NavigationTileShape.SlopeDownRight =>
                        Math.Clamp(overlapLeft - tileLeft, 0.25f, 15.75f),
                    NavigationTileShape.SlopeDownLeft =>
                        Math.Clamp(overlapRight - tileLeft, 0.25f, 15.75f),
                    _ => Math.Clamp(centerX - tileLeft, 0.25f, 15.75f)
                };
                if (tile.Shape is NavigationTileShape.SlopeDownRight or NavigationTileShape.SlopeDownLeft)
                {
                    if (tile.Shape == NavigationTileShape.SlopeDownRight)
                        offset = localContact;
                    else
                        offset = 16f - localContact;
                }

                float surfaceY = y * 16f + offset;
                if (Math.Abs(surfaceY - candidateFootY) <= WalkHeightDelta + 4f &&
                    surfaceY < highest)
                    highest = surfaceY;
            }
        }

        return float.IsFinite(highest) ? highest : candidateFootY;
    }

    private static bool TryBuildEdgeLandingNode(
        Player player,
        NavigationMap map,
        Node target,
        float direction,
        out Node landing,
        float overlapPixels = LandingEdgeOverlapPixels)
    {
        landing = target;
        if (!float.IsFinite(overlapPixels) || overlapPixels <= 0f)
            return false;
        if (direction == 0f || target.Rope || target.Slope ||
            target.SupportX < 0 || target.SupportY < 0)
            return false;

        NavigationTile support = map.Get(target.SupportX, target.SupportY);
        float localContactX = direction > 0f ? 0.5f : 15.5f;
        if (!TryGetSurfaceOffset(support, localContactX,
            out float surfaceOffset, out _, out bool slope) || slope)
            return false;

        float supportTop = target.SupportY * 16f + surfaceOffset;
        if (Math.Abs(supportTop - target.FootY) > 2f)
            return false;

        float supportEdgeX = direction > 0f
            ? target.SupportX * 16f
            : (target.SupportX + 1) * 16f;
        float centerX = direction > 0f
            ? supportEdgeX - player.width * 0.5f + overlapPixels
            : supportEdgeX + player.width * 0.5f - overlapPixels;
        var candidate = new Node(centerX, target.FootY,
            target.SupportX, target.SupportY, target.Platform,
            false, false, EdgeSupport: true);
        if (!HasStableSupport(player, map, candidate) ||
            !PoseClear(player, map, candidate.X, candidate.FootY,
                candidate.SupportX, candidate.SupportY))
            return false;

        landing = candidate;
        return true;
    }

    private static bool HasStableSupport(Player player, NavigationMap map, Node node)
    {
        if (node.Rope)
            return true;

        float left = node.X - player.width * 0.5f;
        float right = node.X + player.width * 0.5f;
        Span<float> samples = stackalloc float[5]
        {
            left + 0.5f,
            left + 3f,
            node.X,
            right - 3f,
            right - 0.5f
        };
        int supported = 0;
        bool slopeSupport = false;

        for (int sampleIndex = 0; sampleIndex < samples.Length; sampleIndex++)
        {
            float sampleX = samples[sampleIndex];
            int minTileX = (int)Math.Floor(sampleX / 16f);
            int minTileY = (int)Math.Floor((node.FootY - 18f) / 16f);
            int maxTileY = (int)Math.Floor((node.FootY + 4f) / 16f);
            for (int y = minTileY; y <= maxTileY; y++)
            {
                NavigationTile tile = map.Get(minTileX, y);
                float localX = Math.Clamp(sampleX - minTileX * 16f, 0.25f, 15.75f);
                if (!TryGetSurfaceOffset(tile, localX, out float offset, out _, out bool slope))
                    continue;
                float surfaceY = y * 16f + offset;
                if (Math.Abs(surfaceY - node.FootY) <= (slope ? 12f : 4f))
                {
                    supported++;
                    slopeSupport |= slope;
                    break;
                }
            }
        }

        bool tileSupport = supported >= 2 ||
            ((node.EdgeSupport || slopeSupport) && supported >= 1);
        if (!tileSupport)
            return false;

        // A node may be generated from snapshot surface metadata, but a solid
        // stance is not accepted until Terraria's own collision kernel confirms
        // contact beneath the complete player hitbox. Platforms remain governed
        // by the explicit one-way support query above.
        return node.Platform || HasVanillaSolidSupport(player, node.X, node.FootY);
    }

    private static bool HasVanillaSolidSupport(
        Player player, float centerX, float footY)
    {
        if (player == null || player.width <= 0 ||
            !float.IsFinite(centerX) || !float.IsFinite(footY))
            return false;

        Vector2 supportProbe = new(
            centerX - player.width * 0.5f,
            footY - 1f);
        return Collision.SolidCollision(supportProbe, player.width, 2);
    }

    private static void FindSupportTile(
        NavigationMap map,
        float centerX,
        float footY,
        int width,
        out int supportX,
        out int supportY,
        out bool platform,
        out bool slope)
    {
        supportX = -1;
        supportY = -1;
        platform = false;
        slope = false;
        float bestDelta = float.PositiveInfinity;
        float left = centerX - width * 0.5f;
        float right = centerX + width * 0.5f;
        int minX = (int)Math.Floor(left / 16f);
        int maxX = (int)Math.Floor((right - 0.001f) / 16f);
        int minY = (int)Math.Floor((footY - 20f) / 16f);
        int maxY = (int)Math.Floor((footY + 5f) / 16f);

        for (int x = minX; x <= maxX; x++)
        {
            NavigationTile tileCandidate;
            float contactX = Math.Clamp(centerX, x * 16f + 0.25f, x * 16f + 15.75f);
            for (int y = minY; y <= maxY; y++)
            {
                tileCandidate = map.Get(x, y);
                if (!TryGetSurfaceOffset(tileCandidate, contactX - x * 16f,
                    out float offset, out bool isPlatform, out bool isSlope))
                    continue;

                float candidateY = y * 16f + offset;
                float delta = Math.Abs(candidateY - footY);
                if (delta >= bestDelta || delta > 20f)
                    continue;

                bestDelta = delta;
                supportX = x;
                supportY = y;
                platform = isPlatform;
                slope = isSlope;
            }
        }
    }

    private static bool PoseClear(
        Player player,
        NavigationMap map,
        float centerX,
        float footY,
        int ignoredSupportX,
        int ignoredSupportY)
    {
        var position = new Vector2(centerX - player.width * 0.5f, footY - player.height);
        if (map.IntersectsUnknown(position, player.width, player.height) ||
            Collision.LavaCollision(position, player.width, player.height) ||
            map.IntersectsLava(position, player.width, player.height))
            return false;

        // The body box ends above its feet. Probe below it as well: standing
        // directly over a lava-filled floor tile is still a hazardous contact.
        var feetProbe = new Vector2(position.X, position.Y + player.height - 1f);
        if (map.IntersectsLava(feetProbe, player.width, 4))
            return false;

        // Use Terraria's own collision kernel for every candidate pose. The
        // immutable tile snapshot remains authoritative for unknown cells,
        // doors and hazards, but we no longer maintain a second implementation
        // of vanilla solid/slope/half-block body intersection here.
        if (Collision.SolidCollision(position, player.width, player.height - 2))
            return false;

        float right = position.X + player.width;
        float bottom = position.Y + player.height - 2f;
        int minX = (int)Math.Floor(position.X / 16f);
        int maxX = (int)Math.Floor((right - 0.001f) / 16f);
        int minY = (int)Math.Floor(position.Y / 16f);
        int maxY = (int)Math.Floor((bottom - 0.001f) / 16f);

        for (int x = minX; x <= maxX; x++)
        {
            for (int y = minY; y <= maxY; y++)
            {
                NavigationTile tile = map.Get(x, y);
                if (tile.IsLava || tile.IsClosedDoorBlocking)
                    return false;
            }
        }

        return true;
    }

    private static bool IsAirborneStart(
        Player player,
        NavigationMap map,
        float clientX,
        float clientY,
        float velocityY)
    {
        // A player with positive vertical velocity has already left the
        // support surface, even if the broad collision probe still clips a ledge
        // by one or two pixels. This is exactly the edge case reported by the
        // genuine client's post-physics telemetry.
        if (velocityY > 0.65f || velocityY < -0.15f)
            return true;
        var probe = new Vector2(clientX, clientY + player.height - 1f);
        return !map.HasSupportBelow(probe, player.width, 4);
    }

    private static bool IsGoal(Node node, float x, float y, float rangeX, float rangeY)
        => Math.Abs(node.X - x) <= rangeX &&
           Math.Abs((node.FootY - 21f) - y) <= rangeY;

    private static float Heuristic(Node node, float targetX, float targetY, float rangeX, float rangeY)
    {
        float dx = Math.Max(0f, Math.Abs(node.X - targetX) - rangeX);
        float dy = Math.Max(0f, Math.Abs((node.FootY - 21f) - targetY) - rangeY);
        return (dx + dy) / 16f;
    }

    internal static float CalculateEarliestRunUpLaunchOffset(
        float runUpDistance,
        float initialHorizontalSpeed)
        => GenuineClientSteering.CalculateRunUpLaunchOffset(
            runUpDistance,
            initialHorizontalSpeed,
            BaseRunAcceleration,
            RunSpeedEnvelope,
            MinimumRunUpLaunchSpeed,
            GenuineClientSteering.RunUpLaunchTolerancePixels);

    private static float CalculateRunUpDistance(Node from, Node to)
    {
        if (from.Rope)
            return 0f;

        float horizontal = Math.Abs(to.X - from.X);
        float rise = Math.Max(0f, from.FootY - to.FootY);
        // Short gaps can still benefit from a real supported run-up. The exact
        // available speed is simulated and the vanilla jump arc must still pass.
        if (horizontal < 48f && rise < 64f)
            return 0f;

        // Slope support is a valid runway when its contour remains clear and
        // supported for the complete acceleration segment.
        return horizontal >= 48f ? MaximumRunUpDistance : 0f;
    }

    private static bool TryFindSupportedRunUpStart(
        Player player,
        NavigationMap map,
        Node takeoff,
        int launchDirection,
        float maximumDistance,
        float initialHorizontalSpeed,
        out Node runUpStart,
        out float supportedDistance)
    {
        runUpStart = takeoff;
        supportedDistance = 0f;
        if (launchDirection == 0 || maximumDistance < 4f)
            return false;

        for (float distance = maximumDistance; distance >= 4f; distance -= 4f)
        {
            float reachedSpeed = GenuineClientSteering.CalculateRunSpeedAfterDistance(
                initialHorizontalSpeed, BaseRunAcceleration, RunSpeedEnvelope, distance);
            if (reachedSpeed + 0.001f < MinimumSupportedRunUpSpeed)
                continue;

            if (!TryBuildSupportedRunUpPose(
                player, map, takeoff, -launchDirection, distance,
                out Node candidate, out _))
                continue;

            runUpStart = candidate;
            supportedDistance = distance;
            return true;
        }

        return false;
    }

    private static bool TryBuildSupportedRunUpPose(
        Player player,
        NavigationMap map,
        Node from,
        float direction,
        float distance,
        out Node launch,
        out string rejection)
    {
        launch = from;
        rejection = string.Empty;
        if (distance <= 0.01f)
            return true;
        if (from.Rope || direction == 0f)
        {
            rejection = "run-up requires a grounded non-rope surface";
            return false;
        }

        int samples = Math.Max(1, (int)Math.Ceiling(distance / 4f));
        float previousFootY = from.FootY;
        for (int i = 1; i <= samples; i++)
        {
            float x = from.X + direction * distance * (i / (float)samples);
            float footY = HighestSurfaceUnderHitbox(
                map, x, player.width, previousFootY);
            if (!float.IsFinite(footY) ||
                Math.Abs(footY - previousFootY) > WalkHeightDelta + 4f)
            {
                rejection = $"support contour discontinuity at x={x:0.0}";
                return false;
            }

            FindSupportTile(
                map, x, footY, player.width,
                out int supportX, out int supportY,
                out bool platform, out bool slope);
            var candidate = new Node(
                x, footY, supportX, supportY, platform, false, slope);
            if (!HasStableSupport(player, map, candidate))
                candidate = candidate with { EdgeSupport = true };
            if (!PoseClear(
                    player, map, candidate.X, candidate.FootY,
                    candidate.SupportX, candidate.SupportY) ||
                !HasStableSupport(player, map, candidate) ||
                !map.HasSupportBelow(
                    new Vector2(candidate.X - player.width * 0.5f, candidate.FootY - 1f),
                    player.width, 4) ||
                (!candidate.Platform && !HasVanillaSolidSupport(
                    player, candidate.X, candidate.FootY)))
            {
                rejection = $"no stable support at x={x:0.0} foot={footY:0.0}";
                return false;
            }

            launch = candidate;
            previousFootY = footY;
        }

        return true;
    }

    private static List<SurfaceWaypoint> Reconstruct(
        Player player,
        NavigationMap map,
        List<Node> nodes,
        int[] parents,
        SurfaceMoveKind[] parentMoves,
        bool[] parentRequiresEngineConfirmation,
        int goalIndex,
        float initialVelocityX)
    {
        var reversed = new List<(
            Node node, Node source, int sourceIndex,
            SurfaceMoveKind move, bool requiresEngineConfirmation)>();
        int index = goalIndex;
        while (index > 0)
        {
            int parent = parents[index];
            if (parent < 0)
                return new List<SurfaceWaypoint>();
            reversed.Add((
                nodes[index], nodes[parent], parent, parentMoves[index],
                parentRequiresEngineConfirmation[index]));
            index = parent;
        }
        reversed.Reverse();

        // Collapse straight walking runs but preserve every physically distinct
        // transition. A RunUp waypoint is only a supported forward takeoff
        // position; it must not be interpreted as extra jump range or speed.
        var result = new List<SurfaceWaypoint>();
        for (int i = 0; i < reversed.Count; i++)
        {
            var current = reversed[i];
            bool last = i == reversed.Count - 1;
            bool nextChangesMove = !last && reversed[i + 1].move != current.move;
            bool nextIsJump = !last && reversed[i + 1].move == SurfaceMoveKind.Jump;
            bool nextChangesDirection = !last &&
                Math.Sign(reversed[i + 1].node.X - current.node.X) !=
                Math.Sign(current.node.X - current.source.X);

            if (current.move == SurfaceMoveKind.Jump)
            {
                float runUp = CalculateRunUpDistance(current.source, current.node);
                bool hasRunUpWaypoint = false;
                if (runUp > 0f)
                {
                    int direction = Math.Sign(current.node.X - current.source.X);
                    float sourceSpeed = current.sourceIndex == 0
                        ? Math.Clamp(Math.Max(0f, initialVelocityX * direction), 0f, RunSpeedEnvelope)
                        : 0f;
                    if (TryFindSupportedRunUpStart(
                        player, map, current.source, direction, runUp, sourceSpeed,
                        out Node runUpStart, out float supportedDistance))
                    {
                        result.Add(new SurfaceWaypoint(
                            runUpStart.X, runUpStart.FootY, SurfaceMoveKind.RunUpStart));
                        float plannedLaunchSpeed = GenuineClientSteering.CalculateRunSpeedAfterDistance(
                            sourceSpeed, BaseRunAcceleration, RunSpeedEnvelope, supportedDistance);
                        result.Add(new SurfaceWaypoint(
                            current.source.X, current.source.FootY,
                            SurfaceMoveKind.RunUp, plannedLaunchSpeed));
                        hasRunUpWaypoint = supportedDistance > 0f;
                    }
                }

                // Approach a real grounded take-off stance before the landing
                // waypoint is allowed to request the Jump key.
                if (!hasRunUpWaypoint)
                    result.Add(new SurfaceWaypoint(
                        current.source.X, current.source.FootY, SurfaceMoveKind.Takeoff));

                // CanJump validates the arc against the earliest legal edge-contact
                // stance. The live controller must target that same stance; aiming
                // at the center of the support tile can leave the hitbox short of
                // the platform and turn a valid one-pixel landing into a fall.
                Node jumpLanding = TryBuildEdgeLandingNode(
                    player, map, current.node,
                    Math.Sign(current.node.X - current.source.X),
                    out Node edgeLanding,
                    current.requiresEngineConfirmation
                        ? EngineCandidateLandingOverlapPixels
                        : LandingEdgeOverlapPixels)
                    ? edgeLanding
                    : current.node;
                result.Add(new SurfaceWaypoint(
                    jumpLanding.X, jumpLanding.FootY, SurfaceMoveKind.Jump));
            }
            // The following Jump waypoint emits its own Takeoff or
            // RunUpStart/RunUp sequence at this node. Emitting the Walk endpoint
            // first would walk past the runway start and then force a backtrack.
            else if (current.move != SurfaceMoveKind.Walk ||
                     last || (!nextIsJump && (nextChangesMove || nextChangesDirection)))
            {
                result.Add(new SurfaceWaypoint(current.node.X, current.node.FootY, current.move));
            }
        }
        return result;
    }

    private static float Lerp(float a, float b, float t) => a + (b - a) * t;
}

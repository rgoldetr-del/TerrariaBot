using TerrariaBot.ClientRuntime;

namespace FakePlayer;

internal readonly record struct GenuineSteeringMemory(
    DateTime NextJumpUtc,
    bool JumpHeld,
    bool JumpAirborne,
    DateTime JumpStartedUtc,
    bool JumpArmed = false);

internal readonly record struct GenuineSteeringPlan(
    AdapterInput Input,
    GenuineSteeringMemory Memory);

internal enum GenuineRecoveryCause : byte
{
    None,
    UnexpectedSupportLoss,
    FailedJumpTakeoff,
    UnexpectedJumpLanding,
    StalledWaypoint
}

internal readonly record struct GenuineRecoveryObservation(
    bool MovementExpected,
    bool AdapterBlocked,
    bool PreviouslyGrounded,
    bool Grounded,
    bool ExpectedSupportLoss,
    bool JumpWaypoint,
    bool JumpHeld,
    bool JumpAirborne,
    DateTime JumpStartedUtc,
    DateTime LastProgressUtc,
    DateTime Now,
    bool UnexpectedJumpLanding);

/// <summary>One post-physics sample from the genuine Terraria engine.</summary>
internal readonly record struct HorizontalMotionSample(
    float CenterX, float GoalCenterX, float VelocityX, float VelocityY,
    bool Left, bool Right, bool Jump, bool Grounded);

/// <summary>One observed frame of a jump after the genuine Terraria.Player.Update call.</summary>
internal readonly record struct JumpMotionSample(
    int Tick, float FootYBefore, float FootYAfter, float VelocityY,
    bool JumpPressed, bool GroundedBefore, bool GroundedAfter);

internal readonly record struct JumpMotionResult(
    bool Passed, int JumpCount, float MinimumPeakRisePixels, float MaximumPeakRisePixels,
    int FirstTakeoffTick, int FirstApexTick, int FirstLandingTick,
    int FirstReleaseTick, int TotalJumpHoldTicks, string Diagnostic);

/// <summary>One observed post-physics frame used to validate falling and platform drop-through.</summary>
internal readonly record struct FallMotionSample(
    int Tick, float FootYBefore, float FootYAfter, float VelocityY,
    bool DownPressed, bool JumpPressed, bool GroundedBefore, bool GroundedAfter);

internal readonly record struct FallMotionResult(
    bool Passed, int FallCount, int DropThroughCount,
    int FirstFallTakeoffTick, int FirstFallLandingTick,
    int FirstDropThroughTick, int FirstDropLandingTick,
    int MaximumDropPulseTicks, string Diagnostic);

/// <summary>
/// Converts an already validated surface waypoint into real input keys.
/// It never detects obstacles or invents jumps; only SurfaceNavigator may
/// request a Jump edge. Terraria remains the sole physics runtime.
/// </summary>
internal static class GenuineClientSteering
{
    private static readonly TimeSpan JumpRetryDelay = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan JumpSafetyTimeout = TimeSpan.FromMilliseconds(900);

    // Consecutive one-way-platform drops must preserve the same cooldown in
    // the live controller and the vanilla-engine mobility runner.
    internal const int DropThroughPulseDurationTicks = 2;
    internal const int DropThroughCooldownTicks = 54;
    internal static readonly TimeSpan DropThroughRetryDelay = TimeSpan.FromMilliseconds(900);

    // Vanilla Terraria treats Jump as an actual jump even while Down is held.
    // A one-way-platform drop is therefore a Down-only input, never Down+Jump.
    internal static AdapterInput ApplyDropThroughPulse(AdapterInput fallInput, bool pressed)
        => fallInput with { Down = pressed, Jump = false };

    // The real engine trace showed that launching 12-15px before the take-off
    // marker leaves the player short of the far ledge. Keep the lead window tight,
    // but allow a bounded overshoot so the controller does not reverse and lose speed.
    internal const float MinimumRunUpLaunchSpeed = 2.0f;
    internal const float RunUpLaunchTolerancePixels = 6f;

    // A descending player can be caught by a solid tile's corner during
    // Terraria's combined horizontal/vertical collision resolution. Bound the
    // extra contact window to four frames of the actual horizontal speed cap;
    // never apply it to one-way platforms or non-solid landing surfaces.
    internal static bool HasRequiredSurfaceSupportOverlap(
        float overlapPixels,
        float minimumOverlapPixels)
    {
        if (!float.IsFinite(overlapPixels) ||
            !float.IsFinite(minimumOverlapPixels) ||
            overlapPixels <= 0f ||
            minimumOverlapPixels <= 0f)
            return false;

        return overlapPixels >= minimumOverlapPixels;
    }

    internal static float GetSolidEdgeLandingSweepAllowance(
        float maximumHorizontalSpeed,
        bool solidSupport)
    {
        if (!solidSupport || !float.IsFinite(maximumHorizontalSpeed) ||
            maximumHorizontalSpeed <= 0f)
            return 0f;

        return Math.Min(12f, maximumHorizontalSpeed * 4f);
    }

    internal static bool CanReachJumpLanding(
        float availableHorizontalDistance,
        float requiredHorizontalDistance,
        float diagonalLandingAllowance)
    {
        if (!float.IsFinite(availableHorizontalDistance) ||
            !float.IsFinite(requiredHorizontalDistance) ||
            !float.IsFinite(diagonalLandingAllowance) ||
            availableHorizontalDistance < 0f ||
            requiredHorizontalDistance < 0f ||
            diagonalLandingAllowance < 0f)
            return false;

        return requiredHorizontalDistance <=
            availableHorizontalDistance + diagonalLandingAllowance + 0.01f;
    }

    internal static float CalculateRunDistance(
        float initialSpeed,
        float frames,
        float acceleration,
        float maximumSpeed)
    {
        if (!float.IsFinite(initialSpeed) ||
            !float.IsFinite(frames) ||
            !float.IsFinite(acceleration) ||
            !float.IsFinite(maximumSpeed) ||
            frames <= 0f || acceleration < 0f || maximumSpeed <= 0f)
            return 0f;

        float speed = Math.Clamp(initialSpeed, 0f, maximumSpeed);
        int fullFrames = (int)Math.Floor(frames);
        float distance = 0f;
        for (int frame = 0; frame < fullFrames; frame++)
        {
            speed = Math.Min(maximumSpeed, speed + acceleration);
            distance += speed;
        }

        float partialFrame = frames - fullFrames;
        if (partialFrame > 0f)
        {
            speed = Math.Min(maximumSpeed, speed + acceleration);
            distance += speed * partialFrame;
        }
        return distance;
    }

    /// <summary>Simulates discrete horizontal acceleration over a validated supported runway.</summary>
    internal static float CalculateRunSpeedAfterDistance(
        float initialSpeed,
        float acceleration,
        float maximumSpeed,
        float distance)
    {
        if (!float.IsFinite(initialSpeed) || !float.IsFinite(acceleration) ||
            !float.IsFinite(maximumSpeed) || !float.IsFinite(distance) ||
            acceleration < 0f || maximumSpeed <= 0f || distance < 0f)
            return 0f;

        float speed = Math.Clamp(initialSpeed, 0f, maximumSpeed);
        float travelled = 0f;
        for (int tick = 0; tick < 10000 && travelled + 0.0001f < distance; tick++)
        {
            speed = Math.Min(maximumSpeed, speed + acceleration);
            travelled += speed;
        }
        return speed;
    }

    internal static bool IsRunUpStartReady(
        float deltaX,
        float footDelta,
        bool grounded,
        float horizontalTolerance = 6f)
        => grounded && float.IsFinite(deltaX) && float.IsFinite(footDelta) &&
           float.IsFinite(horizontalTolerance) && horizontalTolerance >= 0f &&
           Math.Abs(deltaX) <= horizontalTolerance && Math.Abs(footDelta) <= 8f;

    internal static bool IsTakeoffReady(
        float deltaX,
        float footDelta,
        bool grounded,
        float horizontalTolerance = 6f,
        bool onRope = false)
        => (grounded || onRope) && float.IsFinite(deltaX) && float.IsFinite(footDelta) &&
           float.IsFinite(horizontalTolerance) && horizontalTolerance >= 0f &&
           Math.Abs(deltaX) <= horizontalTolerance && Math.Abs(footDelta) <= 8f;

    internal static float CalculateRunUpLaunchOffset(
        float runUpDistance,
        float initialHorizontalSpeed,
        float acceleration,
        float maximumSpeed,
        float minimumLaunchSpeed,
        float launchTolerance)
    {
        if (!float.IsFinite(runUpDistance) ||
            !float.IsFinite(initialHorizontalSpeed) ||
            !float.IsFinite(acceleration) ||
            !float.IsFinite(maximumSpeed) ||
            !float.IsFinite(minimumLaunchSpeed) ||
            !float.IsFinite(launchTolerance) ||
            runUpDistance <= 0f || acceleration <= 0f || maximumSpeed <= 0f)
            return 0f;

        float launchSpeed = Math.Clamp(minimumLaunchSpeed, 0f, maximumSpeed);
        float speed = Math.Clamp(initialHorizontalSpeed, 0f, maximumSpeed);
        int ticksToLaunchSpeed = (int)Math.Ceiling(
            Math.Max(0f, launchSpeed - speed) / acceleration);
        float accelerationDistance = CalculateRunDistance(
            speed, ticksToLaunchSpeed, acceleration, maximumSpeed);
        float windowEntryDistance = Math.Max(0f, runUpDistance - Math.Max(0f, launchTolerance));
        return Math.Max(windowEntryDistance, accelerationDistance);
    }
    private const float RunUpOvershootTolerance = 18f;
    internal const float WaypointHorizontalArrivalTolerance = 14f;
    // Rope nodes require actual player-hitbox overlap; the generic 14px
    // waypoint tolerance can stop just outside the rope tile.
    internal const float ClimbHorizontalArrivalTolerance = 4f;
    internal const float ClimbHorizontalStopDistance = 2f;
    // A jump landing is a physical edge-contact target, not a broad walk-in
    // waypoint. Keep the base braking band tight; velocity-aware coast distance
    // still provides the required momentum braking before touchdown.
    internal const float JumpHorizontalStopDistance = 2f;
    internal const float StepUpHorizontalStopDistance = 2f;

    internal static float GetWalkWaypointStopDistance(
        float defaultStopDistance,
        bool grounded,
        float targetFootDelta)
    {
        if (!float.IsFinite(defaultStopDistance) || !float.IsFinite(targetFootDelta))
            return 0f;

        return grounded && targetFootDelta < -2f
            ? StepUpHorizontalStopDistance
            : Math.Clamp(defaultStopDistance, 10f, 18f);
    }
    internal const float ClimbExitVerticalClearancePixels = 4f;
    internal const float ResourceInteractionRangePixels = 80f;
    private const float MinimumTowardSpeedForBraking = 0.65f;
    // Telemetry from Terraria 1.4.6.2 shows about 0.1 px/tick of horizontal drag with no direction held.
    private const float HorizontalNoInputDeceleration = 0.1f;
    private const float MaximumBrakingMarginPixels = 48f;
    // The naked-client telemetry rises by about 0.4 vertical-velocity px/tick per frame.
    // This estimate predicts landing contact only; it never changes Player.Update.
    private const float EstimatedVerticalGravityPerTick = 0.4f;
    private const float JumpLandingOvershootAllowancePixels = 8f;
    internal const int MaxRoutePlanFailures = 3;
    internal const int MaxStuckRouteReplans = 4;
    internal static readonly TimeSpan FailedJumpTakeoffTimeout = TimeSpan.FromMilliseconds(450);
    internal static readonly TimeSpan StuckWaypointTimeout = TimeSpan.FromMilliseconds(2600);

    /// <summary>
    /// Classifies recovery from real client observations. The caller must pass
    /// false for MovementExpected while there is no active waypoint, the order is
    /// idle, or an adapter/UI gate has paused movement. No physics are inferred.
    /// </summary>
    internal static GenuineRecoveryCause DetectRecoveryCause(
        in GenuineRecoveryObservation observation)
    {
        if (!observation.MovementExpected || observation.AdapterBlocked ||
            observation.Now == DateTime.MinValue)
            return GenuineRecoveryCause.None;

        if (observation.UnexpectedJumpLanding)
            return GenuineRecoveryCause.UnexpectedJumpLanding;

        if (observation.PreviouslyGrounded &&
            !observation.Grounded &&
            !observation.ExpectedSupportLoss)
            return GenuineRecoveryCause.UnexpectedSupportLoss;

        if (observation.JumpWaypoint &&
            observation.JumpHeld &&
            !observation.JumpAirborne &&
            observation.Grounded &&
            observation.JumpStartedUtc != DateTime.MinValue &&
            observation.Now >= observation.JumpStartedUtc &&
            observation.Now - observation.JumpStartedUtc >= FailedJumpTakeoffTimeout)
            return GenuineRecoveryCause.FailedJumpTakeoff;

        if (observation.LastProgressUtc != DateTime.MinValue &&
            observation.Now >= observation.LastProgressUtc &&
            observation.Now - observation.LastProgressUtc >= StuckWaypointTimeout)
            return GenuineRecoveryCause.StalledWaypoint;

        return GenuineRecoveryCause.None;
    }

    /// <summary>
    /// Recovery is bounded per failed route episode. Repeating a previously
    /// failed route is an immediate escalation, even when the numeric budget
    /// still has room; this prevents A-B-A route oscillation.
    /// </summary>
    internal static bool ShouldEscalateRecovery(int recoveryAttempts, bool repeatedFailedRoute)
        => repeatedFailedRoute || recoveryAttempts >= MaxStuckRouteReplans;

    internal static bool IsUnexpectedJumpLanding(
        bool jumpWaypoint,
        bool jumpWasAirborne,
        bool grounded,
        float currentCenterX,
        float currentFootY,
        float targetCenterX,
        float targetFootY,
        float horizontalTolerance = WaypointHorizontalArrivalTolerance,
        float verticalTolerance = 12f)
        => jumpWaypoint &&
           jumpWasAirborne &&
           grounded &&
           float.IsFinite(currentCenterX) &&
           float.IsFinite(currentFootY) &&
           float.IsFinite(targetCenterX) &&
           float.IsFinite(targetFootY) &&
           (Math.Abs(currentCenterX - targetCenterX) > Math.Max(0f, horizontalTolerance) ||
            Math.Abs(currentFootY - targetFootY) > Math.Max(0f, verticalTolerance));

    /// <summary>
    /// Detects teleport/spawn/network-correction jumps in genuine position telemetry.
    /// The allowance is intentionally wider than ordinary run, jump, terminal fall
    /// and knockback movement; this only discards stale routes, never edits physics.
    /// </summary>
    internal static bool IsPositionDiscontinuity(
        float previousX, float previousY,
        float currentX, float currentY,
        double elapsedSeconds)
    {
        if (!float.IsFinite(previousX) || !float.IsFinite(previousY) ||
            !float.IsFinite(currentX) || !float.IsFinite(currentY) ||
            !double.IsFinite(elapsedSeconds) || elapsedSeconds < 0d)
            return true;

        // A delayed telemetry sample is not itself evidence of a teleport.
        // The previous implementation discarded every route after a >=1s gap,
        // even when the player had moved only a few pixels. On low-FPS clients or
        // during a brief telemetry stall this made the navigator replan forever.
        // The caller already rejects stale *current* telemetry; here compare the
        // observed displacement with a conservative vanilla movement envelope.
        // Only gaps so long that continuity cannot be trusted are unconditional.
        if (elapsedSeconds >= 5d)
            return true;

        float dx = currentX - previousX;
        float dy = currentY - previousY;
        float distanceSquared = dx * dx + dy * dy;
        float boundedElapsed = Math.Clamp((float)elapsedSeconds, 0f, 5f);
        float maximumExpected = 64f + boundedElapsed * 60f * 24f;
        return !float.IsFinite(distanceSquared) || distanceSquared > maximumExpected * maximumExpected;
    }

    internal static int GetDevelopmentDecisionIntervalTicks(int percent, int baseIntervalTicks)
    {
        int baseTicks = Math.Max(1, baseIntervalTicks);
        int normalized = Math.Clamp(percent, 0, 100);
        if (normalized <= 0)
            return int.MaxValue;
        if (normalized >= 100)
            return baseTicks;

        long scaled = ((long)baseTicks * 100L + normalized - 1) / normalized;
        return (int)Math.Clamp(scaled, baseTicks, int.MaxValue);
    }

    internal const float ServerPoseDesyncPauseDistancePixels = 128f;
    internal const float ServerPoseDesyncResumeDistancePixels = 48f;

    internal static float GetServerClientPoseDistance(
        float clientX, float clientY, float serverX, float serverY)
    {
        if (!float.IsFinite(clientX) || !float.IsFinite(clientY) ||
            !float.IsFinite(serverX) || !float.IsFinite(serverY))
            return float.PositiveInfinity;

        float dx = clientX - serverX;
        float dy = clientY - serverY;
        float distanceSquared = dx * dx + dy * dy;
        return float.IsFinite(distanceSquared) ? MathF.Sqrt(distanceSquared) : float.PositiveInfinity;
    }

    internal static bool IsServerClientPoseDesynchronized(float distancePixels, bool alreadyPaused)
    {
        if (!float.IsFinite(distancePixels) || distancePixels < 0f)
            return true;

        float threshold = alreadyPaused
            ? ServerPoseDesyncResumeDistancePixels
            : ServerPoseDesyncPauseDistancePixels;
        return alreadyPaused
            ? distancePixels > threshold
            : distancePixels >= threshold;
    }

    internal static bool ShouldTerminateRouteAfterPlanningFailure(int failures)
        => failures >= MaxRoutePlanFailures;

    // A terminal graph node may be consumed while the player is still inside
    // this waypoint tolerance. Reserve that margin inside the requested target
    // envelope so consuming the last waypoint cannot leave the player outside it.
    internal static float GetRouteTerminalRange(float requestedRange, float waypointArrivalTolerance)
        => Math.Max(0f, requestedRange - Math.Max(0f, waypointArrivalTolerance));

    internal const float MinimumWaypointProgressPixels = 8f;

    internal static bool ShouldWalkOffEdgeForFall(
        bool grounded,
        float currentCenterY,
        float targetCenterY,
        float horizontalDelta)
        => grounded &&
           float.IsFinite(currentCenterY) &&
           float.IsFinite(targetCenterY) &&
           float.IsFinite(horizontalDelta) &&
           targetCenterY - currentCenterY > 12f &&
           // Even a few pixels of horizontal overlap can be the only remaining
           // support contact. Do not brake inside the tighter climb tolerance:
           // the player still has to clear that edge before falling.
           Math.Abs(horizontalDelta) > 2f;

    internal static bool ShouldWalkOffSupportForLowerWalkWaypoint(
        bool walkWaypoint,
        bool grounded,
        float currentCenterY,
        float targetCenterY,
        float horizontalDelta)
        => walkWaypoint &&
           grounded &&
           float.IsFinite(currentCenterY) &&
           float.IsFinite(targetCenterY) &&
           float.IsFinite(horizontalDelta) &&
           targetCenterY - currentCenterY > 12f &&
           Math.Abs(horizontalDelta) > 2f;

    internal static bool IsMeaningfulWaypointProgress(
        float bestDistance,
        float currentDistance,
        float minimumImprovement = MinimumWaypointProgressPixels)
        => float.IsFinite(currentDistance) &&
           (!float.IsFinite(bestDistance) ||
            currentDistance <= bestDistance - Math.Max(0f, minimumImprovement));

    internal static bool ShouldTerminateRouteAfterStuckReplan(int replanAttempts)
        => replanAttempts >= MaxStuckRouteReplans;

    internal static bool IsAdapterInputBlocked(string status)
        => string.Equals(status, "blocked", StringComparison.OrdinalIgnoreCase);

    internal static bool IsRunUpReady(
        float deltaToLaunch,
        float footDelta,
        float horizontalVelocity,
        int launchDirection,
        bool grounded,
        float minimumLaunchSpeed = MinimumRunUpLaunchSpeed)
    {
        if (!grounded || launchDirection == 0 ||
            !float.IsFinite(deltaToLaunch) ||
            !float.IsFinite(footDelta) ||
            !float.IsFinite(horizontalVelocity))
            return false;

        float signedDelta = deltaToLaunch * launchDirection;
        return signedDelta <= RunUpLaunchTolerancePixels &&
               signedDelta >= -RunUpOvershootTolerance &&
               Math.Abs(footDelta) <= 8f &&
               horizontalVelocity * launchDirection >= minimumLaunchSpeed;
    }

    internal static AdapterInput SteerForRunUp(
        float deltaToLaunch,
        int launchDirection,
        bool grounded)
    {
        if (!grounded || launchDirection == 0 || !float.IsFinite(deltaToLaunch))
            return default;

        // A small overshoot is accepted as a valid launch point. Beyond that,
        // reverse toward the take-off marker instead of running farther off the edge.
        int direction = deltaToLaunch * launchDirection < -RunUpOvershootTolerance
            ? -launchDirection
            : launchDirection;
        return new AdapterInput(Left: direction < 0, Right: direction > 0);
    }

    internal static GenuineSteeringPlan Compute(
        float currentX,
        float targetX,
        float verticalVelocity,
        float horizontalStopDistance,
        bool grounded,
        DateTime now,
        GenuineSteeringMemory memory,
        bool jumpRequested = false,
        bool jumpEligible = false,
        int horizontalDirectionOverride = 0)
    {
        float dx = targetX - currentX;
        int direction = Math.Abs(dx) <= horizontalStopDistance
            ? 0
            : dx > 0f ? 1 : -1;
        if (horizontalDirectionOverride is -1 or 1)
            direction = horizontalDirectionOverride;

        DateTime nextJump = memory.NextJumpUtc;
        bool jumpHeld = memory.JumpHeld;
        bool jumpAirborne = memory.JumpAirborne;
        DateTime jumpStarted = memory.JumpStartedUtc;
        bool jumpArmed = memory.JumpArmed;
        bool wasJumpArmed = jumpArmed;
        bool releasedJumpThisTick = false;

        if (jumpHeld)
        {
            if (!grounded)
                jumpAirborne = true;

            // The planner validates the complete vanilla held-jump trajectory.
            // Keep the key down until the real client reaches its observed apex;
            // reaching the target's height early is not a safe release condition.
            bool reachedApex = jumpAirborne && verticalVelocity >= -0.15f;
            bool safetyTimeout = jumpStarted != DateTime.MinValue &&
                                 now - jumpStarted >= JumpSafetyTimeout;

            if (reachedApex || safetyTimeout)
            {
                jumpHeld = false;
                jumpAirborne = false;
                jumpStarted = DateTime.MinValue;
                jumpArmed = true;
                releasedJumpThisTick = true;
            }
        }

        // A new jump is permitted only by an explicit graph edge and a real
        // grounded observation. There is no reactive obstacle-jump fallback.
        // Terraria's vanilla jump latch must observe at least one released input
        // update before a fresh press. This matters when a route starts directly
        // on a Jump waypoint: pressing Jump on the very first client frame can be
        // ignored by Player.Update while the bot walks off its launch support.
        // The first unarmed frame therefore emits Jump=false and arms the edge.
        if (!jumpHeld && !jumpArmed)
            jumpArmed = true;

        if (!jumpHeld && !releasedJumpThisTick && wasJumpArmed &&
            (grounded || jumpEligible) && now >= nextJump && jumpRequested)
        {
            jumpHeld = true;
            jumpAirborne = false;
            jumpStarted = now;
            jumpArmed = false;
            nextJump = now + JumpRetryDelay;
        }
        else if (!jumpHeld && !jumpRequested)
        {
            jumpArmed = true;
        }

        var input = new AdapterInput(
            Left: direction < 0,
            Right: direction > 0,
            Jump: jumpHeld);
        var nextMemory = new GenuineSteeringMemory(
            nextJump, jumpHeld, jumpAirborne, jumpStarted, jumpArmed);
        return new GenuineSteeringPlan(input, nextMemory);
    }

    /// <summary>Checks measured jump arcs from real post-Player.Update telemetry, without simulating physics.</summary>
    internal static JumpMotionResult ValidateJumpMotionSequence(
        IReadOnlyList<JumpMotionSample> samples, int minimumJumpCount,
        float minimumPeakRisePixels, float maximumPeakRisePixels,
        bool requireLanding, bool requireApexRelease)
    {
        if (samples == null || samples.Count == 0)
            return new(false, 0, 0f, 0f, 0, 0, 0, 0, 0, "FAIL no engine frames were captured for jump analysis");
        if (minimumJumpCount < 0 ||
            !float.IsFinite(minimumPeakRisePixels) || minimumPeakRisePixels < 0f ||
            !float.IsFinite(maximumPeakRisePixels) || maximumPeakRisePixels < 0f ||
            (maximumPeakRisePixels > 0f && minimumPeakRisePixels > maximumPeakRisePixels))
            return new(false, 0, 0f, 0f, 0, 0, 0, 0, 0, "FAIL invalid jump-height validation thresholds");

        for (int i = 0; i < samples.Count; i++)
        {
            JumpMotionSample sample = samples[i];
            if (!float.IsFinite(sample.FootYBefore) || !float.IsFinite(sample.FootYAfter) ||
                !float.IsFinite(sample.VelocityY))
                return new(false, 0, 0f, 0f, 0, 0, 0, 0, 0,
                    $"FAIL non-finite jump telemetry at tick {sample.Tick}");
        }

        bool hasJumpContract = minimumJumpCount > 0 || minimumPeakRisePixels > 0f ||
            maximumPeakRisePixels > 0f || requireLanding || requireApexRelease;
        int jumpCount = 0;
        float smallestRise = float.PositiveInfinity;
        float largestRise = 0f;
        int firstTakeoffTick = 0, firstApexTick = 0, firstLandingTick = 0, firstReleaseTick = 0;
        int totalJumpHoldTicks = 0;
        string? failure = null;
        int cursor = 0;
        while (cursor < samples.Count)
        {
            int takeoffIndex = -1;
            for (int i = cursor; i < samples.Count; i++)
            {
                JumpMotionSample sample = samples[i];
                if (sample.GroundedBefore && !sample.GroundedAfter && sample.JumpPressed)
                { takeoffIndex = i; break; }
            }
            if (takeoffIndex < 0) break;

            JumpMotionSample takeoff = samples[takeoffIndex];
            float peakFootY = takeoff.FootYBefore;
            int apexIndex = takeoffIndex;
            int landingIndex = -1;
            for (int i = takeoffIndex; i < samples.Count; i++)
            {
                JumpMotionSample sample = samples[i];
                if (sample.FootYAfter < peakFootY)
                { peakFootY = sample.FootYAfter; apexIndex = i; }
                if (i > takeoffIndex && sample.GroundedAfter)
                { landingIndex = i; break; }
            }

            float rise = Math.Max(0f, takeoff.FootYBefore - peakFootY);
            int flightEnd = landingIndex >= 0 ? landingIndex : samples.Count - 1;
            int heldTicks = 0, releaseIndex = -1;
            bool prematureRelease = false, jumpPressedAgainAfterRelease = false;
            for (int i = takeoffIndex; i <= flightEnd; i++)
            {
                JumpMotionSample sample = samples[i];
                if (sample.JumpPressed)
                    heldTicks++;
                else if (i < apexIndex && sample.VelocityY < -0.15f)
                    prematureRelease = true;
            }

            // The controller observes the previous Player.Update result before
            // preparing the next input. If the player lands immediately after
            // the apex, the first observable Jump release may therefore be one
            // frame after the landing collision. Allow only this tiny boundary
            // window; do not let a later jump count as releasing the prior one.
            int releaseSearchEnd = landingIndex >= 0
                ? Math.Min(samples.Count - 1, landingIndex + 2)
                : samples.Count - 1;
            int nextTakeoffIndex = -1;
            if (landingIndex >= 0)
            {
                for (int i = landingIndex + 1; i <= releaseSearchEnd; i++)
                {
                    JumpMotionSample sample = samples[i];
                    if (sample.GroundedBefore && !sample.GroundedAfter && sample.JumpPressed)
                    { nextTakeoffIndex = i; break; }
                }
                if (nextTakeoffIndex >= 0)
                    releaseSearchEnd = nextTakeoffIndex - 1;
            }

            for (int i = apexIndex; i <= releaseSearchEnd; i++)
            {
                if (!samples[i].JumpPressed)
                { releaseIndex = i; break; }
            }

            // A fresh press after a release is only an error while the original
            // jump is still airborne. A later, separate planned jump is valid.
            if (releaseIndex >= 0 && landingIndex >= 0 && releaseIndex <= landingIndex)
            {
                for (int i = releaseIndex + 1; i <= landingIndex; i++)
                {
                    if (samples[i].JumpPressed)
                    { jumpPressedAgainAfterRelease = true; break; }
                }
            }

            jumpCount++;
            totalJumpHoldTicks += heldTicks;
            smallestRise = Math.Min(smallestRise, rise);
            largestRise = Math.Max(largestRise, rise);
            if (jumpCount == 1)
            {
                firstTakeoffTick = takeoff.Tick;
                firstApexTick = samples[apexIndex].Tick;
                firstLandingTick = landingIndex >= 0 ? samples[landingIndex].Tick : 0;
                firstReleaseTick = releaseIndex >= 0 ? samples[releaseIndex].Tick : 0;
            }
            if (failure == null && minimumPeakRisePixels > 0f && rise + 0.01f < minimumPeakRisePixels)
                failure = $"jump {jumpCount} peak rise {rise:0.0}px is below required {minimumPeakRisePixels:0.0}px";
            if (failure == null && maximumPeakRisePixels > 0f && rise > maximumPeakRisePixels + 0.01f)
                failure = $"jump {jumpCount} peak rise {rise:0.0}px exceeds allowed {maximumPeakRisePixels:0.0}px";
            if (failure == null && prematureRelease && requireApexRelease)
                failure = $"jump {jumpCount} released Jump while the player was still ascending";
            if (failure == null && requireApexRelease && releaseIndex < 0)
                failure = $"jump {jumpCount} did not release Jump at or after the observed apex";
            if (failure == null && requireApexRelease && jumpPressedAgainAfterRelease)
                failure = $"jump {jumpCount} pressed Jump again before landing";
            if (failure == null && requireLanding && landingIndex < 0)
                failure = $"jump {jumpCount} did not produce a grounded landing";
            cursor = landingIndex >= 0 ? landingIndex + 1 : samples.Count;
        }

        if (jumpCount == 0)
        {
            string message = hasJumpContract ? "FAIL no grounded-to-airborne Jump transition was observed" : "not-observed";
            return new(false, 0, 0f, 0f, 0, 0, 0, 0, 0, message);
        }
        if (failure == null && jumpCount < minimumJumpCount)
            failure = $"observed {jumpCount} jump(s), fewer than required {minimumJumpCount}";
        string metrics =
            $"jumps={jumpCount} rise=[{smallestRise:0.0}..{largestRise:0.0}]px " +
            $"firstTakeoff={firstTakeoffTick} firstApex={firstApexTick} firstLanding={firstLandingTick} " +
            $"firstRelease={firstReleaseTick} heldTicks={totalJumpHoldTicks}";
        string diagnostic = failure == null ? "PASS " + metrics : "FAIL " + failure + "; " + metrics;
        return new(failure == null, jumpCount,
            float.IsFinite(smallestRise) ? smallestRise : 0f, largestRise,
            firstTakeoffTick, firstApexTick, firstLandingTick, firstReleaseTick, totalJumpHoldTicks, diagnostic);
    }
    /// <summary>
    /// Validates observed loss of support, bounded Down-only drop-through pulses,
    /// and subsequent grounded landings. It reads engine telemetry only.
    /// </summary>
    internal static FallMotionResult ValidateFallMotionSequence(
        IReadOnlyList<FallMotionSample> samples,
        int minimumFallCount,
        int minimumDropThroughCount,
        bool requireLanding,
        int maximumDropPulseTicks = 2)
    {
        if (samples == null || samples.Count == 0)
            return new(false, 0, 0, 0, 0, 0, 0, 0,
                "FAIL no engine frames were captured for fall analysis");
        if (minimumFallCount < 0 || minimumDropThroughCount < 0 ||
            maximumDropPulseTicks < 1)
            return new(false, 0, 0, 0, 0, 0, 0, 0,
                "FAIL invalid fall/drop-through validation thresholds");

        for (int i = 0; i < samples.Count; i++)
        {
            FallMotionSample sample = samples[i];
            if (!float.IsFinite(sample.FootYBefore) ||
                !float.IsFinite(sample.FootYAfter) ||
                !float.IsFinite(sample.VelocityY))
                return new(false, 0, 0, 0, 0, 0, 0, 0,
                    $"FAIL non-finite fall telemetry at tick {sample.Tick}");
        }

        int fallCount = 0;
        int dropThroughCount = 0;
        int firstFallTakeoffTick = 0;
        int firstFallLandingTick = 0;
        int firstDropThroughTick = 0;
        int firstDropLandingTick = 0;
        int currentDropPulseTicks = 0;
        int maximumObservedDropPulseTicks = 0;
        int unlandedFalls = 0;
        bool invalidDownJumpChord = false;

        for (int i = 0; i < samples.Count; i++)
        {
            FallMotionSample sample = samples[i];
            bool dropPulse = sample.DownPressed && !sample.JumpPressed;
            if (sample.DownPressed && sample.JumpPressed)
                invalidDownJumpChord = true;

            if (dropPulse)
            {
                currentDropPulseTicks++;
                maximumObservedDropPulseTicks = Math.Max(
                    maximumObservedDropPulseTicks, currentDropPulseTicks);
            }
            else
            {
                currentDropPulseTicks = 0;
            }

            // JumpMovement treats Jump as a real jump even when Down is held.
            // Only Down without Jump is a valid one-way-platform drop command;
            // require measured descending motion before counting it as a drop.
            bool descending = sample.FootYAfter > sample.FootYBefore + 0.01f ||
                              sample.VelocityY > 0.15f;
            if (!sample.GroundedBefore || sample.GroundedAfter || !descending ||
                (sample.JumpPressed && !sample.DownPressed))
                continue;

            fallCount++;
            if (firstFallTakeoffTick == 0)
                firstFallTakeoffTick = sample.Tick;

            bool isDropThrough = dropPulse;
            if (isDropThrough)
            {
                dropThroughCount++;
                if (firstDropThroughTick == 0)
                    firstDropThroughTick = sample.Tick;
            }

            int landingIndex = -1;
            for (int next = i + 1; next < samples.Count; next++)
            {
                if (samples[next].GroundedAfter)
                {
                    landingIndex = next;
                    break;
                }
            }

            if (landingIndex >= 0)
            {
                if (firstFallLandingTick == 0)
                    firstFallLandingTick = samples[landingIndex].Tick;
                if (isDropThrough && firstDropLandingTick == 0)
                    firstDropLandingTick = samples[landingIndex].Tick;
            }
            else
            {
                unlandedFalls++;
            }
        }

        string? failure = null;
        if (fallCount < minimumFallCount)
            failure = $"observed {fallCount} real fall transition(s), fewer than required {minimumFallCount}";
        if (failure == null && minimumDropThroughCount > 0 && invalidDownJumpChord)
            failure = "platform drop input included Jump; vanilla one-way-platform drops must use Down without Jump";
        if (failure == null && dropThroughCount < minimumDropThroughCount)
            failure = $"observed {dropThroughCount} Down-only drop-through(s), fewer than required {minimumDropThroughCount}";
        if (failure == null && requireLanding && unlandedFalls > 0)
            failure = $"{unlandedFalls} fall/drop-through transition(s) did not produce a grounded landing";
        if (failure == null && minimumDropThroughCount > 0 &&
            maximumObservedDropPulseTicks > maximumDropPulseTicks)
            failure = $"Down remained held for {maximumObservedDropPulseTicks} consecutive ticks; maximum is {maximumDropPulseTicks}";

        string metrics =
            $"falls={fallCount} dropThroughs={dropThroughCount} " +
            $"firstFallTakeoff={firstFallTakeoffTick} firstFallLanding={firstFallLandingTick} " +
            $"firstDrop={firstDropThroughTick} firstDropLanding={firstDropLandingTick} " +
            $"maxDropPulse={maximumObservedDropPulseTicks}";
        string diagnostic = failure == null ? "PASS " + metrics : "FAIL " + failure + "; " + metrics;
        return new(failure == null, fallCount, dropThroughCount,
            firstFallTakeoffTick, firstFallLandingTick,
            firstDropThroughTick, firstDropLandingTick,
            maximumObservedDropPulseTicks, diagnostic);
    }

    /// <summary>Validates observed action order; it never simulates Terraria physics.</summary>
    internal static string ValidateHorizontalMotionSequence(
        IReadOnlyList<HorizontalMotionSample> samples,
        int expectedDirection,
        bool requireAcceleration,
        bool requireBraking,
        bool requireDirectionReversal,
        bool requireNoJump,
        bool requireGroundedThroughout,
        bool requireStopped,
        float minimumTravelSpeed = 1.5f,
        float stoppedSpeed = 0.8f,
        float minimumBrakingLeadPixels = 14f)
    {
        if (samples == null || samples.Count == 0)
            return "FAIL no engine frames were captured";
        if (expectedDirection is not (-1 or 1))
            return "FAIL expected direction must be -1 or +1";
        if (!float.IsFinite(minimumTravelSpeed) || minimumTravelSpeed <= 0f ||
            !float.IsFinite(stoppedSpeed) || stoppedSpeed < 0f ||
            !float.IsFinite(minimumBrakingLeadPixels) || minimumBrakingLeadPixels < 0f)
            return "FAIL invalid motion-sequence thresholds";
        for (int i = 0; i < samples.Count; i++)
        {
            HorizontalMotionSample sample = samples[i];
            if (!float.IsFinite(sample.CenterX) || !float.IsFinite(sample.GoalCenterX) ||
                !float.IsFinite(sample.VelocityX) || !float.IsFinite(sample.VelocityY))
                return $"FAIL non-finite engine telemetry at tick {i + 1}";
            if (sample.Left && sample.Right)
                return $"FAIL contradictory Left+Right input at tick {i + 1}";
            if (requireNoJump && sample.Jump)
                return $"FAIL unexpected Jump input at tick {i + 1}";
            if (requireGroundedThroughout && !sample.Grounded)
                return $"FAIL player lost ground support at tick {i + 1}";
        }

        int firstDirectionalInput = -1, accelerationIndex = -1;
        int counterSteerIndex = -1, reversalIndex = -1, brakingIndex = -1;
        for (int i = 0; i < samples.Count; i++)
        {
            HorizontalMotionSample sample = samples[i];
            bool inputTowardGoal = expectedDirection > 0
                ? sample.Right && !sample.Left
                : sample.Left && !sample.Right;
            float towardSpeed = sample.VelocityX * expectedDirection;
            if (firstDirectionalInput < 0 && inputTowardGoal)
                firstDirectionalInput = i;
            if (requireDirectionReversal && counterSteerIndex < 0 &&
                inputTowardGoal && towardSpeed < -stoppedSpeed)
                counterSteerIndex = i;
            if (firstDirectionalInput >= 0 && accelerationIndex < 0 &&
                i >= firstDirectionalInput && towardSpeed >= minimumTravelSpeed)
                accelerationIndex = i;
            if (counterSteerIndex >= 0 && reversalIndex < 0 &&
                i > counterSteerIndex && towardSpeed >= minimumTravelSpeed)
                reversalIndex = i;
        }

        if ((requireAcceleration || requireBraking) && firstDirectionalInput < 0)
            return "FAIL no directional input toward the goal was observed";
        if (requireAcceleration && accelerationIndex < 0)
            return $"FAIL no acceleration to {minimumTravelSpeed:0.0}px/tick after directional input";
        if (requireDirectionReversal)
        {
            if (samples[0].VelocityX * expectedDirection >= -stoppedSpeed)
                return "FAIL scenario did not begin with momentum opposite the goal";
            if (counterSteerIndex < 0)
                return "FAIL controller did not counter-steer while momentum pointed away from the goal";
            if (reversalIndex < 0)
                return "FAIL horizontal velocity never reversed toward the goal";
        }

        int movementIndex = requireDirectionReversal ? reversalIndex
            : accelerationIndex >= 0 ? accelerationIndex : firstDirectionalInput;
        if (requireBraking)
        {
            if (movementIndex < 0)
                return "FAIL braking phase has no preceding movement phase";
            for (int i = movementIndex + 1; i + 1 < samples.Count; i++)
            {
                HorizontalMotionSample first = samples[i];
                HorizontalMotionSample second = samples[i + 1];
                float firstSpeed = first.VelocityX * expectedDirection;
                float secondSpeed = second.VelocityX * expectedDirection;
                float remainingDistance = (first.GoalCenterX - first.CenterX) * expectedDirection;
                bool firstNeutral = !first.Left && !first.Right;
                bool secondNeutral = !second.Left && !second.Right;
                bool realDeceleration = secondSpeed <= firstSpeed - 0.02f;
                if (firstNeutral && secondNeutral &&
                    firstSpeed > stoppedSpeed && secondSpeed > stoppedSpeed &&
                    realDeceleration && remainingDistance > minimumBrakingLeadPixels)
                {
                    brakingIndex = i;
                    break;
                }
            }
            if (brakingIndex < 0)
                return "FAIL no neutral-input braking phase was observed before the goal";
        }

        float netProgress = (samples[^1].CenterX - samples[0].CenterX) * expectedDirection;
        if (netProgress < 8f)
            return $"FAIL net horizontal progress was only {netProgress:0.0}px";
        if (requireStopped)
        {
            HorizontalMotionSample last = samples[^1];
            if (Math.Abs(last.VelocityX) > stoppedSpeed || Math.Abs(last.VelocityY) > 0.65f ||
                !last.Grounded)
                return $"FAIL final state is not stable: velocity=({last.VelocityX:0.00},{last.VelocityY:0.00}) grounded={last.Grounded}";
        }
        return $"PASS progress={netProgress:0.0}px accelerationTick={(accelerationIndex >= 0 ? accelerationIndex + 1 : 0)} " +
               $"counterSteerTick={(counterSteerIndex >= 0 ? counterSteerIndex + 1 : 0)} " +
               $"reversalTick={(reversalIndex >= 0 ? reversalIndex + 1 : 0)} " +
               $"brakingTick={(brakingIndex >= 0 ? brakingIndex + 1 : 0)} frames={samples.Count}";
    }

    internal static float GetBrakingStopDistance(
        float baseStopDistance,
        float deltaX,
        float horizontalVelocity)
    {
        float velocityTowardTarget = Math.Max(0f, horizontalVelocity * Math.Sign(deltaX));
        // Terraria keeps substantial horizontal momentum when no direction is
        // held. Estimate the passive coast distance from the observed vanilla
        // drag (v^2 / 2a), rather than the old linear v*4 approximation which
        // stopped steering too late and caused jump landings to overshoot.
        float coastDistance = velocityTowardTarget * velocityTowardTarget /
                              (2f * HorizontalNoInputDeceleration);
        float brakingMargin = Math.Min(MaximumBrakingMarginPixels, coastDistance);
        // Arrival tolerance and passive coast are alternative constraints, not
        // additive distances: adding them made a normal 3px/tick run brake
        // about 61px before the target although its measured coast is ~45px.
        return Math.Max(baseStopDistance, brakingMargin);
    }

    internal static float GetWaypointSteeringStopDistance(
        float baseStopDistance,
        float deltaX,
        float horizontalVelocity,
        float arrivalTolerance,
        float verticalDelta,
        float verticalVelocity)
    {
        float brakingDistance = GetBrakingStopDistance(
            baseStopDistance, deltaX, horizontalVelocity);

        // Jump waypoints are edge-contact landing targets, not ordinary walk-in
        // waypoints. While descending, compare the target gap with the horizontal
        // distance the current momentum can cover before the feet reach the target
        // surface. If passive coast would land short, keep accelerating; if it would
        // overshoot substantially, counter-steer (see GetJumpLandingCounterSteerDirection).
        if (!IsJumpLandingPending(verticalDelta, verticalVelocity))
            return brakingDistance;

        float coastToLanding = EstimateHorizontalCoastBeforeLanding(
            deltaX, horizontalVelocity, verticalDelta, verticalVelocity);
        if (!float.IsFinite(coastToLanding))
            return brakingDistance;

        float gap = Math.Abs(deltaX);
        if (coastToLanding < gap)
            return Math.Max(baseStopDistance, coastToLanding);

        // Within the collision-safe landing envelope, release directional input.
        // A small overshoot is intentionally allowed: the graph target already
        // places the player hitbox at the real one-pixel edge-overlap position.
        if (coastToLanding <= gap + JumpLandingOvershootAllowancePixels)
            return gap + 1f;

        // Passive drag cannot stop in time. The caller supplies the reverse input.
        return Math.Max(0f, baseStopDistance);
    }

    internal static int GetJumpLandingCounterSteerDirection(
        float deltaX,
        float horizontalVelocity,
        float verticalDelta,
        float verticalVelocity)
    {
        if (!IsJumpLandingPending(verticalDelta, verticalVelocity) ||
            !float.IsFinite(deltaX) ||
            Math.Abs(deltaX) <= 0.01f)
            return 0;

        float velocityTowardTarget = horizontalVelocity * Math.Sign(deltaX);
        if (!float.IsFinite(velocityTowardTarget) ||
            velocityTowardTarget <= MinimumTowardSpeedForBraking)
            return 0;

        float coastToLanding = EstimateHorizontalCoastBeforeLanding(
            deltaX, horizontalVelocity, verticalDelta, verticalVelocity);
        return float.IsFinite(coastToLanding) &&
               coastToLanding > Math.Abs(deltaX) + JumpLandingOvershootAllowancePixels
            ? -Math.Sign(deltaX)
            : 0;
    }

    private static float EstimateHorizontalCoastBeforeLanding(
        float deltaX,
        float horizontalVelocity,
        float verticalDelta,
        float verticalVelocity)
    {
        if (!float.IsFinite(deltaX) ||
            !float.IsFinite(horizontalVelocity) ||
            !float.IsFinite(verticalDelta) ||
            !float.IsFinite(verticalVelocity) ||
            verticalDelta <= 0f ||
            verticalVelocity <= 0f)
            return float.NaN;

        float gravity = EstimatedVerticalGravityPerTick;
        float discriminant = verticalVelocity * verticalVelocity +
                             2f * gravity * verticalDelta;
        if (!float.IsFinite(discriminant) || discriminant < 0f)
            return float.NaN;

        float landingTicks = (MathF.Sqrt(discriminant) - verticalVelocity) / gravity;
        if (!float.IsFinite(landingTicks) || landingTicks <= 0f)
            return float.NaN;

        float speedTowardTarget = Math.Max(0f, horizontalVelocity * Math.Sign(deltaX));
        if (speedTowardTarget <= 0f)
            return 0f;

        // Integrate the measured no-input drag only until either landing or rest.
        float coastTicks = Math.Min(landingTicks,
            speedTowardTarget / HorizontalNoInputDeceleration);
        float coastDistance = speedTowardTarget * coastTicks -
            0.5f * HorizontalNoInputDeceleration * coastTicks * coastTicks;
        return Math.Clamp(coastDistance, 0f, MaximumBrakingMarginPixels);
    }

    internal static bool IsJumpLandingPending(float verticalDelta, float verticalVelocity)
        => float.IsFinite(verticalDelta) &&
           float.IsFinite(verticalVelocity) &&
           verticalDelta > 0.5f &&
           verticalVelocity > 0.15f;

    internal static bool ShouldReplanAfterUnexpectedJumpLanding(
        bool jumpWaypoint,
        bool grounded,
        float currentFootY,
        float targetFootY,
        float minimumHeightDifference = 12f)
        => jumpWaypoint &&
           grounded &&
           float.IsFinite(currentFootY) &&
           float.IsFinite(targetFootY) &&
           float.IsFinite(minimumHeightDifference) &&
           targetFootY - currentFootY > Math.Max(0f, minimumHeightDifference);

    internal static bool ShouldRequestWaypointJump(
        bool jumpWaypoint,
        bool grounded,
        float deltaX,
        float deltaY)
        => jumpWaypoint &&
           (!grounded ||
            deltaY < -12f ||
            (deltaY <= 12f &&
             Math.Abs(deltaX) > WaypointHorizontalArrivalTolerance + 2f));

    internal static float GetClimbSteeringTargetCenterY(
        float waypointFootY,
        int playerHeight,
        float deltaX)
    {
        float clearance = Math.Abs(deltaX) > ClimbHorizontalArrivalTolerance
            ? ClimbExitVerticalClearancePixels
            : 0f;
        return waypointFootY - playerHeight * 0.5f - clearance;
    }

    internal static float GetWaypointBrakingStopDistance(
        float baseStopDistance,
        float deltaX,
        float horizontalVelocity,
        float arrivalTolerance = WaypointHorizontalArrivalTolerance)
    {
        float brakingDistance = GetBrakingStopDistance(
            baseStopDistance, deltaX, horizontalVelocity);
        float velocityTowardTarget = horizontalVelocity * Math.Sign(deltaX);

        // Preserve momentum-based braking while moving toward the waypoint. If
        // horizontal progress has stalled outside its arrival envelope, however,
        // the braking radius must shrink below that move kind's actual arrival
        // tolerance (Climb is deliberately tighter than ordinary waypoints).
        if (Math.Abs(deltaX) > arrivalTolerance &&
            velocityTowardTarget <= MinimumTowardSpeedForBraking)
        {
            float recoverableStopDistance = Math.Max(0f, arrivalTolerance - 1f);
            return Math.Min(brakingDistance, recoverableStopDistance);
        }

        return brakingDistance;
    }

    internal static bool ShouldInterruptWorkOrder(
        string orderKind,
        bool hostileNearby,
        bool emergencyHealing)
    {
        bool isInterruptibleWork = orderKind is "explore" or "gather" or "mine";
        return isInterruptibleWork && (hostileNearby || emergencyHealing);
    }

    internal static bool ShouldSelectHotbar(
        long previousOrderSeq,
        int previousSlot,
        long currentOrderSeq,
        int currentSlot)
        => previousOrderSeq != currentOrderSeq || previousSlot != currentSlot;
}

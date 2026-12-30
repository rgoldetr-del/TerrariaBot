using TerrariaBot.ClientRuntime;

namespace FakePlayer;

internal readonly record struct GenuineSteeringMemory(
    DateTime NextJumpUtc,
    DateTime JumpPulseUntilUtc,
    bool ClimbJumpHeld,
    bool ClimbJumpAirborne,
    DateTime ClimbJumpStartedUtc,
    float ClimbTargetY,
    float ClimbStartY);

internal readonly record struct GenuineSteeringPlan(
    AdapterInput Input,
    GenuineSteeringMemory Memory);

/// <summary>
/// Pure input policy: it consumes observed state and never simulates movement.
/// The Terraria client owns all physical consequences of the chosen inputs.
/// </summary>
internal static class GenuineClientSteering
{
    private static readonly TimeSpan ShortJumpPulse = TimeSpan.FromMilliseconds(110);
    private static readonly TimeSpan ShortJumpCooldown = TimeSpan.FromMilliseconds(650);
    private static readonly TimeSpan ClimbJumpRetryDelay = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan ClimbJumpSafetyTimeout = TimeSpan.FromMilliseconds(900);
    private const float MinimumRunUpLaunchSpeed = 2.5f;
    private const float RunUpLaunchTolerance = 18f;
    private const float RunUpOvershootTolerance = 6f;
    internal const int MaxRoutePlanFailures = 3;
    internal const int MaxStuckRouteReplans = 4;

    internal static bool ShouldTerminateRouteAfterPlanningFailure(int failures)
        => failures >= MaxRoutePlanFailures;

    internal static bool ShouldTerminateRouteAfterStuckReplan(int replanAttempts)
        => replanAttempts >= MaxStuckRouteReplans;

    internal static bool IsRunUpReady(
        float deltaToLaunch,
        float footDelta,
        float horizontalVelocity,
        int launchDirection,
        bool grounded)
    {
        if (!grounded || launchDirection == 0 ||
            !float.IsFinite(deltaToLaunch) ||
            !float.IsFinite(footDelta) ||
            !float.IsFinite(horizontalVelocity))
            return false;

        return Math.Abs(deltaToLaunch) <= RunUpLaunchTolerance &&
               deltaToLaunch * launchDirection >= -RunUpOvershootTolerance &&
               Math.Abs(footDelta) <= 8f &&
               horizontalVelocity * launchDirection >= MinimumRunUpLaunchSpeed;
    }

    internal static AdapterInput SteerForRunUp(
        float deltaToLaunch,
        int launchDirection,
        bool grounded)
    {
        if (!grounded || launchDirection == 0 || !float.IsFinite(deltaToLaunch))
            return default;

        // A small overshoot is accepted as a valid launch point. Beyond that,
        // reverse toward the take-off marker instead of running off the ledge.
        int direction = deltaToLaunch * launchDirection < -RunUpOvershootTolerance
            ? -launchDirection
            : launchDirection;
        return new AdapterInput(Left: direction < 0, Right: direction > 0);
    }

    internal static GenuineSteeringPlan Compute(
        float currentX,
        float currentY,
        float targetX,
        float targetY,
        float verticalVelocity,
        float horizontalStopDistance,
        bool grounded,
        bool obstacleAhead,
        DateTime now,
        GenuineSteeringMemory memory,
        bool jumpRequested = false)
    {
        float dx = targetX - currentX;
        float dy = targetY - currentY;
        int direction = Math.Abs(dx) <= horizontalStopDistance
            ? 0
            : dx > 0f ? 1 : -1;

        DateTime nextJump = memory.NextJumpUtc;
        DateTime pulseUntil = memory.JumpPulseUntilUtc;
        bool climbHeld = memory.ClimbJumpHeld;
        bool climbAirborne = memory.ClimbJumpAirborne;
        DateTime climbStarted = memory.ClimbJumpStartedUtc;
        float climbTargetY = memory.ClimbTargetY;
        float climbStartY = memory.ClimbStartY;
        bool releasedClimbThisTick = false;

        bool targetAboveAndNear = dy <= -16f &&
                                  Math.Abs(dx) <= horizontalStopDistance + 112f;
        // A high route step needs sustained Jump input. Terraria decides the actual
        // jump arc; this controller only holds the real key while the player ascends.
        // A graph-planned Jump edge is validated with the complete vanilla
        // held-jump profile. Keep the real Jump key held until the observed
        // target height or apex; a 110ms tap would execute a different arc.
        bool wantsSustainedClimb =
            jumpRequested ||
            (dy <= -32f && Math.Abs(dx) <= horizontalStopDistance + 112f);

        if (climbHeld)
        {
            if (!grounded)
                climbAirborne = true;

            bool hasVerticalTarget = climbTargetY < climbStartY - 16f;
            bool reachedTargetHeight = hasVerticalTarget && currentY <= climbTargetY + 12f;
            bool reachedApex = climbAirborne && verticalVelocity >= -0.15f;
            bool safetyTimeout = climbStarted != DateTime.MinValue &&
                                 now - climbStarted >= ClimbJumpSafetyTimeout;

            if (reachedTargetHeight || reachedApex || safetyTimeout)
            {
                climbHeld = false;
                climbAirborne = false;
                climbStarted = DateTime.MinValue;
                climbTargetY = 0f;
                climbStartY = 0f;
                releasedClimbThisTick = true;
            }
        }

        if (!climbHeld && !releasedClimbThisTick && grounded && now >= nextJump)
        {
            if (wantsSustainedClimb)
            {
                climbHeld = true;
                climbAirborne = false;
                climbStarted = now;
                climbTargetY = targetY;
                climbStartY = currentY;
                pulseUntil = DateTime.MinValue;
                // The next attempt is allowed only after the current jump has had
                // time to start. Re-jumps still require a fresh grounded observation.
                nextJump = now + ClimbJumpRetryDelay;
            }
            else if (jumpRequested || obstacleAhead || targetAboveAndNear)
            {
                // Small obstructions use a short press; do not bounce continuously.
                pulseUntil = now + ShortJumpPulse;
                nextJump = now + ShortJumpCooldown;
            }
        }

        var input = new AdapterInput(
            Left: direction < 0,
            Right: direction > 0,
            Jump: climbHeld || now < pulseUntil);
        var nextMemory = new GenuineSteeringMemory(
            nextJump, pulseUntil, climbHeld, climbAirborne, climbStarted,
            climbTargetY, climbStartY);
        return new GenuineSteeringPlan(input, nextMemory);
    }

    internal static float GetBrakingStopDistance(
        float baseStopDistance,
        float deltaX,
        float horizontalVelocity)
    {
        float velocityTowardTarget = horizontalVelocity * Math.Sign(deltaX);
        float brakingMargin = Math.Min(28f, Math.Max(0f, velocityTowardTarget) * 4f);
        return baseStopDistance + brakingMargin;
    }

    /// <summary>
    /// Removes redundant collinear A* cells. The controller then drives toward
    /// stable corners/landings instead of stopping and accelerating every tile.
    /// </summary>
    internal static List<Microsoft.Xna.Framework.Point> CompactRoute(
        Microsoft.Xna.Framework.Point start,
        IReadOnlyList<Microsoft.Xna.Framework.Point> path)
    {
        var compacted = new List<Microsoft.Xna.Framework.Point>();
        if (path == null || path.Count == 0)
            return compacted;

        (int X, int Y) previousDirection = Direction(
            path[0].X - start.X, path[0].Y - start.Y);

        for (int i = 1; i < path.Count; i++)
        {
            (int X, int Y) direction = Direction(
                path[i].X - path[i - 1].X,
                path[i].Y - path[i - 1].Y);

            if (direction != previousDirection)
            {
                Microsoft.Xna.Framework.Point corner = path[i - 1];
                if (compacted.Count == 0 || compacted[^1] != corner)
                    compacted.Add(corner);
            }
            previousDirection = direction;
        }

        Microsoft.Xna.Framework.Point last = path[path.Count - 1];
        if (compacted.Count == 0 || compacted[^1] != last)
            compacted.Add(last);

        return compacted;
    }

    private static (int X, int Y) Direction(int dx, int dy)
    {
        int divisor = GreatestCommonDivisor(Math.Abs(dx), Math.Abs(dy));
        return divisor == 0 ? (0, 0) : (dx / divisor, dy / divisor);
    }

    private static int GreatestCommonDivisor(int a, int b)
    {
        while (b != 0)
        {
            int remainder = a % b;
            a = b;
            b = remainder;
        }
        return Math.Max(1, a);
    }

    internal static bool ShouldSelectHotbar(
        long previousOrderSeq,
        int previousSlot,
        long currentOrderSeq,
        int currentSlot)
        => previousOrderSeq != currentOrderSeq || previousSlot != currentSlot;
}

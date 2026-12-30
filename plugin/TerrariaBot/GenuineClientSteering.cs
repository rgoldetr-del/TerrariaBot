using TerrariaBot.ClientRuntime;

namespace FakePlayer;

internal readonly record struct GenuineSteeringMemory(
    DateTime NextJumpUtc,
    bool ClimbJumpHeld,
    bool ClimbJumpAirborne,
    DateTime ClimbJumpStartedUtc,
    float ClimbTargetY,
    float ClimbStartY);

internal readonly record struct GenuineSteeringPlan(
    AdapterInput Input,
    GenuineSteeringMemory Memory);

/// <summary>
/// Converts an already validated surface waypoint into real input keys.
/// It never detects obstacles or invents jumps; only SurfaceNavigator may
/// request a Jump edge. Terraria remains the sole physics runtime.
/// </summary>
internal static class GenuineClientSteering
{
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
        // reverse toward the take-off marker instead of running farther off the edge.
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
        DateTime now,
        GenuineSteeringMemory memory,
        bool jumpRequested = false)
    {
        float dx = targetX - currentX;
        int direction = Math.Abs(dx) <= horizontalStopDistance
            ? 0
            : dx > 0f ? 1 : -1;

        DateTime nextJump = memory.NextJumpUtc;
        bool climbHeld = memory.ClimbJumpHeld;
        bool climbAirborne = memory.ClimbJumpAirborne;
        DateTime climbStarted = memory.ClimbJumpStartedUtc;
        float climbTargetY = memory.ClimbTargetY;
        float climbStartY = memory.ClimbStartY;
        bool releasedClimbThisTick = false;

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

        // A new jump is permitted only by an explicit graph edge and a real
        // grounded observation. There is no reactive obstacle-jump fallback.
        if (!climbHeld && !releasedClimbThisTick && grounded &&
            now >= nextJump && jumpRequested)
        {
            climbHeld = true;
            climbAirborne = false;
            climbStarted = now;
            climbTargetY = targetY;
            climbStartY = currentY;
            nextJump = now + ClimbJumpRetryDelay;
        }

        var input = new AdapterInput(
            Left: direction < 0,
            Right: direction > 0,
            Jump: climbHeld);
        var nextMemory = new GenuineSteeringMemory(
            nextJump, climbHeld, climbAirborne, climbStarted,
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

    internal static bool ShouldSelectHotbar(
        long previousOrderSeq,
        int previousSlot,
        long currentOrderSeq,
        int currentSlot)
        => previousOrderSeq != currentOrderSeq || previousSlot != currentSlot;
}

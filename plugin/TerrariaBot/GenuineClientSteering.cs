using TerrariaBot.ClientRuntime;

namespace FakePlayer;

internal readonly record struct GenuineSteeringMemory(
    DateTime NextJumpUtc,
    DateTime JumpPulseUntilUtc,
    bool ClimbJumpHeld,
    bool ClimbJumpAirborne,
    DateTime ClimbJumpStartedUtc);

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
        GenuineSteeringMemory memory)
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
        bool releasedClimbThisTick = false;

        bool targetAboveAndNear = dy <= -24f &&
                                  Math.Abs(dx) <= horizontalStopDistance + 112f;
        // A high route step needs sustained Jump input. Terraria decides the actual
        // jump arc; this controller only holds the real key while the player ascends.
        bool wantsSustainedClimb = dy <= -48f &&
                                   Math.Abs(dx) <= horizontalStopDistance + 112f;

        if (climbHeld)
        {
            if (!grounded)
                climbAirborne = true;

            bool reachedTargetHeight = currentY <= targetY + 12f;
            bool reachedApex = climbAirborne && verticalVelocity >= -0.15f;
            bool safetyTimeout = climbStarted != DateTime.MinValue &&
                                 now - climbStarted >= ClimbJumpSafetyTimeout;

            if (reachedTargetHeight || reachedApex || safetyTimeout)
            {
                climbHeld = false;
                climbAirborne = false;
                climbStarted = DateTime.MinValue;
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
                pulseUntil = DateTime.MinValue;
                // The next attempt is allowed only after the current jump has had
                // time to start. Re-jumps still require a fresh grounded observation.
                nextJump = now + ClimbJumpRetryDelay;
            }
            else if (obstacleAhead || targetAboveAndNear)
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
            nextJump, pulseUntil, climbHeld, climbAirborne, climbStarted);
        return new GenuineSteeringPlan(input, nextMemory);
    }

    internal static bool ShouldSelectHotbar(
        long previousOrderSeq,
        int previousSlot,
        long currentOrderSeq,
        int currentSlot)
        => previousOrderSeq != currentOrderSeq || previousSlot != currentSlot;
}

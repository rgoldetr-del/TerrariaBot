using TerrariaBot.ClientRuntime;

namespace FakePlayer;

internal readonly record struct GenuineSteeringMemory(
    DateTime NextJumpUtc,
    DateTime JumpPulseUntilUtc);

internal readonly record struct GenuineSteeringPlan(
    AdapterInput Input,
    GenuineSteeringMemory Memory);

/// <summary>
/// Pure input policy: it consumes observed state and never simulates movement.
/// The Terraria client owns all physical consequences of the chosen inputs.
/// </summary>
internal static class GenuineClientSteering
{
    internal static GenuineSteeringPlan Compute(
        float currentX,
        float currentY,
        float targetX,
        float targetY,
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
        DateTime jumpUntil = memory.JumpPulseUntilUtc;
        bool targetAboveAndNear = dy < -32f &&
                                  Math.Abs(dx) <= horizontalStopDistance + 96f;
        if (grounded && (obstacleAhead || targetAboveAndNear) && now >= nextJump)
        {
            jumpUntil = now.AddMilliseconds(110);
            nextJump = now.AddMilliseconds(650);
        }

        var input = new AdapterInput(
            Left: direction < 0,
            Right: direction > 0,
            Jump: now < jumpUntil);
        return new GenuineSteeringPlan(input, new GenuineSteeringMemory(nextJump, jumpUntil));
    }

    internal static bool ShouldSelectHotbar(
        long previousOrderSeq,
        int previousSlot,
        long currentOrderSeq,
        int currentSlot)
        => previousOrderSeq != currentOrderSeq || previousSlot != currentSlot;
}

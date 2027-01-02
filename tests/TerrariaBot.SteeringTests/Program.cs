using FakePlayer;
using TerrariaBot.ClientRuntime;

internal static class Program
{
    private static readonly DateTime Epoch = new(2026, 12, 29, 12, 0, 0, DateTimeKind.Utc);
    private static readonly GenuineSteeringMemory EmptyMemory =
        new(DateTime.MinValue, false, false, DateTime.MinValue);

    private static int Main()
    {
        var tests = new (string Name, Action Run)[]
        {
            ("walk direction and arrival stop", TestWalkDirectionAndStop),
            ("teleport and respawn route invalidation", TestPositionDiscontinuity),
            ("client-server pose desync pause hysteresis", TestServerClientPoseDesync),
            ("development slider autonomous decision rate", TestDevelopmentDecisionInterval),
            ("horizontal acceleration-braking-stop order", TestHorizontalAccelerationBrakingStop),
            ("horizontal momentum reversal order", TestHorizontalMomentumReversal),
            ("horizontal sequence rejects airborne and jump contamination", TestHorizontalSequenceSafety),
            ("jump requires a planned edge and releases at apex", TestJumpLifecycle),
            ("jump trajectory height, apex release and landing validation", TestJumpMotionValidation),
            ("fall takeoff, drop-through pulse and grounded landing validation", TestFallMotionValidation),
            ("consecutive platform drops preserve the landing cooldown", TestDropThroughCooldown),
            ("jump may launch from verified rope contact", TestRopeJumpEligibility),
            ("jump safety timeout", TestJumpSafetyTimeout),
            ("run-up launch window", TestRunUpLaunchWindow),
            ("supported run-up speed and cap", TestRunUpSpeedSaturation),
            ("run-up start waits for grounded supported stance", TestRunUpStartWaypoint),
            ("takeoff waypoint waits for grounded stance", TestTakeoffWaypoint),
            ("jump reach includes acceleration after run-up", TestJumpReachEnvelope),
            ("solid-edge diagonal landing sweep preserves ten-tile but not eleven-tile jumps", TestSolidEdgeLandingSweep),
            ("surface graph retains genuine one-pixel edge support stances", TestSurfaceSupportOverlap),
            ("run-up overshoot correction", TestRunUpOvershootCorrection),
            ("velocity-aware braking", TestVelocityAwareBraking),
            ("stalled waypoint recovery", TestStalledWaypointRecovery),
            ("jump landing braking is bounded by measured horizontal coast", TestJumpLandingBraking),
            ("jump landing preserves horizontal approach", TestJumpLandingApproach),
            ("unexpected higher landing triggers route replan", TestUnexpectedJumpLandingReplan),
            ("jump landing transitions to horizontal walk-in", TestJumpWaypointWalkIn),
            ("grounded upward Walk waypoints approach the step", TestWalkStepUpApproach),
            ("rope exit clears the platform lip", TestClimbExitClearance),
            ("rope contact approach envelope", TestRopeContactApproach),
            ("route terminal waypoint arrival envelope", TestRouteTerminalRange),
            ("waypoint distance progress detection", TestWaypointDistanceProgress),
            ("fall waypoint walks off solid support", TestFallWalkOffEdge),
            ("lower Walk waypoint clears support before braking", TestLowerWalkWaypointClearsSupport),
            ("jump waypoint recovers from intermediate landing", TestJumpLandingOnIntermediateSurface),
            ("adapter input-block semantics", TestInputBlockSemantics),
            ("bounded route recovery budgets", TestRecoveryBudgets),
            ("tactical recovery detects physical causes without false positives", TestRecoveryCauseDetection),
            ("unexpected jump landing requires a real flight and landing", TestUnexpectedJumpLandingDetection),
            ("recovery escalates on repeated routes and bounded attempts", TestRecoveryEscalation),
            ("persistent navigation learning and frontier novelty", TestNavigationLearning),
            ("failed route edges trigger bounded, directional detours", TestNavigationTransitionLearning),
            ("work-order interruption policy", TestWorkInterruptionPolicy),
            ("hotbar selection policy", TestHotbarSelectionPolicy)
        };

        int failures = 0;
        foreach ((string name, Action run) in tests)
        {
            try
            {
                run();
                Console.WriteLine($"PASS steering: {name}");
            }
            catch (Exception ex)
            {
                failures++;
                Console.Error.WriteLine($"FAIL steering: {name}: {ex.Message}");
            }
        }

        if (failures != 0)
        {
            Console.Error.WriteLine($"Steering unit tests failed: {failures}/{tests.Length}.");
            return 1;
        }

        Console.WriteLine($"TerrariaBot steering unit tests passed ({tests.Length} cases; no world or physics simulation).");
        return 0;
    }

    private static void TestPositionDiscontinuity()
    {
        Require(!GenuineClientSteering.IsPositionDiscontinuity(
            100f, 100f, 124f, 112f, 0.1d),
            "ordinary short movement must not invalidate a live route");
        Require(!GenuineClientSteering.IsPositionDiscontinuity(
            100f, 100f, 280f, 220f, 0.5d),
            "a long fall/knockback movement inside the generous vanilla envelope must not be mistaken for a teleport");
        Require(GenuineClientSteering.IsPositionDiscontinuity(
            100f, 100f, 900f, 600f, 0.1d),
            "a large external teleport must discard stale waypoints");
        Require(!GenuineClientSteering.IsPositionDiscontinuity(
            100f, 100f, 108f, 100f, 1.5d),
            "a brief telemetry outage with a physically plausible small displacement must preserve the active route");
        Require(GenuineClientSteering.IsPositionDiscontinuity(
            100f, 100f, 3100f, 2100f, 1.5d),
            "a large teleport must still invalidate the route even after a delayed telemetry sample");
        Require(GenuineClientSteering.IsPositionDiscontinuity(
            100f, 100f, 108f, 100f, 5.1d),
            "a very long telemetry gap must still force a fresh plan after reconnect");
        Require(GenuineClientSteering.IsPositionDiscontinuity(
            float.NaN, 100f, 108f, 100f, 0.1d),
            "invalid pose telemetry must never preserve a stale route");
    }

    private static void TestDevelopmentDecisionInterval()
    {
        Require(GenuineClientSteering.GetDevelopmentDecisionIntervalTicks(100, 30) == 30,
            "100% must retain the normal 30-tick autonomous decision interval");
        Require(GenuineClientSteering.GetDevelopmentDecisionIntervalTicks(50, 30) == 60,
            "50% must halve the frequency of new autonomous decisions");
        Require(GenuineClientSteering.GetDevelopmentDecisionIntervalTicks(20, 30) == 150,
            "20% must select a new autonomous goal roughly once every 2.5 seconds");
        Require(GenuineClientSteering.GetDevelopmentDecisionIntervalTicks(1, 30) == 3000,
            "1% must throttle new autonomous goals to a long interval");
        Require(GenuineClientSteering.GetDevelopmentDecisionIntervalTicks(0, 30) == int.MaxValue,
            "0% must never schedule an autonomous decision");
        Require(GenuineClientSteering.GetDevelopmentDecisionIntervalTicks(100, 0) == 1,
            "invalid base intervals must be normalized to at least one tick at full activity");
    }

    private static void TestServerClientPoseDesync()
    {
        float normal = GenuineClientSteering.GetServerClientPoseDistance(
            100f, 100f, 124f, 112f);
        Require(Math.Abs(normal - MathF.Sqrt(720f)) < 0.01f,
            "pose distance must be measured in pixels");

        Require(!GenuineClientSteering.IsServerClientPoseDesynchronized(
                127f, alreadyPaused: false),
            "small ordinary server replication lag must not pause movement");
        Require(GenuineClientSteering.IsServerClientPoseDesynchronized(
                128f, alreadyPaused: false),
            "large client/server divergence must enter the pause state");
        Require(GenuineClientSteering.IsServerClientPoseDesynchronized(
                49f, alreadyPaused: true),
            "a paused client must remain paused until the stricter resume threshold is reached");
        Require(!GenuineClientSteering.IsServerClientPoseDesynchronized(
                48f, alreadyPaused: true),
            "the pause may clear only inside the resume threshold");
        Require(GenuineClientSteering.IsServerClientPoseDesynchronized(
                float.NaN, alreadyPaused: false),
            "invalid server/client pose values must fail safe");
    }

    private static void TestWalkDirectionAndStop()
    {
        GenuineSteeringPlan right = GenuineClientSteering.Compute(
            100, 300, 0f, 20, grounded: true, Epoch, EmptyMemory);
        Require(right.Input.Right && !right.Input.Left && !right.Input.Jump,
            "a Walk waypoint to the right must request only Right");

        GenuineSteeringPlan left = GenuineClientSteering.Compute(
            300, 100, 0f, 20, grounded: true, Epoch, EmptyMemory);
        Require(left.Input.Left && !left.Input.Right && !left.Input.Jump,
            "a Walk waypoint to the left must request only Left");

        GenuineSteeringPlan atTarget = GenuineClientSteering.Compute(
            100, 110, 0f, 20, grounded: true, Epoch, EmptyMemory);
        Require(!atTarget.Input.Left && !atTarget.Input.Right && !atTarget.Input.Jump,
            "the controller must release horizontal input inside its stop distance");

        GenuineSteeringPlan noReactiveJump = GenuineClientSteering.Compute(
            100, 300, 0f, 20, grounded: true, Epoch, EmptyMemory, jumpRequested: false);
        Require(!noReactiveJump.Input.Jump,
            "the steering layer must not invent a jump when the planner did not request one");
    }

    private static void TestHorizontalAccelerationBrakingStop()
    {
        HorizontalMotionSample[] samples =
        [
            new(100f, 300f, 0f, 0f, false, true, false, true),
            new(102f, 300f, 1.6f, 0f, false, true, false, true),
            new(106f, 300f, 2.4f, 0f, false, false, false, true),
            new(109f, 300f, 1.7f, 0f, false, false, false, true),
            new(112f, 300f, 0.4f, 0f, false, false, false, true)
        ];
        string valid = GenuineClientSteering.ValidateHorizontalMotionSequence(
            samples, 1, true, true, false, true, true, true);
        Require(valid.StartsWith("PASS", StringComparison.Ordinal),
            $"accelerate -> neutral-brake -> stop must pass: {valid}");

        HorizontalMotionSample[] wrongOrder =
        [
            new(100f, 300f, 0f, 0f, false, false, false, true),
            new(101f, 300f, 1.8f, 0f, false, false, false, true),
            new(102f, 300f, 2.0f, 0f, false, true, false, true),
            new(104f, 300f, 0.2f, 0f, false, false, false, true)
        ];
        string invalid = GenuineClientSteering.ValidateHorizontalMotionSequence(
            wrongOrder, 1, true, true, false, true, true, true);
        Require(invalid.StartsWith("FAIL", StringComparison.Ordinal),
            "the validator must reject neutral coasting before deliberate acceleration");

        HorizontalMotionSample[] singleNeutralTick =
        [
            new(100f, 300f, 0f, 0f, false, true, false, true),
            new(102f, 300f, 1.6f, 0f, false, true, false, true),
            new(106f, 300f, 2.4f, 0f, false, false, false, true),
            new(109f, 300f, 1.7f, 0f, false, true, false, true),
            new(112f, 300f, 0.4f, 0f, false, false, false, true)
        ];
        string transient = GenuineClientSteering.ValidateHorizontalMotionSequence(
            singleNeutralTick, 1, true, true, false, true, true, true);
        Require(transient.StartsWith("FAIL", StringComparison.Ordinal),
            "one isolated neutral tick must not count as a completed braking phase");
    }

    private static void TestHorizontalMomentumReversal()
    {
        HorizontalMotionSample[] samples =
        [
            new(100f, 500f, -3.5f, 0f, false, false, false, true),
            new(97f, 500f, -2.7f, 0f, false, true, false, true),
            new(95f, 500f, -1.0f, 0f, false, true, false, true),
            new(95f, 500f, 0.2f, 0f, false, true, false, true),
            new(97f, 500f, 1.8f, 0f, false, true, false, true),
            new(100f, 500f, 1.5f, 0f, false, false, false, true),
            new(103f, 500f, 1.1f, 0f, false, false, false, true),
            new(110f, 500f, 0.3f, 0f, false, false, false, true)
        ];
        string valid = GenuineClientSteering.ValidateHorizontalMotionSequence(
            samples, 1, false, true, true, true, true, true);
        Require(valid.StartsWith("PASS", StringComparison.Ordinal),
            $"counter-steer -> reverse -> coast-brake -> stop must pass: {valid}");

        HorizontalMotionSample[] noReversal =
        [
            new(100f, 500f, -3.5f, 0f, false, false, false, true),
            new(97f, 500f, -2.0f, 0f, false, true, false, true),
            new(95f, 500f, -1.2f, 0f, false, false, false, true),
            new(94f, 500f, -0.3f, 0f, false, false, false, true)
        ];
        string missing = GenuineClientSteering.ValidateHorizontalMotionSequence(
            noReversal, 1, false, false, true, true, true, true);
        Require(missing.StartsWith("FAIL", StringComparison.Ordinal),
            "slowing down without actually reversing direction must fail");
    }

    private static void TestHorizontalSequenceSafety()
    {
        HorizontalMotionSample[] samples =
        [
            new(100f, 300f, 0f, 0f, false, true, true, true),
            new(103f, 300f, 2f, 0f, false, false, false, false)
        ];
        string jump = GenuineClientSteering.ValidateHorizontalMotionSequence(
            samples, 1, true, false, false, true, true, false);
        Require(jump.Contains("unexpected Jump", StringComparison.Ordinal),
            "a flat-walk contract must reject an unplanned Jump input");

        samples[0] = samples[0] with { Jump = false };
        string airborne = GenuineClientSteering.ValidateHorizontalMotionSequence(
            samples, 1, true, false, false, true, true, false);
        Require(airborne.Contains("lost ground support", StringComparison.Ordinal),
            "flat walking must reject unexpected loss of ground support");
    }

    private static void TestJumpLifecycle()
    {
        GenuineSteeringPlan arm = GenuineClientSteering.Compute(
            100, 150, 0f, 0f, grounded: true, Epoch, EmptyMemory, jumpRequested: true);
        Require(!arm.Input.Jump && !arm.Memory.JumpHeld && arm.Memory.JumpArmed,
            "a fresh Jump waypoint must emit one released input update to arm Terraria's vanilla jump latch");

        GenuineSteeringPlan start = GenuineClientSteering.Compute(
            100, 150, 0f, 0f, grounded: true,
            Epoch.AddMilliseconds(16), arm.Memory, jumpRequested: true);
        Require(start.Input.Jump && start.Memory.JumpHeld && !start.Memory.JumpArmed,
            "an explicitly planned jump must press Jump on the frame after the release edge");

        GenuineSteeringPlan ascent = GenuineClientSteering.Compute(
            120, 240, -4f, 0f, grounded: false,
            Epoch.AddMilliseconds(100), start.Memory, jumpRequested: true);
        Require(ascent.Input.Jump && ascent.Memory.JumpHeld && ascent.Memory.JumpAirborne,
            "Jump must remain held while observed vertical velocity is upward");

        GenuineSteeringPlan aboveDestinationBeforeApex = GenuineClientSteering.Compute(
            130, 240, -1.5f, 0f, grounded: false,
            Epoch.AddMilliseconds(200), ascent.Memory, jumpRequested: true);
        Require(aboveDestinationBeforeApex.Input.Jump && aboveDestinationBeforeApex.Memory.JumpHeld,
            "crossing the destination height before the observed apex must not release Jump");

        GenuineSteeringPlan apex = GenuineClientSteering.Compute(
            140, 240, 0.2f, 0f, grounded: false,
            Epoch.AddMilliseconds(300), aboveDestinationBeforeApex.Memory, jumpRequested: true);
        Require(!apex.Input.Jump && !apex.Memory.JumpHeld,
            "Jump must release when the observed vertical velocity reaches the apex");

        GenuineSteeringPlan airborne = GenuineClientSteering.Compute(
            150, 240, 1.5f, 0f, grounded: false,
            Epoch.AddMilliseconds(450), apex.Memory, jumpRequested: true);
        Require(!airborne.Input.Jump,
            "a new jump must not begin while the player remains airborne");

        GenuineSteeringPlan landed = GenuineClientSteering.Compute(
            160, 240, 0f, 0f, grounded: true,
            Epoch.AddMilliseconds(700), airborne.Memory, jumpRequested: true);
        Require(landed.Input.Jump && landed.Memory.JumpHeld,
            "a new planned jump may begin after grounded input and the retry delay");
    }

    private static void TestJumpMotionValidation()
    {
        JumpMotionSample[] fullHeight =
        [
            new(1, 800f, 795f, -4.6f, true, true, false),
            new(2, 795f, 786f, -4.0f, true, false, false),
            new(3, 786f, 772f, -3.4f, true, false, false),
            new(4, 772f, 751f, -2.8f, true, false, false),
            new(5, 751f, 726f, -1.8f, true, false, false),
            new(6, 726f, 703f, -0.3f, true, false, false),
            new(7, 703f, 702f, 0.2f, true, false, false),
            new(8, 702f, 704f, 0.6f, false, false, false),
            new(9, 704f, 711f, 1.1f, false, false, false),
            new(10, 711f, 800f, 0f, false, false, true)
        ];
        JumpMotionResult valid = GenuineClientSteering.ValidateJumpMotionSequence(fullHeight, 1, 95f, 110f, true, true);
        Require(valid.Passed && valid.JumpCount == 1 && valid.MinimumPeakRisePixels >= 98f &&
                valid.FirstTakeoffTick == 1 && valid.FirstApexTick == 7 &&
                valid.FirstLandingTick == 10 && valid.FirstReleaseTick == 8,
            "a full-height jump must report measured height, takeoff, apex and landing: " + valid.Diagnostic);

        JumpMotionSample[] earlyRelease = fullHeight.ToArray();
        earlyRelease[3] = earlyRelease[3] with { JumpPressed = false };
        JumpMotionResult releasedEarly = GenuineClientSteering.ValidateJumpMotionSequence(earlyRelease, 1, 95f, 110f, true, true);
        Require(!releasedEarly.Passed && releasedEarly.Diagnostic.Contains("still ascending", StringComparison.Ordinal),
            "releasing Jump while upward velocity remains must fail");

        JumpMotionSample[] shortJump = fullHeight.ToArray();
        shortJump[4] = shortJump[4] with { FootYAfter = 755f };
        shortJump[5] = shortJump[5] with { FootYAfter = 760f };
        shortJump[6] = shortJump[6] with { FootYAfter = 762f };
        shortJump[7] = shortJump[7] with { FootYAfter = 770f };
        shortJump[8] = shortJump[8] with { FootYAfter = 785f };
        JumpMotionResult tooLow = GenuineClientSteering.ValidateJumpMotionSequence(shortJump, 1, 95f, 110f, true, true);
        Require(!tooLow.Passed && tooLow.Diagnostic.Contains("below required", StringComparison.Ordinal),
            "a 49px jump must fail a 95px minimum-height contract");

        JumpMotionSample[] excessiveJump = fullHeight.ToArray();
        excessiveJump[6] = excessiveJump[6] with { FootYAfter = 675f };
        excessiveJump[7] = excessiveJump[7] with { FootYAfter = 680f };
        excessiveJump[8] = excessiveJump[8] with { FootYAfter = 720f };
        JumpMotionResult tooHigh = GenuineClientSteering.ValidateJumpMotionSequence(excessiveJump, 1, 95f, 110f, true, true);
        Require(!tooHigh.Passed && tooHigh.Diagnostic.Contains("exceeds allowed", StringComparison.Ordinal),
            "a 125px jump must fail a 110px maximum-height contract");

        JumpMotionSample[] landedBeforeRelease = fullHeight.ToArray();
        landedBeforeRelease[7] = landedBeforeRelease[7] with { JumpPressed = true };
        landedBeforeRelease[8] = landedBeforeRelease[8] with { JumpPressed = true };
        landedBeforeRelease[^1] = landedBeforeRelease[^1] with { JumpPressed = true };
        JumpMotionSample[] delayedRelease = landedBeforeRelease.Append(
            new JumpMotionSample(11, 800f, 800f, 0f, false, true, true)).ToArray();
        JumpMotionResult releaseAfterLanding = GenuineClientSteering.ValidateJumpMotionSequence(
            delayedRelease, 1, 95f, 110f, true, true);
        Require(releaseAfterLanding.Passed && releaseAfterLanding.FirstLandingTick == 10 &&
                releaseAfterLanding.FirstReleaseTick == 11,
            "Jump release one frame after a collision landing immediately following the apex must pass");

        JumpMotionSample[] heldAfterLanding = landedBeforeRelease.Append(
            new JumpMotionSample(11, 800f, 800f, 0f, true, true, true)).Append(
            new JumpMotionSample(12, 800f, 800f, 0f, true, true, true)).ToArray();
        JumpMotionResult missingRelease = GenuineClientSteering.ValidateJumpMotionSequence(
            heldAfterLanding, 1, 95f, 110f, true, true);
        Require(!missingRelease.Passed &&
                missingRelease.Diagnostic.Contains("did not release Jump", StringComparison.Ordinal),
            "continuing to hold Jump after landing must still fail the bounded release check");

        JumpMotionResult noLanding = GenuineClientSteering.ValidateJumpMotionSequence(fullHeight[..^1], 1, 95f, 110f, true, true);
        Require(!noLanding.Passed && noLanding.Diagnostic.Contains("did not produce a grounded landing", StringComparison.Ordinal),
            "an apex without a grounded landing must fail");

        JumpMotionSample[] repeatedJump = fullHeight.ToArray();
        repeatedJump[8] = repeatedJump[8] with { JumpPressed = true };
        JumpMotionResult repeated = GenuineClientSteering.ValidateJumpMotionSequence(repeatedJump, 1, 95f, 110f, true, true);
        Require(!repeated.Passed && repeated.Diagnostic.Contains("pressed Jump again before landing", StringComparison.Ordinal),
            "Jump must not be pressed again before landing");

        JumpMotionSample[] noTakeoff = fullHeight.ToArray();
        noTakeoff[0] = noTakeoff[0] with { GroundedAfter = true };
        JumpMotionResult missedTakeoff = GenuineClientSteering.ValidateJumpMotionSequence(noTakeoff, 1, 95f, 110f, true, true);
        Require(!missedTakeoff.Passed && missedTakeoff.Diagnostic.Contains("no grounded-to-airborne", StringComparison.Ordinal),
            "a Jump key without a real takeoff transition must fail");
    }

    private static void TestDropThroughCooldown()
    {
        Require(GenuineClientSteering.DropThroughPulseDurationTicks == 2,
            "a drop-through pulse must remain a short two-tick input");
        Require(GenuineClientSteering.DropThroughCooldownTicks == 54 &&
                GenuineClientSteering.DropThroughRetryDelay == TimeSpan.FromMilliseconds(900),
            "the test runner's 54 ticks and live controller's 900 ms must represent the same retry delay");

        AdapterInput pressed = GenuineClientSteering.ApplyDropThroughPulse(default, pressed:true);
        AdapterInput released = GenuineClientSteering.ApplyDropThroughPulse(default, pressed:false);
        Require(pressed.Down && !pressed.Jump && !released.Down && !released.Jump,
            "a platform drop must emit Down-only and must never synthesize Jump");

        const int firstPulseTick = 1;
        const int firstLandingTick = 19;
        int nextPulseTick = firstPulseTick + GenuineClientSteering.DropThroughCooldownTicks;
        Require(nextPulseTick == 55 && nextPulseTick > firstLandingTick,
            "the next pulse must not be sent immediately after the first platform landing");
    }

    private static void TestFallMotionValidation()
    {
        FallMotionSample[] ledgeFall =
        [
            new(1, 100f, 100.5f, 0.4f, false, false, true, false),
            new(2, 100f, 103f, 2f, false, false, false, false),
            new(3, 103f, 109f, 3f, false, false, false, false),
            new(4, 109f, 109f, 0f, false, false, false, true)
        ];
        FallMotionResult fall = GenuineClientSteering.ValidateFallMotionSequence(
            ledgeFall, 1, 0, requireLanding: true);
        Require(fall.Passed && fall.FallCount == 1 &&
                fall.FirstFallTakeoffTick == 1 && fall.FirstFallLandingTick == 4,
            "a ledge exit must be observed as a real fall followed by a grounded landing: " + fall.Diagnostic);

        FallMotionSample[] platformDrop =
        [
            new(1, 100f, 103f, 2f, true, false, true, false),
            new(2, 103f, 109f, 3f, false, false, false, false),
            new(3, 109f, 119f, 5f, false, false, false, false),
            new(4, 119f, 119f, 0f, false, false, false, true)
        ];
        FallMotionResult drop = GenuineClientSteering.ValidateFallMotionSequence(
            platformDrop, 1, 1, requireLanding: true, maximumDropPulseTicks: 2);
        Require(drop.Passed && drop.FallCount == 1 && drop.DropThroughCount == 1 &&
                drop.FirstDropThroughTick == 1 && drop.FirstDropLandingTick == 4 &&
                drop.MaximumDropPulseTicks == 1,
            "a platform drop must use a real Down-only takeoff, a bounded pulse and a grounded landing: " + drop.Diagnostic);

        FallMotionResult missingLanding = GenuineClientSteering.ValidateFallMotionSequence(
            platformDrop[..^1], 1, 1, requireLanding: true);
        Require(!missingLanding.Passed &&
                missingLanding.Diagnostic.Contains("did not produce a grounded landing", StringComparison.Ordinal),
            "a drop-through that never lands must fail");

        FallMotionSample[] noDropInput = platformDrop.ToArray();
        noDropInput[0] = noDropInput[0] with { DownPressed = false, JumpPressed = false };
        FallMotionResult missingPulse = GenuineClientSteering.ValidateFallMotionSequence(
            noDropInput, 1, 1, requireLanding: true);
        Require(!missingPulse.Passed &&
                missingPulse.Diagnostic.Contains("fewer than required 1", StringComparison.Ordinal),
            "falling without a Down-only input must not count as a platform drop-through");

        FallMotionSample[] upwardDownOnly =
        [
            new(1, 100f, 95f, -4f, true, false, true, false),
            new(2, 95f, 90f, -3f, false, false, false, false),
            new(3, 90f, 90f, 0f, false, false, false, true)
        ];
        FallMotionResult falseDrop = GenuineClientSteering.ValidateFallMotionSequence(
            upwardDownOnly, 1, 1, requireLanding: true);
        Require(!falseDrop.Passed &&
                falseDrop.Diagnostic.Contains("fewer than required 1", StringComparison.Ordinal),
            "an upward Down-only motion must not be misclassified as a platform drop");

        FallMotionSample[] downJumpChord = platformDrop.ToArray();
        downJumpChord[0] = downJumpChord[0] with { JumpPressed = true };
        FallMotionResult invalidChord = GenuineClientSteering.ValidateFallMotionSequence(
            downJumpChord, 1, 1, requireLanding: true);
        Require(!invalidChord.Passed &&
                invalidChord.Diagnostic.Contains("must use Down without Jump", StringComparison.Ordinal),
            "Down+Jump must be rejected as a platform-drop input because it can trigger a normal jump");

        FallMotionSample[] heldPulse = platformDrop.ToArray();
        heldPulse[1] = heldPulse[1] with { DownPressed = true };
        heldPulse[2] = heldPulse[2] with { DownPressed = true };
        FallMotionResult longPulse = GenuineClientSteering.ValidateFallMotionSequence(
            heldPulse, 1, 1, requireLanding: true, maximumDropPulseTicks: 2);
        Require(!longPulse.Passed &&
                longPulse.Diagnostic.Contains("maximum is 2", StringComparison.Ordinal),
            "a held Down-only sequence longer than two consecutive test ticks must fail");

        FallMotionSample[] repeatedDrops =
        [
            new(1, 100f, 103f, 2f, true, false, true, false),
            new(2, 103f, 109f, 3f, false, false, false, false),
            new(3, 109f, 109f, 0f, false, false, false, true),
            new(4, 109f, 112f, 2f, true, false, true, false),
            new(5, 112f, 118f, 3f, false, false, false, false),
            new(6, 118f, 118f, 0f, false, false, false, true)
        ];
        FallMotionResult repeated = GenuineClientSteering.ValidateFallMotionSequence(
            repeatedDrops, 2, 2, requireLanding: true);
        Require(repeated.Passed && repeated.FallCount == 2 &&
                repeated.DropThroughCount == 2 &&
                repeated.FirstFallLandingTick == 3 &&
                repeated.FirstDropLandingTick == 3,
            "two separated platform drops must count as two takeoff-and-landing cycles: " + repeated.Diagnostic);
    }

    private static void TestRopeJumpEligibility()
    {
        GenuineSteeringPlan unsupportedAirborne = GenuineClientSteering.Compute(
            100f, 140f, -1f, 0f, grounded: false,
            Epoch, EmptyMemory, jumpRequested: true);
        Require(!unsupportedAirborne.Input.Jump,
            "an ordinary airborne player must not start a second jump");

        GenuineSteeringPlan ropeArm = GenuineClientSteering.Compute(
            100f, 140f, 0f, 0f, grounded: false,
            Epoch, EmptyMemory, jumpRequested: false, jumpEligible: true);
        GenuineSteeringPlan ropeLaunch = GenuineClientSteering.Compute(
            100f, 140f, 0f, 0f, grounded: false,
            Epoch.AddMilliseconds(16), ropeArm.Memory, jumpRequested: true, jumpEligible: true);
        Require(ropeLaunch.Input.Right && ropeLaunch.Input.Jump &&
                ropeLaunch.Memory.JumpHeld,
            "a validated rope contact may initiate a planned jump without ground support");
    }

    private static void TestJumpSafetyTimeout()
    {
        GenuineSteeringPlan arm = GenuineClientSteering.Compute(
            100, 150, 0f, 0f, grounded: true, Epoch, EmptyMemory, jumpRequested: true);
        GenuineSteeringPlan start = GenuineClientSteering.Compute(
            100, 150, 0f, 0f, grounded: true,
            Epoch.AddMilliseconds(16), arm.Memory, jumpRequested: true);
        GenuineSteeringPlan timeout = GenuineClientSteering.Compute(
            100, 150, 0f, 0f, grounded: true,
            Epoch.AddMilliseconds(1016), start.Memory, jumpRequested: true);

        Require(!timeout.Input.Jump && !timeout.Memory.JumpHeld,
            "Jump must be released after the safety timeout if no airborne transition is observed");
    }

    private static void TestRunUpLaunchWindow()
    {
        Require(!GenuineClientSteering.IsRunUpReady(4f, 0f, 1.99f, 1, grounded: true),
            "a supported run-up below the planned 2.0 px/tick minimum must not launch");
        Require(GenuineClientSteering.IsRunUpReady(4f, 0f, 2.0f, 1, grounded: true),
            "a supported short run-up may launch once it reaches the planner-validated minimum speed");
        Require(GenuineClientSteering.IsRunUpReady(4f, 0f, 1.6f, 1, grounded: true, minimumLaunchSpeed: 1.5f),
            "a route with a shorter supported runway may use its explicitly planned launch speed");
        Require(GenuineClientSteering.IsRunUpReady(-12f, 0f, 2.0f, 1, grounded: true),
            "a small overshoot after the take-off marker is safe once planned speed is reached");
        Require(!GenuineClientSteering.IsRunUpReady(-20f, 0f, 2.0f, 1, grounded: true),
            "a run-up must not launch after exceeding the bounded overshoot window");
        Require(GenuineClientSteering.IsRunUpReady(4f, 0f, 3.0f, 1, grounded: true),
            "a full-speed rightward run-up may launch at the marker");
        Require(GenuineClientSteering.IsRunUpReady(-4f, 0f, -2.8f, -1, grounded: true),
            "a leftward run-up must use signed horizontal velocity and the same near-cap threshold");
        Require(!GenuineClientSteering.IsRunUpReady(8f, 0f, 3.0f, 1, grounded: true),
            "a fast player must not launch 8px before the take-off marker");
        Require(!GenuineClientSteering.IsRunUpReady(4f, 0f, -2.8f, 1, grounded: true),
            "velocity in the opposite direction must not satisfy a run-up");
        Require(!GenuineClientSteering.IsRunUpReady(8f, 0f, 2.6f, 1, grounded: false),
            "an airborne player must not satisfy the grounded launch gate");
    }

    private static void TestJumpReachEnvelope()
    {
        float fromRest = GenuineClientSteering.CalculateRunDistance(
            0f, 49f, 0.08f, 3f);
        float afterRunUp = GenuineClientSteering.CalculateRunDistance(
            2.5f, 49f, 0.08f, 3f);

        Require(fromRest < 134f,
            "a same-height jump from rest must not be credited with run-up reach");
        Require(afterRunUp > 134f,
            "a 2.5 px/tick run-up launch must include continued air acceleration toward 3 px/tick");

        float shortRunwayDirectReach = GenuineClientSteering.CalculateRunDistance(
            0f, 49f, 0.08f, 3f);
        Require(shortRunwayDirectReach >= 76f && shortRunwayDirectReach < 96f,
            "when the run-up corridor is unavailable, a direct jump must receive only its from-rest air-control reach");

        float launchOffset = GenuineClientSteering.CalculateRunUpLaunchOffset(
            48f, 0f, 0.08f, 3f, 2.0f, 18f);
        Require(launchOffset >= 29f && launchOffset <= 31f,
            "a 48px preferred runway may use a shorter launch offset when 2.0 px/tick is physically reached");

        float fullSpeedLaunchOffset = GenuineClientSteering.CalculateRunUpLaunchOffset(
            48f, 0f, 0.08f, 3f, 2.5f, 18f);
        Require(fullSpeedLaunchOffset >= 42f && fullSpeedLaunchOffset <= 43f,
            "a 2.5 px/tick launch still requires the full acceleration distance");
    }

    private static void TestSurfaceSupportOverlap()
    {
        Require(GenuineClientSteering.HasRequiredSurfaceSupportOverlap(1f, 1f),
            "a genuine one-pixel hitbox overlap must remain a valid edge stance");
        Require(GenuineClientSteering.HasRequiredSurfaceSupportOverlap(5f, 1f),
            "wider support overlap must remain valid");
        Require(!GenuineClientSteering.HasRequiredSurfaceSupportOverlap(0.99f, 1f),
            "sub-pixel overlap below the explicit collision allowance must be rejected");
        Require(!GenuineClientSteering.HasRequiredSurfaceSupportOverlap(0f, 1f),
            "zero-area contact is not physical support");
        Require(!GenuineClientSteering.HasRequiredSurfaceSupportOverlap(float.NaN, 1f) &&
                !GenuineClientSteering.HasRequiredSurfaceSupportOverlap(float.PositiveInfinity, 1f),
            "invalid overlap measurements must fail closed");
    }

    private static void TestSolidEdgeLandingSweep()
    {
        float allowance = GenuineClientSteering.GetSolidEdgeLandingSweepAllowance(
            maximumHorizontalSpeed: 3f, solidSupport: true);
        Require(Math.Abs(allowance - 12f) < 0.001f,
            "solid-tile diagonal contact must be bounded to four frames at the 3px/tick run cap");

        Require(GenuineClientSteering.CanReachJumpLanding(
                availableHorizontalDistance: 150.4f,
                requiredHorizontalDistance: 161f,
                diagonalLandingAllowance: allowance),
            "a ten-tile solid-floor gap must remain eligible for Terraria's diagonal edge catch");

        Require(!GenuineClientSteering.CanReachJumpLanding(
                availableHorizontalDistance: 150.4f,
                requiredHorizontalDistance: 165f,
                diagonalLandingAllowance: allowance),
            "the eleven-tile negative-control gap must remain outside the diagonal contact envelope");

        float platformAllowance = GenuineClientSteering.GetSolidEdgeLandingSweepAllowance(
            maximumHorizontalSpeed: 3f, solidSupport: false);
        Require(platformAllowance == 0f &&
                !GenuineClientSteering.CanReachJumpLanding(150.4f, 161f, platformAllowance),
            "one-way platforms must not receive the solid-tile diagonal landing allowance");

        Require(GenuineClientSteering.GetSolidEdgeLandingSweepAllowance(
                maximumHorizontalSpeed: float.NaN, solidSupport: true) == 0f &&
                !GenuineClientSteering.CanReachJumpLanding(
                    float.NaN, 161f, allowance),
            "invalid physics values must fail closed");
    }

    private static void TestRunUpSpeedSaturation()
    {
        float oneTile = GenuineClientSteering.CalculateRunSpeedAfterDistance(0f, 0.08f, 3f, 16f);
        float twoTiles = GenuineClientSteering.CalculateRunSpeedAfterDistance(0f, 0.08f, 3f, 32f);
        float longRun = GenuineClientSteering.CalculateRunSpeedAfterDistance(0f, 0.08f, 3f, 1600f);
        float longerRun = GenuineClientSteering.CalculateRunSpeedAfterDistance(0f, 0.08f, 3f, 3200f);
        Require(oneTile < 2f, "one tile cannot be credited with the 2px/tick launch threshold");
        Require(twoTiles >= 2f && twoTiles < 3f, "two tiles must credit only the speed actually reached");
        Require(longRun == 3f && longerRun == 3f, "additional runway after the vanilla cap must not add speed");
    }

    private static void TestRunUpStartWaypoint()
    {
        Require(GenuineClientSteering.IsRunUpStartReady(4f, 0f, grounded: true),
            "a grounded player may begin the run-up inside the start marker");
        Require(!GenuineClientSteering.IsRunUpStartReady(12f, 0f, grounded: true),
            "the run-up must begin at its supported start marker");
        Require(!GenuineClientSteering.IsRunUpStartReady(0f, 0f, grounded: false),
            "the run-up cannot begin while airborne");
        Require(!GenuineClientSteering.IsRunUpStartReady(0f, 9f, grounded: true),
            "the run-up start marker must match the support height");
    }

    private static void TestTakeoffWaypoint()
    {
        Require(GenuineClientSteering.IsTakeoffReady(5f, 0f, grounded: true),
            "grounded player inside the takeoff marker may launch");
        Require(!GenuineClientSteering.IsTakeoffReady(20f, 0f, grounded: true),
            "player must approach the takeoff marker before launch");
        Require(!GenuineClientSteering.IsTakeoffReady(0f, 0f, grounded: false),
            "ordinary airborne player cannot consume a takeoff marker");
        Require(GenuineClientSteering.IsTakeoffReady(0f, 0f, grounded: false, onRope: true),
            "a player aligned with a validated rope-exit takeoff marker may proceed while attached to the rope");
        Require(!GenuineClientSteering.IsTakeoffReady(0f, 9f, grounded: true),
            "takeoff marker must match actual support height");
    }

    private static void TestRunUpOvershootCorrection()
    {
        Require(GenuineClientSteering.SteerForRunUp(20f, 1, grounded: true).Right,
            "rightward run-up must accelerate toward its launch marker");
        Require(GenuineClientSteering.SteerForRunUp(-20f, -1, grounded: true).Left,
            "leftward run-up must accelerate toward its launch marker");
        Require(GenuineClientSteering.SteerForRunUp(-12f, 1, grounded: true).Right,
            "a small take-off overshoot must keep forward acceleration instead of reversing");
        Require(GenuineClientSteering.SteerForRunUp(-20f, 1, grounded: true).Left,
            "a large take-off overshoot must reverse toward the supported launch window");
        Require(!GenuineClientSteering.SteerForRunUp(20f, 1, grounded: false).Right,
            "run-up steering must wait for a grounded player");
    }

    private static void TestVelocityAwareBraking()
    {
        float movingToward = GenuineClientSteering.GetBrakingStopDistance(20f, 30f, 4f);
        Require(movingToward == 48f,
            "the stopping envelope must use the capped vanilla no-input coast distance without adding arrival tolerance");
        float normalRunSpeed = GenuineClientSteering.GetBrakingStopDistance(16f, 60f, 3f);
        Require(normalRunSpeed == 45f,
            "normal run speed must brake one passive coast distance before a landing");
        float lowSpeed = GenuineClientSteering.GetBrakingStopDistance(16f, 60f, 0.5f);
        Require(lowSpeed == 16f,
            "at low speed, the normal waypoint arrival distance must remain the minimum stop envelope");

        float movingAway = GenuineClientSteering.GetBrakingStopDistance(20f, 30f, -4f);
        Require(movingAway == 20f,
            "velocity away from the target must not enlarge the braking margin");

        float longSegment = GenuineClientSteering.GetBrakingStopDistance(20f, 80f, 4f);
        Require(longSegment < 80f,
            "braking must not stop the player too early on a long segment");
    }

    private static void TestStalledWaypointRecovery()
    {
        float stopDistance = GenuineClientSteering.GetWaypointBrakingStopDistance(18f, 16.8f, 0f);
        Require(stopDistance < 16.8f &&
                stopDistance == GenuineClientSteering.WaypointHorizontalArrivalTolerance - 1f,
            "a stopped player outside the arrival envelope must remain able to approach the waypoint");

        GenuineSteeringPlan recovery = GenuineClientSteering.Compute(
            100f, 116.8f, 0f, stopDistance, grounded: true, Epoch, EmptyMemory);
        Require(recovery.Input.Right,
            "the controller must continue toward an unconsumed waypoint after progress stalls");

        float lowSpeed = GenuineClientSteering.GetWaypointBrakingStopDistance(18f, 16.8f, 0.4f);
        Require(lowSpeed < 16.8f,
            "a nearly stationary player must also escape the waypoint dead zone");

        float moving = GenuineClientSteering.GetWaypointBrakingStopDistance(18f, 30f, 4f);
        Require(moving == GenuineClientSteering.GetBrakingStopDistance(18f, 30f, 4f) &&
                moving > 30f,
            "momentum-based braking must remain active while moving toward the waypoint");
    }

    private static void TestJumpLandingBraking()
    {
        float deepLanding = GenuineClientSteering.GetWaypointSteeringStopDistance(
            baseStopDistance: 2f,
            deltaX: 70f,
            horizontalVelocity: 3f,
            arrivalTolerance: 14f,
            verticalDelta: 100f,
            verticalVelocity: 2f);
        float shallowLanding = GenuineClientSteering.GetWaypointSteeringStopDistance(
            baseStopDistance: 2f,
            deltaX: 70f,
            horizontalVelocity: 3f,
            arrivalTolerance: 14f,
            verticalDelta: 16f,
            verticalVelocity: 2f);
        Require(deepLanding < 45f && shallowLanding < deepLanding,
            $"descending jump braking must use the remaining landing window, not a fixed full coast radius: deep={deepLanding:0.0}px shallow={shallowLanding:0.0}px");

        float oppositeVelocity = GenuineClientSteering.GetWaypointSteeringStopDistance(
            baseStopDistance: 2f,
            deltaX: 70f,
            horizontalVelocity: -3f,
            arrivalTolerance: 14f,
            verticalDelta: 100f,
            verticalVelocity: 2f);
        Require(Math.Abs(oppositeVelocity - 2f) < 0.01f,
            "motion away from the landing target must not create a forward braking radius");

        float ascending = GenuineClientSteering.GetWaypointSteeringStopDistance(
            baseStopDistance: 2f,
            deltaX: 40f,
            horizontalVelocity: 3f,
            arrivalTolerance: 14f,
            verticalDelta: 100f,
            verticalVelocity: -2f);
        Require(ascending == 45f,
            "ascending movement must retain the measured full coast envelope until descent begins");
    }

    private static void TestJumpLandingApproach()
    {
        Require(GenuineClientSteering.IsJumpLandingPending(64f, 0.2f) &&
                !GenuineClientSteering.IsJumpLandingPending(64f, -0.2f) &&
                GenuineClientSteering.IsJumpLandingPending(8f, 4f) &&
                !GenuineClientSteering.IsJumpLandingPending(0f, 4f),
            "landing contact is pending only while descending above the target surface");

        float contactApproach = GenuineClientSteering.GetWaypointSteeringStopDistance(
            GenuineClientSteering.JumpHorizontalStopDistance, 20f, 3f,
            GenuineClientSteering.WaypointHorizontalArrivalTolerance, 20f, 4f);
        float distantApproach = GenuineClientSteering.GetWaypointSteeringStopDistance(
            GenuineClientSteering.JumpHorizontalStopDistance, 60f, 3f,
            GenuineClientSteering.WaypointHorizontalArrivalTolerance, 20f, 4f);
        Require(contactApproach > 0f && contactApproach < 20f &&
                Math.Abs(distantApproach - contactApproach) < 0.01f,
            "the controller must predict horizontal coast only until the actual landing-height crossing");

        GenuineSteeringPlan approachArm = GenuineClientSteering.Compute(
            100f, 120f, 0f, contactApproach, grounded: false,
            Epoch, EmptyMemory, jumpRequested: false);
        GenuineSteeringPlan approach = GenuineClientSteering.Compute(
            100f, 120f, 0f, contactApproach, grounded: false,
            Epoch.AddMilliseconds(16), approachArm.Memory, jumpRequested: false);
        Require(approach.Input.Right,
            "when projected passive coast lands short, the player must keep horizontal input");

        // Regression points from the failed genuine-engine M080 trace. At tick 89
        // the old controller released Right; at tick 104 it was still short of the
        // one-pixel edge-overlap landing pose and had almost no horizontal speed.
        float m080Tick89Stop = GenuineClientSteering.GetWaypointSteeringStopDistance(
            2f, 42.86f, 2.98f, 14f, 88.34f, 2.59f);
        GenuineSteeringPlan m080Tick89 = GenuineClientSteering.Compute(
            0f, 42.86f, 2.59f, m080Tick89Stop, grounded: false,
            Epoch, EmptyMemory, jumpRequested: false);
        float m080Tick104Stop = GenuineClientSteering.GetWaypointSteeringStopDistance(
            2f, 10.16f, 1.48f, 14f, 1.49f, 8.59f);
        GenuineSteeringPlan m080Tick104 = GenuineClientSteering.Compute(
            0f, 10.16f, 8.59f, m080Tick104Stop, grounded: false,
            Epoch, EmptyMemory, jumpRequested: false);
        Require(m080Tick89.Input.Right && m080Tick104.Input.Right,
            "the M080 trace must retain horizontal input from early descent through the final landing window");

        float ascendingBrake = GenuineClientSteering.GetWaypointBrakingStopDistance(
            GenuineClientSteering.JumpHorizontalStopDistance, 40f, 3f,
            GenuineClientSteering.WaypointHorizontalArrivalTolerance);
        GenuineSteeringPlan brakeBeforeApex = GenuineClientSteering.Compute(
            100f, 140f, -2f, ascendingBrake, grounded: false,
            Epoch, EmptyMemory, jumpRequested: false);
        Require(ascendingBrake == 45f && !brakeBeforeApex.Input.Right,
            "horizontal braking must still begin during ascent when passive coast already reaches the landing point");

        float notYetBraking = GenuineClientSteering.GetWaypointBrakingStopDistance(
            GenuineClientSteering.JumpHorizontalStopDistance, 60f, 3f,
            GenuineClientSteering.WaypointHorizontalArrivalTolerance);
        GenuineSteeringPlan keepApproaching = GenuineClientSteering.Compute(
            100f, 160f, -2f, notYetBraking, grounded: false,
            Epoch, EmptyMemory, jumpRequested: false);
        Require(notYetBraking == 45f && keepApproaching.Input.Right,
            "the player must keep horizontal input while farther away than the actual coast distance");

        int counterSteer = GenuineClientSteering.GetJumpLandingCounterSteerDirection(
            deltaX: 20f, horizontalVelocity: 3f,
            verticalDelta: 100f, verticalVelocity: 0.2f);
        GenuineSteeringPlan overshootBrake = GenuineClientSteering.Compute(
            100f, 120f, 0.2f, 2f, grounded: false,
            Epoch, EmptyMemory, jumpRequested: false,
            horizontalDirectionOverride: counterSteer);
        Require(counterSteer == -1 && overshootBrake.Input.Left && !overshootBrake.Input.Right,
            "when passive coast would overshoot the landing edge, the controller must counter-steer");

        float nearContactStop = GenuineClientSteering.GetWaypointSteeringStopDistance(
            GenuineClientSteering.JumpHorizontalStopDistance, 14f, 0f,
            GenuineClientSteering.WaypointHorizontalArrivalTolerance,
            verticalDelta: 8f, verticalVelocity: 4f);
        Require(nearContactStop == GenuineClientSteering.JumpHorizontalStopDistance,
            "inside the final landing window, the controller must not restore the broad walk-in braking radius");
    }

    private static void TestJumpWaypointWalkIn()
    {
        Require(!GenuineClientSteering.ShouldRequestWaypointJump(
                jumpWaypoint: true, grounded: true, deltaX: -15.5f, deltaY: 0f),
            "a grounded player just outside the landing tolerance must walk into alignment instead of repeating the jump");
        Require(GenuineClientSteering.ShouldRequestWaypointJump(
                jumpWaypoint: true, grounded: true, deltaX: 48f, deltaY: 0f),
            "a same-height jump with a real horizontal gap must remain enabled");
        Require(GenuineClientSteering.ShouldRequestWaypointJump(
                jumpWaypoint: true, grounded: true, deltaX: 0f, deltaY: -48f),
            "a jump to a higher landing surface must remain enabled");
        Require(!GenuineClientSteering.ShouldRequestWaypointJump(
                jumpWaypoint: true, grounded: true, deltaX: 6f, deltaY: 48f),
            "after landing on a higher intermediate surface, the controller must walk off toward a lower waypoint instead of jumping in place");
        Require(!GenuineClientSteering.ShouldRequestWaypointJump(
                jumpWaypoint: false, grounded: true, deltaX: 48f, deltaY: 0f),
            "non-jump waypoints must never request Jump");
    }

    private static void TestWalkStepUpApproach()
    {
        float upward = GenuineClientSteering.GetWalkWaypointStopDistance(
            defaultStopDistance: 16f, grounded: true, targetFootDelta: -16f);
        float level = GenuineClientSteering.GetWalkWaypointStopDistance(
            defaultStopDistance: 16f, grounded: true, targetFootDelta: 0f);
        float airborne = GenuineClientSteering.GetWalkWaypointStopDistance(
            defaultStopDistance: 16f, grounded: false, targetFootDelta: -16f);

        Require(upward == GenuineClientSteering.StepUpHorizontalStopDistance,
            "a grounded player must keep approaching an upward Walk waypoint until Terraria can step onto it");
        Require(level == 16f && airborne == 16f,
            "ordinary level walking and airborne movement must retain the normal stop band");
    }

    private static void TestClimbExitClearance()
    {
        float exitTarget = GenuineClientSteering.GetClimbSteeringTargetCenterY(
            waypointFootY: 3632f, playerHeight: 42, deltaX: 22f);
        float alignedTarget = GenuineClientSteering.GetClimbSteeringTargetCenterY(
            waypointFootY: 3632f, playerHeight: 42, deltaX: 3f);

        Require(exitTarget == 3607f,
            "a horizontal rope exit must lift the player's feet 4px above the platform lip");
        Require(alignedTarget == 3611f,
            "once horizontally aligned, rope steering must return to the platform's actual landing height");
    }

    private static void TestRopeContactApproach()
    {
        Require(GenuineClientSteering.ClimbHorizontalArrivalTolerance == 4f &&
                GenuineClientSteering.ClimbHorizontalArrivalTolerance <
                GenuineClientSteering.WaypointHorizontalArrivalTolerance,
            "a climb waypoint must require the player to get close enough to overlap the rope tile");

        Require(GenuineClientSteering.ClimbHorizontalStopDistance == 2f,
            "climb steering must continue approaching inside the generic 10-18px braking band");

        float stopDistance = GenuineClientSteering.GetWaypointBrakingStopDistance(
            GenuineClientSteering.ClimbHorizontalStopDistance, 13.1f, 0f);
        GenuineSteeringPlan contact = GenuineClientSteering.Compute(
            100f, 113.1f, 0f, stopDistance, grounded: true, Epoch, EmptyMemory);
        Require(contact.Input.Right,
            "the controller must move the final few pixels needed to make rope contact");

        float narrowStopDistance = GenuineClientSteering.GetWaypointBrakingStopDistance(
            GenuineClientSteering.ClimbHorizontalStopDistance,
            5.2f,
            0f,
            GenuineClientSteering.ClimbHorizontalArrivalTolerance);
        GenuineSteeringPlan narrowRecovery = GenuineClientSteering.Compute(
            100f, 105.2f, 0f, narrowStopDistance, grounded: true, Epoch, EmptyMemory);
        Require(narrowStopDistance < GenuineClientSteering.ClimbHorizontalArrivalTolerance &&
                narrowStopDistance < 5.2f && narrowRecovery.Input.Right,
            "a stopped player just outside the 4px climb envelope must keep approaching the rope");
    }

    private static void TestRouteTerminalRange()
    {
        Require(GenuineClientSteering.GetRouteTerminalRange(28f, 14f) == 14f,
            "a terminal graph node must reserve the full horizontal waypoint arrival tolerance");
        Require(GenuineClientSteering.GetRouteTerminalRange(40f, 12f) == 28f,
            "a terminal graph node must reserve the largest vertical waypoint arrival tolerance");
        Require(GenuineClientSteering.GetRouteTerminalRange(8f, 14f) == 0f,
            "the terminal range must not become negative when the requested range is narrow");
    }

    private static void TestWaypointDistanceProgress()
    {
        Require(GenuineClientSteering.IsMeaningfulWaypointProgress(100f, 91f),
            "approaching the active waypoint by at least 8px must count as progress");
        Require(!GenuineClientSteering.IsMeaningfulWaypointProgress(100f, 95f),
            "small position oscillations must not continually reset the route watchdog");
        Require(!GenuineClientSteering.IsMeaningfulWaypointProgress(100f, 100f),
            "repeating the same jump arc must not count as new waypoint progress");
        Require(GenuineClientSteering.IsMeaningfulWaypointProgress(float.PositiveInfinity, 100f),
            "the first finite waypoint distance must initialize progress tracking");
    }

    private static void TestUnexpectedJumpLandingReplan()
    {
        Require(GenuineClientSteering.ShouldReplanAfterUnexpectedJumpLanding(
                jumpWaypoint: true, grounded: true,
                currentFootY: 3744f, targetFootY: 3792f),
            "landing 48px above a lower Jump waypoint must trigger an immediate replan");

        Require(!GenuineClientSteering.ShouldReplanAfterUnexpectedJumpLanding(
                jumpWaypoint: true, grounded: false,
                currentFootY: 3744f, targetFootY: 3792f),
            "an airborne player must continue the current jump rather than replan");

        Require(!GenuineClientSteering.ShouldReplanAfterUnexpectedJumpLanding(
                jumpWaypoint: false, grounded: true,
                currentFootY: 3744f, targetFootY: 3792f),
            "a non-Jump waypoint must not use unexpected-jump-landing recovery");

        Require(!GenuineClientSteering.ShouldReplanAfterUnexpectedJumpLanding(
                jumpWaypoint: true, grounded: true,
                currentFootY: 3792f, targetFootY: 3744f),
            "a grounded player below an upper landing target must not replan as an unexpected high landing");
    }

    private static void TestJumpLandingOnIntermediateSurface()
    {
        Require(GenuineClientSteering.ShouldWalkOffEdgeForFall(
                grounded: true,
                currentCenterY: 3723f,
                targetCenterY: 3771f,
                horizontalDelta: 6f),
            "a grounded player on an unexpectedly higher surface must move off support toward the lower jump waypoint");
        Require(GenuineClientSteering.ShouldWalkOffEdgeForFall(
                grounded: true,
                currentCenterY: 3723f,
                targetCenterY: 3771f,
                horizontalDelta: 3.2f),
            "a player only a few pixels from a lower jump waypoint must still clear the elevated support");

        bool mustWalkOff = GenuineClientSteering.ShouldWalkOffEdgeForFall(
            grounded: true,
            currentCenterY: 3723f,
            targetCenterY: 3771f,
            horizontalDelta: 3.2f);
        GenuineSteeringPlan shortWalkOff = GenuineClientSteering.Compute(
            100f, 103.2f, 0f, mustWalkOff ? 0f : 16f,
            grounded: true, Epoch, EmptyMemory, jumpRequested: false);
        Require(shortWalkOff.Input.Right,
            "the final few pixels of support clearance must not be lost to the normal waypoint braking band");

        Require(!GenuineClientSteering.ShouldWalkOffEdgeForFall(
                grounded: false,
                currentCenterY: 3723f,
                targetCenterY: 3771f,
                horizontalDelta: 6f),
            "edge departure must stop applying once the player is airborne");
    }

    private static void TestLowerWalkWaypointClearsSupport()
    {
        bool stepDown = GenuineClientSteering.ShouldWalkOffSupportForLowerWalkWaypoint(
            walkWaypoint: true,
            grounded: true,
            currentCenterY: 100f,
            targetCenterY: 116f,
            horizontalDelta: 13.5f);
        Require(stepDown,
            "a grounded player 16px above a lower Walk waypoint must clear support even inside the normal 16px stop band");

        GenuineSteeringPlan continueOffEdge = GenuineClientSteering.Compute(
            100f, 113.5f, 0f,
            stepDown ? 0f : 16f,
            grounded: true, Epoch, EmptyMemory);
        Require(continueOffEdge.Input.Right,
            "the lower-step override must keep horizontal input active until the player leaves the ledge");

        Require(!GenuineClientSteering.ShouldWalkOffSupportForLowerWalkWaypoint(
            walkWaypoint: true, grounded: false,
            currentCenterY: 100f, targetCenterY: 116f, horizontalDelta: 13.5f),
            "an airborne player must not use grounded step-down steering");

        Require(!GenuineClientSteering.ShouldWalkOffSupportForLowerWalkWaypoint(
            walkWaypoint: false, grounded: true,
            currentCenterY: 100f, targetCenterY: 116f, horizontalDelta: 13.5f),
            "Jump and Fall waypoints must keep their dedicated steering rules");

        Require(!GenuineClientSteering.ShouldWalkOffSupportForLowerWalkWaypoint(
            walkWaypoint: true, grounded: true,
            currentCenterY: 100f, targetCenterY: 108f, horizontalDelta: 13.5f),
            "an 8px contour change must not be treated as a full ledge step");

        Require(!GenuineClientSteering.ShouldWalkOffSupportForLowerWalkWaypoint(
            walkWaypoint: true, grounded: true,
            currentCenterY: 100f, targetCenterY: 116f, horizontalDelta: 2f),
            "a near-vertical lower waypoint must not force horizontal movement");
    }

    private static void TestFallWalkOffEdge()
    {
        Require(GenuineClientSteering.ShouldWalkOffEdgeForFall(
                grounded: true, currentCenterY: 100f, targetCenterY: 132f, horizontalDelta: 6f),
            "a grounded player must keep moving horizontally when the Fall landing is lower");
        Require(!GenuineClientSteering.ShouldWalkOffEdgeForFall(
                grounded: false, currentCenterY: 100f, targetCenterY: 132f, horizontalDelta: 6f),
            "an airborne player must switch from ledge run-off to landing steering");
        Require(!GenuineClientSteering.ShouldWalkOffEdgeForFall(
                grounded: true, currentCenterY: 100f, targetCenterY: 108f, horizontalDelta: 6f),
            "near-level waypoints must not force the player off a ledge");
        Require(!GenuineClientSteering.ShouldWalkOffEdgeForFall(
                grounded: true, currentCenterY: 100f, targetCenterY: 132f, horizontalDelta: 2f),
            "a vertical landing directly beneath the player must not invent horizontal movement");
    }

    private static void TestInputBlockSemantics()
    {
        Require(GenuineClientSteering.IsAdapterInputBlocked("blocked") &&
                GenuineClientSteering.IsAdapterInputBlocked("BLOCKED"),
            "full adapter input blocks must be recognized case-insensitively");
        Require(!GenuineClientSteering.IsAdapterInputBlocked("active") &&
                !GenuineClientSteering.IsAdapterInputBlocked("active_use_blocked"),
            "an item-use-only block must not pause movement navigation");
    }

    private static void TestRecoveryBudgets()
    {
        Require(!GenuineClientSteering.ShouldTerminateRouteAfterPlanningFailure(2) &&
                GenuineClientSteering.ShouldTerminateRouteAfterPlanningFailure(3),
            "route planning failures must stop after the configured bounded budget");
        Require(!GenuineClientSteering.ShouldTerminateRouteAfterStuckReplan(3) &&
                GenuineClientSteering.ShouldTerminateRouteAfterStuckReplan(4),
            "stuck physical routes must stop after the configured bounded recovery budget");
    }

    private static void TestRecoveryCauseDetection()
    {
        GenuineRecoveryObservation baseline = new(
            MovementExpected: true,
            AdapterBlocked: false,
            PreviouslyGrounded: true,
            Grounded: false,
            ExpectedSupportLoss: false,
            JumpWaypoint: false,
            JumpHeld: false,
            JumpAirborne: false,
            JumpStartedUtc: DateTime.MinValue,
            LastProgressUtc: Epoch,
            Now: Epoch.AddMilliseconds(100),
            UnexpectedJumpLanding: false);

        Require(GenuineClientSteering.DetectRecoveryCause(baseline) ==
                GenuineRecoveryCause.UnexpectedSupportLoss,
            "an unexpected grounded-to-airborne transition must request immediate recovery");

        Require(GenuineClientSteering.DetectRecoveryCause(baseline with
            { ExpectedSupportLoss = true }) == GenuineRecoveryCause.None,
            "planned jump after actual take-off, fall, drop-through or lower-step support loss must not trigger emergency recovery");

        GenuineRecoveryObservation missedJumpTakeoff = baseline with
        {
            JumpWaypoint = true,
            JumpHeld = true,
            JumpStartedUtc = Epoch,
            Now = Epoch.AddMilliseconds(100)
        };
        Require(GenuineClientSteering.DetectRecoveryCause(missedJumpTakeoff) ==
                GenuineRecoveryCause.UnexpectedSupportLoss,
            "a Jump waypoint that walks off support without upward take-off must recover as unexpected support loss, not a completed jump");
        Require(GenuineClientSteering.DetectRecoveryCause(missedJumpTakeoff with
            { ExpectedSupportLoss = true, JumpAirborne = true }) == GenuineRecoveryCause.None,
            "support loss after confirmed upward jump take-off is expected");

        Require(GenuineClientSteering.DetectRecoveryCause(baseline with
            { PreviouslyGrounded = false }) == GenuineRecoveryCause.None,
            "an already-airborne starting sample must not be misclassified as lost support");

        Require(GenuineClientSteering.DetectRecoveryCause(baseline with
            { AdapterBlocked = true }) == GenuineRecoveryCause.None,
            "a full adapter input gate must pause recovery detection");

        Require(GenuineClientSteering.DetectRecoveryCause(baseline with
            { MovementExpected = false }) == GenuineRecoveryCause.None,
            "idle orders and completed routes must not start recovery");

        GenuineRecoveryObservation failedJump = baseline with
        {
            PreviouslyGrounded = true,
            Grounded = true,
            JumpWaypoint = true,
            JumpHeld = true,
            JumpStartedUtc = Epoch,
            LastProgressUtc = Epoch,
            Now = Epoch.AddMilliseconds(449)
        };
        Require(GenuineClientSteering.DetectRecoveryCause(failedJump) == GenuineRecoveryCause.None,
            "a jump must not be declared failed before the takeoff grace window expires");

        Require(GenuineClientSteering.DetectRecoveryCause(failedJump with
            { Now = Epoch.AddMilliseconds(450) }) == GenuineRecoveryCause.FailedJumpTakeoff,
            "a held planned jump that never leaves the ground must trigger a bounded recovery");

        Require(GenuineClientSteering.DetectRecoveryCause(failedJump with
            { JumpAirborne = true, Now = Epoch.AddMilliseconds(900) }) == GenuineRecoveryCause.None,
            "a jump that has physically taken off must not be mistaken for a failed takeoff");

        Require(GenuineClientSteering.DetectRecoveryCause(failedJump with
            { JumpHeld = false, Now = Epoch.AddSeconds(2) }) == GenuineRecoveryCause.None,
            "a released jump key must not trigger failed-takeoff recovery");

        GenuineRecoveryObservation stalled = baseline with
        {
            PreviouslyGrounded = false,
            Grounded = false,
            ExpectedSupportLoss = true,
            LastProgressUtc = Epoch,
            Now = Epoch.AddMilliseconds(2599)
        };
        Require(GenuineClientSteering.DetectRecoveryCause(stalled) == GenuineRecoveryCause.None,
            "the stuck watchdog must not fire before its complete timeout");

        Require(GenuineClientSteering.DetectRecoveryCause(stalled with
            { Now = Epoch.AddMilliseconds(2600) }) == GenuineRecoveryCause.StalledWaypoint,
            "a route with no meaningful progress must be recovered at the configured deadline");

        Require(GenuineClientSteering.DetectRecoveryCause(stalled with
            { AdapterBlocked = true, Now = Epoch.AddSeconds(10) }) == GenuineRecoveryCause.None,
            "blocked input time must never count as physical stuck time");

        Require(GenuineClientSteering.DetectRecoveryCause(stalled with
            { LastProgressUtc = Epoch.AddSeconds(1), Now = Epoch }) == GenuineRecoveryCause.None,
            "invalid future progress timestamps must not trigger a recovery loop");
    }

    private static void TestUnexpectedJumpLandingDetection()
    {
        Require(GenuineClientSteering.IsUnexpectedJumpLanding(
                jumpWaypoint: true, jumpWasAirborne: true, grounded: true,
                currentCenterX: 180f, currentFootY: 320f,
                targetCenterX: 200f, targetFootY: 320f),
            "a real jump that lands outside the horizontal landing envelope must replan");

        Require(GenuineClientSteering.IsUnexpectedJumpLanding(
                jumpWaypoint: true, jumpWasAirborne: true, grounded: true,
                currentCenterX: 200f, currentFootY: 344f,
                targetCenterX: 200f, targetFootY: 320f),
            "a real jump that lands on the wrong vertical surface must replan");

        Require(!GenuineClientSteering.IsUnexpectedJumpLanding(
                jumpWaypoint: true, jumpWasAirborne: true, grounded: true,
                currentCenterX: 208f, currentFootY: 328f,
                targetCenterX: 200f, targetFootY: 320f),
            "a landing inside both waypoint tolerances must be accepted");

        Require(!GenuineClientSteering.IsUnexpectedJumpLanding(
                jumpWaypoint: true, jumpWasAirborne: false, grounded: true,
                currentCenterX: 260f, currentFootY: 380f,
                targetCenterX: 200f, targetFootY: 320f),
            "a player that never left the ground must not report an unexpected landing");

        Require(!GenuineClientSteering.IsUnexpectedJumpLanding(
                jumpWaypoint: false, jumpWasAirborne: true, grounded: true,
                currentCenterX: 260f, currentFootY: 380f,
                targetCenterX: 200f, targetFootY: 320f),
            "a landing after a planned walk/fall must not be classified as a failed jump");

        Require(!GenuineClientSteering.IsUnexpectedJumpLanding(
                jumpWaypoint: true, jumpWasAirborne: true, grounded: false,
                currentCenterX: 260f, currentFootY: 380f,
                targetCenterX: 200f, targetFootY: 320f),
            "an airborne player must continue the jump/fall and must not be replanned as landed");

        Require(!GenuineClientSteering.IsUnexpectedJumpLanding(
                jumpWaypoint: true, jumpWasAirborne: true, grounded: true,
                currentCenterX: float.NaN, currentFootY: 380f,
                targetCenterX: 200f, targetFootY: 320f),
            "invalid position telemetry must not create an unexpected-landing event");
    }

    private static void TestRecoveryEscalation()
    {
        Require(!GenuineClientSteering.ShouldEscalateRecovery(0, repeatedFailedRoute: false) &&
                !GenuineClientSteering.ShouldEscalateRecovery(3, repeatedFailedRoute: false),
            "new route failures must be allowed within the bounded recovery budget");

        Require(GenuineClientSteering.ShouldEscalateRecovery(4, repeatedFailedRoute: false),
            "the controller must escalate after the configured maximum recovery attempts");

        Require(GenuineClientSteering.ShouldEscalateRecovery(1, repeatedFailedRoute: true),
            "re-entering an already failed route signature must escalate immediately to prevent A-B-A loops");
    }

    private static void TestNavigationLearning()
    {
        DateTime now = new(2026, 12, 31, 12, 0, 0, DateTimeKind.Utc);
        var store = new NavigationLearningStore(rootPath: null);
        const string world = "world-a|4200x1200";

        float initial = store.GetSnapshot("bot-a", world)
            .GetLandingCostAdjustment(160f, 320f, "Fall", now);
        Require(initial == 0f, "unknown landing surfaces must not alter route costs");

        store.RecordLandingOutcome("bot-a", world, 160f, 320f, "Fall", success: false, utcNow: now);
        float failed = store.GetSnapshot("bot-a", world)
            .GetLandingCostAdjustment(160f, 320f, "Fall", now);
        Require(failed == 8f, "a recently failed landing must receive a bounded positive penalty");

        float decayed = store.GetSnapshot("bot-a", world)
            .GetLandingCostAdjustment(160f, 320f, "Fall", now.AddHours(2));
        Require(decayed == 0f, "old failures must decay instead of permanently blacklisting a surface");

        store.RecordLandingOutcome("bot-a", world, 160f, 320f, "Fall", success: true, utcNow: now);
        float recovered = store.GetSnapshot("bot-a", world)
            .GetLandingCostAdjustment(160f, 320f, "Fall", now);
        Require(recovered < 0f, "successful use must earn a small route-cost preference and clear one failure");
        Require(store.TryGetLastSafeSpot("bot-a", world, out NavigationSafeSpot safeSpot) &&
                Math.Abs(safeSpot.CenterX - 160f) < 0.01f &&
                Math.Abs(safeSpot.FootY - 320f) < 0.01f,
            "a grounded successful landing must become the remembered safe recovery surface");

        store.RecordLandingOutcome("bot-a", world, 200f, 360f, "Fall",
            success: true, utcNow: now, grounded: false);
        Require(store.TryGetLastSafeSpot("bot-a", world, out NavigationSafeSpot unchangedSafeSpot) &&
                Math.Abs(unchangedSafeSpot.CenterX - 160f) < 0.01f,
            "an airborne waypoint must never overwrite the last safe surface");

        store.RecordLandingOutcome(
            "bot-a", world, 320f, 320f, "Walk",
            success: true, utcNow: now.AddMinutes(1), grounded: true);
        store.RecordLandingOutcome(
            "bot-a", world, 400f, 320f, "Fall",
            success: true, utcNow: now.AddMinutes(2), grounded: false);
        NavigationSafeSpot[] rememberedSafeSpots = store.GetSafeSpots(
            "bot-a", world, maxCount: 16, utcNow: now.AddMinutes(3)).ToArray();
        Require(rememberedSafeSpots.Length == 2 &&
                rememberedSafeSpots[0].CenterX == 320f &&
                rememberedSafeSpots.Any(spot => spot.CenterX == 160f) &&
                rememberedSafeSpots.All(spot => spot.CenterX != 400f),
            "safe-surface memory must retain multiple grounded platforms, prefer recent verification, and exclude airborne waypoints");

        store.RecordLandingOutcome(
            "bot-a", world, 160f, 320f, "Fall",
            success: false, utcNow: now.AddMinutes(4),
            failureReason: "UnexpectedJumpLanding",
            failureCenterX: 176f, failureFootY: 318f);
        Require(store.GetSnapshot("bot-a", world).TryGetLandingFailureEvidence(
                160f, 320f, "Fall", out NavigationFailureEvidence landingEvidence) &&
                landingEvidence.Reason == "UnexpectedJumpLanding" &&
                Math.Abs(landingEvidence.CenterX - 176f) < 0.01f &&
                Math.Abs(landingEvidence.FootY - 318f) < 0.01f,
            "landing failure memory must preserve the observed cause and player pose");

        const string tripWorld = "long-trip-world|4200x1200";
        NavigationTripProgress trip = store.BeginOrResumeTrip(
            "bot-a", tripWorld, "goto", 300, 200,
            orderSequence: 10, currentCenterX: 1600f, currentFootY: 320f, utcNow: now);
        float tripStartDistance = trip.StartDistancePixels;
        store.RecordTripObservation(
            "bot-a", tripWorld, 10,
            currentCenterX: 2400f, currentFootY: 320f,
            confirmedWaypoint: true, completedSegment: true,
            replanned: true, utcNow: now.AddMinutes(1));
        Require(store.TryGetTripProgress("bot-a", tripWorld, out NavigationTripProgress progressedTrip) &&
                progressedTrip.CompletedSegments == 1 &&
                progressedTrip.ConfirmedWaypoints == 1 &&
                progressedTrip.ReplanCount == 1 &&
                progressedTrip.BestDistancePixels < tripStartDistance,
            "long-trip memory must preserve confirmed waypoints, segment checkpoints and improved goal distance");

        float bestTripDistance = progressedTrip.BestDistancePixels;
        store.RecordTripObservation(
            "bot-a", tripWorld, 10,
            currentCenterX: 1800f, currentFootY: 320f,
            utcNow: now.AddMinutes(2));
        Require(store.TryGetTripProgress("bot-a", tripWorld, out NavigationTripProgress noRegressionTrip) &&
                Math.Abs(noRegressionTrip.BestDistancePixels - bestTripDistance) < 0.01f,
            "a detour or temporary retreat must not overwrite the best achieved long-trip progress");

        store.MarkTripBlocked("bot-a", tripWorld, 10, now.AddMinutes(3));
        NavigationTripProgress resumedTrip = store.BeginOrResumeTrip(
            "bot-a", tripWorld, "goto", 300, 200,
            orderSequence: 11, currentCenterX: 900f, currentFootY: 320f,
            utcNow: now.AddMinutes(4));
        Require(resumedTrip.CompletedSegments == 1 &&
                resumedTrip.ConfirmedWaypoints == 1 &&
                resumedTrip.BlockedCount == 1 &&
                resumedTrip.LastOrderSequence == 11,
            "reissuing the same long-distance goal must resume its checkpoint history instead of resetting it");

        store.CompleteTrip("bot-a", tripWorld, 11, now.AddMinutes(5));
        NavigationTripProgress newTrip = store.BeginOrResumeTrip(
            "bot-a", tripWorld, "goto", 301, 200,
            orderSequence: 12, currentCenterX: 900f, currentFootY: 320f,
            utcNow: now.AddMinutes(6));
        Require(newTrip.TargetX == 301 && newTrip.CompletedSegments == 0 &&
                newTrip.ConfirmedWaypoints == 0,
            "a new destination after trip completion must start a distinct progress record");

        NavigationFrontierCandidate[] initialFrontiers = store.GetFrontierCandidates(
            "bot-a", world, 100, 200, now).ToArray();
        Require(initialFrontiers.Length >= 60,
            "frontier planning must expose candidates in both directions and multiple height bands");
        Require(Math.Abs(Math.Abs(initialFrontiers[0].X - 100) - 28) == 0 &&
                initialFrontiers[0].Y == 200,
            "the first exploration horizon must prefer a reachable-scale 28-tile frontier, not the farthest available candidate");
        NavigationFrontierCandidate selected = initialFrontiers[0];

        store.RecordFrontierAttempt(
            "bot-a", world, selected.X, selected.Y, routeFound: false, utcNow: now);
        NavigationFrontierCandidate[] afterFailure = store.GetFrontierCandidates(
            "bot-a", world, 100, 200, now).ToArray();
        Require(afterFailure[0].X != selected.X || afterFailure[0].Y != selected.Y,
            "a recently unreachable frontier must be deprioritized");

        store.RecordFrontierVisited("bot-a", world, selected.X, selected.Y, now);
        NavigationFrontierCandidate[] afterVisit = store.GetFrontierCandidates(
            "bot-a", world, 100, 200, now).ToArray();
        Require(afterVisit[0].X != selected.X || afterVisit[0].Y != selected.Y,
            "a completed frontier must be deprioritized on the next exploration decision");

        var frontierStore = new NavigationLearningStore(rootPath: null);
        const string frontierWorld = "frontier-world|4200x1200";
        NavigationFrontierCandidate firstFrontier = frontierStore.GetFrontierCandidates(
            "explorer", frontierWorld, 100, 200, now).First();
        Require(firstFrontier.X < 100,
            "equal-scored initial frontiers must have deterministic coordinate ordering");
        frontierStore.RecordFrontierVisited(
            "explorer", frontierWorld, firstFrontier.X, firstFrontier.Y, now);
        NavigationFrontierCandidate nextFrontier = frontierStore.GetFrontierCandidates(
            "explorer", frontierWorld, 100, 200, now.AddMinutes(1)).First();
        Require(nextFrontier.X > 100 && nextFrontier.X != firstFrontier.X,
            "after visiting the west frontier the explorer must prefer a safe, unvisited frontier in another direction");
        Require(Math.Sqrt(
                    Math.Pow(nextFrontier.X - firstFrontier.X, 2) +
                    Math.Pow(nextFrontier.Y - firstFrontier.Y, 2)) >= 18d,
            "the next frontier must be outside the recently explored 18-tile footprint");

        float otherBot = store.GetSnapshot("bot-b", world)
            .GetLandingCostAdjustment(160f, 320f, "Fall", now);
        float otherWorld = store.GetSnapshot("bot-a", "world-b|4200x1200")
            .GetLandingCostAdjustment(160f, 320f, "Fall", now);
        Require(otherBot == 0f && otherWorld == 0f,
            "learning must be isolated by bot identity and world identity");

        string root = Path.Combine(Path.GetTempPath(), "TerrariaBotNavigationTests", Guid.NewGuid().ToString("N"));
        try
        {
            var persistent = new NavigationLearningStore(root);
            persistent.RecordLandingOutcome("persisted", world, 240f, 400f, "Jump", true, now);
            persistent.SaveAll();

            persistent.BeginOrResumeTrip(
                "persisted", tripWorld, "explore", 250, 190,
                orderSequence: 7, currentCenterX: 400f, currentFootY: 320f, utcNow: now);
            persistent.RecordTripObservation(
                "persisted", tripWorld, 7,
                currentCenterX: 1200f, currentFootY: 320f,
                confirmedWaypoint: true, completedSegment: true, utcNow: now.AddMinutes(1));
            persistent.SaveAll();

            var restored = new NavigationLearningStore(root);
            float restoredAdjustment = restored.GetSnapshot("persisted", world)
                .GetLandingCostAdjustment(240f, 400f, "Jump", now);
            Require(restoredAdjustment < 0f,
                "successful landing knowledge must survive a store reload");
            float otherWorldAdjustment = restored.GetSnapshot("persisted", "different-world")
                .GetLandingCostAdjustment(240f, 400f, "Jump", now);
            Require(otherWorldAdjustment == 0f,
                "a saved world map must not leak into a different world");
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    private static void TestNavigationTransitionLearning()
    {
        DateTime now = new(2026, 12, 31, 12, 0, 0, DateTimeKind.Utc);
        const string world = "detour-world|4200x1200";
        const string tripWorld = "long-trip-world|4200x1200";
        const float fromX = 160f;
        const float fromY = 320f;
        const float toX = 240f;
        const float toY = 320f;

        var store = new NavigationLearningStore(rootPath: null);
        NavigationLearningSnapshot initial = store.GetSnapshot("bot-a", world);
        Require(initial.GetTransitionCostAdjustment(
                fromX, fromY, toX, toY, "Walk", now) == 0f,
            "an unknown edge must not alter the initial route cost");

        store.RecordTransitionOutcome(
            "bot-a", world, fromX, fromY, toX, toY, "Walk",
            success: false, utcNow: now,
            failureReason: "StalledWaypoint",
            failureCenterX: 180f, failureFootY: 321f);
        NavigationLearningSnapshot failed = store.GetSnapshot("bot-a", world);
        float failurePenalty = failed.GetTransitionCostAdjustment(
            fromX, fromY, toX, toY, "Walk", now);
        Require(failurePenalty >= 64f,
            "a failed directed edge must receive a strong detour penalty");
        Require(failed.TryGetTransitionFailureEvidence(
                fromX, fromY, toX, toY, "Walk",
                out NavigationFailureEvidence transitionEvidence) &&
                transitionEvidence.Reason == "StalledWaypoint" &&
                Math.Abs(transitionEvidence.CenterX - 180f) < 0.01f &&
                Math.Abs(transitionEvidence.FootY - 321f) < 0.01f,
            "failed transitions must retain the recovery reason and exact observed player pose");

        Require(failed.GetTransitionCostAdjustment(
                toX, toY, fromX, fromY, "Walk", now) == 0f,
            "edge failure memory must preserve direction instead of blocking the reverse route");
        Require(failed.GetTransitionCostAdjustment(
                192f, 320f, toX + 8f, toY, "Walk", now) == failurePenalty,
            "a nearby graph node in the same destination tile must remain penalized after replanning from a shifted live pose");
        Require(failed.GetTransitionCostAdjustment(
                fromX, fromY, toX, toY, "Jump", now) == 0f,
            "failure of one movement kind must not poison a different transition kind");
        Require(failed.GetTransitionCostAdjustment(
                float.NaN, fromY, toX, toY, "Walk", now) == 0f,
            "invalid pose telemetry must never create a route penalty");

        store.RecordTransitionOutcome(
            "bot-a", world, fromX, fromY, toX, toY, "Walk",
            success: false, utcNow: now.AddMinutes(1));
        float repeatedFailurePenalty = store.GetSnapshot("bot-a", world)
            .GetTransitionCostAdjustment(fromX, fromY, toX, toY, "Walk", now.AddMinutes(1));
        Require(repeatedFailurePenalty > failurePenalty &&
                repeatedFailurePenalty <= 160f,
            "repeated failures must strengthen the penalty but remain bounded");

        store.RecordTransitionOutcome(
            "bot-a", world, fromX, fromY, toX, toY, "Walk",
            success: true, utcNow: now.AddMinutes(2));
        float recoveredPenalty = store.GetSnapshot("bot-a", world)
            .GetTransitionCostAdjustment(fromX, fromY, toX, toY, "Walk", now.AddMinutes(2));
        Require(recoveredPenalty < repeatedFailurePenalty,
            "a verified successful traversal must reduce the learned failure penalty");

        float expiredPenalty = failed.GetTransitionCostAdjustment(
            fromX, fromY, toX, toY, "Walk", now.AddMinutes(46));
        Require(expiredPenalty == 0f,
            "a stale failed edge must become eligible again after the bounded 45-minute memory window");

        Require(store.GetSnapshot("bot-b", world).GetTransitionCostAdjustment(
                fromX, fromY, toX, toY, "Walk", now.AddMinutes(1)) == 0f &&
                store.GetSnapshot("bot-a", "different-world").GetTransitionCostAdjustment(
                    fromX, fromY, toX, toY, "Walk", now.AddMinutes(1)) == 0f,
            "failed-edge memory must be isolated by bot identity and world identity");

        string root = Path.Combine(
            Path.GetTempPath(), "TerrariaBotTransitionTests", Guid.NewGuid().ToString("N"));
        try
        {
            var persistent = new NavigationLearningStore(root);
            persistent.RecordTransitionOutcome(
                "persisted", world, fromX, fromY, toX, toY, "Walk",
                success: false, utcNow: now,
                failureReason: "StalledWaypoint",
                failureCenterX: 180f, failureFootY: 321f);
            persistent.BeginOrResumeTrip(
                "persisted", tripWorld, "explore", 250, 190,
                orderSequence: 7, currentCenterX: 400f, currentFootY: 320f, utcNow: now);
            persistent.RecordTripObservation(
                "persisted", tripWorld, 7,
                currentCenterX: 1200f, currentFootY: 320f,
                confirmedWaypoint: true, completedSegment: true,
                utcNow: now.AddMinutes(1));
            persistent.SaveAll();

            var restored = new NavigationLearningStore(root);
            float restoredPenalty = restored.GetSnapshot("persisted", world)
                .GetTransitionCostAdjustment(fromX, fromY, toX, toY, "Walk", now);
            Require(restoredPenalty >= 64f,
                "failed transition memory must survive an atomic store reload");
            Require(restored.TryGetTripProgress(
                    "persisted", tripWorld, out NavigationTripProgress restoredTrip) &&
                    restoredTrip.CompletedSegments == 1 &&
                    restoredTrip.ConfirmedWaypoints == 1 &&
                    restoredTrip.BestDistancePixels < restoredTrip.StartDistancePixels,
                "long-trip checkpoints and best progress must survive an atomic store reload");
            Require(restored.GetSnapshot("persisted", world).TryGetTransitionFailureEvidence(
                    fromX, fromY, toX, toY, "Walk",
                    out NavigationFailureEvidence restoredEvidence) &&
                    restoredEvidence.Reason == "StalledWaypoint" &&
                    Math.Abs(restoredEvidence.CenterX - 180f) < 0.01f,
                "failure reason and observed pose must survive an atomic store reload");
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    private static void TestWorkInterruptionPolicy()
    {
        Require(GenuineClientSteering.ShouldInterruptWorkOrder("gather", hostileNearby: true, emergencyHealing: false) &&
                GenuineClientSteering.ShouldInterruptWorkOrder("mine", hostileNearby: false, emergencyHealing: true),
            "gathering and mining must yield to hostiles or emergency healing");
        Require(!GenuineClientSteering.ShouldInterruptWorkOrder("explore", hostileNearby: false, emergencyHealing: false) &&
                !GenuineClientSteering.ShouldInterruptWorkOrder("fight", hostileNearby: true, emergencyHealing: true) &&
                !GenuineClientSteering.ShouldInterruptWorkOrder("goto", hostileNearby: true, emergencyHealing: true),
            "uninterruptible orders must remain stable");
    }

    private static void TestHotbarSelectionPolicy()
    {
        Require(!GenuineClientSteering.ShouldSelectHotbar(9, 2, 9, 2),
            "an unchanged order and slot must not reselect the hotbar");
        Require(GenuineClientSteering.ShouldSelectHotbar(9, 2, 9, 4),
            "a changed tool slot must reselect even during the same order");
        Require(GenuineClientSteering.ShouldSelectHotbar(9, 2, 10, 2),
            "a new order must select its requested hotbar slot");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}

using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using TShockAPI;
using TerrariaBot.ClientRuntime;

namespace FakePlayer;

/// <summary>
/// Runs mobility scenarios against the real Terraria server engine.
/// Each simulated frame calls the genuine Terraria.Player.Update(slot) method;
/// this class contains no gravity, acceleration, jump or collision integration.
/// It only prepares tile fixtures, chooses keys, and records engine output.
/// </summary>
internal static class MobilityTestRunner
{
    private const int ArenaWidth = 160;
    private const int ArenaAboveTiles = 24;
    private const int ArenaBelowTiles = 48;
    private const int ArenaHeight = ArenaAboveTiles + ArenaBelowTiles + 1;
    private const int ScenarioTickLimit = 900; // 140-tile straight routes need more than 720 vanilla ticks.
    private const int M040ScenarioTickLimit = 2400;
    private const int RouteRefreshTicks = 42; // 700 ms at the 60 Hz server update cadence.
    private const float TargetRangeX = 28f;
    private const float TargetRangeY = 40f;
    private const float SurfaceNavigatorMinimumFrontierProgressPixels = 16f;

    private static Session? _session;

    private sealed class PreviewSession
    {
        internal required int OriginX { get; init; }
        internal required int FloorY { get; init; }
        internal required List<TileBackup> TileBackups { get; init; }
        internal required bool OriginalAutoSave { get; init; }
    }

    private static PreviewSession? _preview;

    private sealed record Scenario(
        string Id,
        int TargetOffset,
        bool ExpectRoute,
        Action<int, int> Build,
        float StartCenterOffset = 2.5f,
        int StartFloorDelta = 0,
        int TargetFloorDelta = 0,
        float StartVelocityX = 0f,
        bool RequireStopped = false,
        bool RequireNoRunUp = false,
        int Seed = 0,
        Action<int, int, int>? BeforeTick = null,
        bool RequireRunUp = false,
        bool RequireClimb = false,
        bool RequireRopeExitJump = false,
        int TickLimit = ScenarioTickLimit,
        int ExpectedHorizontalDirection = 0,
        bool RequireHorizontalAcceleration = false,
        bool RequireHorizontalBraking = false,
        bool RequireDirectionReversal = false,
        bool RequireNoJump = false,
        bool RequireGroundedThroughout = false,
        int MinimumJumpCount = 0,
        float MinimumJumpRisePixels = 0f,
        float MaximumJumpRisePixels = 0f,
        bool RequireJumpLanding = false,
        bool RequireJumpReleaseAtApex = false,
        int StableLandingTicks = 0,
        int MinimumFallCount = 0,
        int MinimumDropThroughCount = 0,
        bool RequireFallLanding = false,
        GenuineRecoveryCause RequiredRecoveryCause = GenuineRecoveryCause.None,
        int MinimumRecoveryEvents = 0,
        bool RequireJumpInRecoveryRoute = false,
        bool RequireTripCheckpoint = false,
        bool SeedFailedFirstTransition = false,
        bool RequireAvoidFailedTransition = false,
        bool SeedVisitedFrontier = false,
        bool SeedSafeSpotFallback = false,
        bool RequireNoLavaContact = false,
        bool RequireWorldBoundaryRejection = false,
        bool RequirePartialFrontierRoute = false,
        bool RequireEngineVerifiedJumpCandidates = false,
        int MinimumRoutePlans = 0);

    private sealed record TileBackup(
        Tile Target,
        Tile Snapshot);

    private sealed record MobilityFrame(
        string Scenario,
        int Tick,
        float FootYBefore,
        float X,
        float Y,
        float VelocityX,
        float VelocityY,
        bool Left,
        bool Right,
        bool Up,
        bool Down,
        bool Jump,
        bool GroundedBefore,
        bool Grounded,
        bool LavaWet,
        int WaypointIndex,
        float? WaypointCenterX,
        float? WaypointFootY,
        string? WaypointMoveKind,
        float? WaypointDistance,
        string RecoveryCause,
        float GoalCenterX,
        float GoalCenterY);

    private sealed record EngineEdgeObservation(
        string Scenario,
        int RoutePlan,
        int FirstEdgeIndex,
        int EdgeIndex,
        int CoveredEdgeCount,
        int EngineCandidateEdgeCount,
        float FromCenterX,
        float FromFootY,
        float ToCenterX,
        float ToFootY,
        string MoveKind,
        bool RequiresEngineConfirmation,
        string Outcome,
        int StartTick,
        int EndTick,
        float StartCenterX,
        float StartFootY,
        float StartVelocityX,
        float StartVelocityY,
        float EndCenterX,
        float EndFootY,
        float EndVelocityX,
        float EndVelocityY,
        string Evidence);

    private sealed record ScenarioResult(
        string Id,
        int Seed,
        bool Passed,
        bool ExpectedRoute,
        bool RouteFound,
        string Reason,
        int Ticks,
        int TickLimit,
        int RecoveryReplans,
        int RecoveryEvents,
        string RecoveryCauses,
        int FirstRecoveryTick,
        bool RecoveryRouteHadJump,
        float StartX,
        float StartY,
        int PlayerWidth,
        int PlayerHeight,
        float StartVelocityX,
        float EndX,
        float EndY,
        float EndVelocityX,
        float EndVelocityY,
        int ExpandedNodes,
        int Waypoints,
        int LastWaypointIndex,
        string? LastWaypointMoveKind,
        float? LastWaypointCenterX,
        float? LastWaypointFootY,
        string MotionSequenceDiagnostic,
        int JumpCount,
        float MinimumJumpRisePixels,
        float MaximumJumpRisePixels,
        int FirstJumpTakeoffTick,
        int FirstJumpApexTick,
        int FirstJumpLandingTick,
        int FirstJumpReleaseTick,
        int TotalJumpHoldTicks,
        string JumpMotionDiagnostic,
        int FallCount,
        int DropThroughCount,
        int FirstFallTakeoffTick,
        int FirstFallLandingTick,
        int FirstDropThroughTick,
        int FirstDropLandingTick,
        int MaximumDropPulseTicks,
        string FallMotionDiagnostic,
        bool LavaContactObserved,
        string RouteDiagnostic,
        string RouteWaypoints,
        string RoutePathTrace,
        string TerrainDiagnostic,
        string MovementTrace,
        string EngineEdgeSummary);

    private sealed record RunReport(
        string RunId,
        string Status,
        string? TerminationReason,
        DateTimeOffset StartedUtc,
        DateTimeOffset FinishedUtc,
        string WorldName,
        string EngineAssembly,
        string EngineVersion,
        string EngineMvid,
        string EngineSha256,
        int TileOriginX,
        int TileOriginY,
        int PlayerSlot,
        ScenarioResult[] Scenarios,
        MobilityFrame[] Frames,
        EngineEdgeObservation[] EngineEdges);

    private sealed class Session
    {
        internal required string RunId { get; init; }
        internal required Scenario[] Selected { get; init; }
        internal required DateTimeOffset StartedUtc { get; init; }
        internal required int OriginX { get; init; }
        internal required int FloorY { get; init; }
        internal required int PlayerSlot { get; init; }
        internal required Player? OriginalPlayer { get; init; }
        internal required Player Player { get; set; }
        internal required List<TileBackup> TileBackups { get; init; }
        internal required bool OriginalAutoSave { get; init; }
        internal string? TerminationReason;
        internal DateTime ScenarioStartUtc;
        internal readonly List<ScenarioResult> Results = [];
        internal readonly List<MobilityFrame> Frames = [];
        internal readonly List<EngineEdgeObservation> EngineEdges = [];

        internal int ScenarioIndex;
        internal int TotalTicks;
        internal int ScenarioTicks;
        internal int StableArrivalTicks;
        internal bool ScenarioStartGrounded;
        internal int RecoveryReplans;
        internal int TotalRecoveryReplans;
        internal readonly List<GenuineRecoveryCause> RecoveryCauses = [];
        internal int FirstRecoveryTick;
        internal bool HasGroundedSample;
        internal bool LastGroundedSample;
        internal bool JumpFlightObserved;
        internal bool PendingSupportRecovery;
        internal ulong RouteSignature;
        internal readonly HashSet<ulong> FailedRouteSignatures = [];
        internal bool RecoveryRouteHadJump;
        internal int WaypointIndex;
        internal int LastProgressTick;
        internal int LastProgressWaypointIndex = -1;
        internal float LastBestWaypointDistance = float.PositiveInfinity;
        internal int LastRoutePlanTick;
        internal float LastProgressX;
        internal float LastProgressY;
        internal List<SurfaceRouteEdge> RouteEdges = [];
        internal int RouteEdgeProgressIndex;
        internal int RoutePlanSequence;
        internal int TotalPlannedRouteEdges;
        internal int ActiveEdgeStartTick;
        internal float ActiveEdgeStartCenterX;
        internal float ActiveEdgeStartFootY;
        internal float ActiveEdgeStartVelocityX;
        internal float ActiveEdgeStartVelocityY;
        internal int TripCheckpointCount;
        internal bool LavaTelemetryAvailable;
        internal bool LavaContactObserved;
        internal string? FailedTransitionKey;
        internal NavigationLearningStore NavigationMemory = new(rootPath: null);
        internal float GoalX;
        internal float GoalY;
        internal float StartX;
        internal float StartY;
        internal float StartVelocityX;
        internal int ScenarioFrameStartIndex;
        internal int DropPulseUntilTick;
        internal int NextDropPulseTick;
        internal bool NeedsScenarioSetup = true;
        internal bool RouteFound;
        internal bool RouteIntermediateSegment;
        internal string RouteDiagnostic = "";
        internal string RoutePathTrace = "";
        internal string TerrainDiagnostic = "";
        internal List<SurfaceWaypoint> Waypoints = [];
        internal GenuineSteeringMemory SteeringMemory =
            new(DateTime.MinValue, false, false, DateTime.MinValue);
        internal int ExpandedNodes;
    }

    private static readonly Scenario[] Scenarios =
    [
        new("M002-flat-walk-right", 30, true, static (_, _) => { },
            ExpectedHorizontalDirection: 1, RequireHorizontalAcceleration: true,
            RequireNoJump: true, RequireGroundedThroughout: true),
        new("M005-brake-to-stop", 30, true, static (_, _) => { }, RequireStopped: true,
            ExpectedHorizontalDirection: 1, RequireHorizontalAcceleration: true,
            RequireHorizontalBraking: true, RequireNoJump: true, RequireGroundedThroughout: true),
        new("M006-reverse-under-momentum", 1, true, static (_, _) => { },
            StartCenterOffset: 18.5f, StartVelocityX: 3.5f, RequireStopped: true,
            ExpectedHorizontalDirection: -1, RequireHorizontalBraking: true,
            RequireDirectionReversal: true, RequireNoJump: true, RequireGroundedThroughout: true),
        new("M007-stop-before-edge", 13, true, static (x, y) => SetFloorGap(x, y, 15, 49),
            RequireStopped: true, ExpectedHorizontalDirection: 1,
            RequireHorizontalAcceleration: true, RequireHorizontalBraking: true,
            RequireNoJump: true, RequireGroundedThroughout: true),
        new("M003-flat-walk-left", 1, true, static (_, _) => { },
            StartCenterOffset: 4.5f, ExpectedHorizontalDirection: -1,
            RequireNoJump: true, RequireGroundedThroughout: true),
        new("M009-one-block", 30, true, static (x, y) => SetSolid(x + 12, y - 1)),
        new("M010-two-block-wall", 30, true, static (x, y) =>
        {
            SetSolid(x + 12, y - 1);
            SetSolid(x + 12, y - 2);
        }),
        new("M013-three-step-stair", 30, true, static (x, y) =>
        {
            SetSolid(x + 10, y - 1);
            SetSolid(x + 11, y - 1);
            SetSolid(x + 11, y - 2);
            SetSolid(x + 12, y - 1);
            SetSolid(x + 12, y - 2);
            SetSolid(x + 12, y - 3);
        }),
        new("M014-staggered-parkour", 36, true, static (x, y) =>
        {
            SetSolid(x + 10, y - 1);
            SetSolid(x + 14, y - 1);
            SetSolid(x + 14, y - 2);
            SetSolid(x + 19, y - 1);
            SetSolid(x + 19, y - 2);
            SetSolid(x + 19, y - 3);
            SetSolid(x + 25, y - 1);
            SetSolid(x + 25, y - 2);
        }),
        new("M015-one-tile-gap", 30, true, static (x, y) => SetFloorGap(x, y, 12, 1)),
        new("M016-two-tile-gap", 30, true, static (x, y) => SetFloorGap(x, y, 12, 2)),
        new("M017-four-tile-gap", 34, true, static (x, y) => SetFloorGap(x, y, 12, 4)),
        new("M019-two-successive-gaps", 34, true, static (x, y) =>
        {
            SetFloorGap(x, y, 10, 2);
            SetFloorGap(x, y, 21, 2);
        }),
        new("M021-short-ledge-fall", 30, true, static (x, y) =>
        {
            for (int tileX = x + 2; tileX <= x + 8; tileX++)
                SetSolid(tileX, y - 3);
        }, StartCenterOffset: 5.5f, StartFloorDelta: -3,
            ExpectedHorizontalDirection: 1,
            MinimumFallCount: 1, RequireFallLanding: true, RequireNoJump: true),
        new("M022-long-safe-fall", 38, true, static (x, y) =>
        {
            for (int tileX = x + 2; tileX <= x + 10; tileX++)
                SetPlatform(tileX, y - 16);
        }, StartCenterOffset: 6.5f, StartFloorDelta: -16,
            ExpectedHorizontalDirection: 1,
            MinimumFallCount: 1, RequireFallLanding: true, RequireNoJump: true),
        new("M023-platform-mid-gap-landing", 30, true, static (x, y) =>
        {
            SetFloorGap(x, y, 9, 13);
            for (int tileX = x + 14; tileX <= x + 18; tileX++)
                SetPlatform(tileX, y - 5);
        }),
        new("M024-jump-through-platform-from-below", 28, true, static (x, y) =>
        {
            for (int tileX = x + 14; tileX <= x + 30; tileX++)
                SetPlatform(tileX, y - 5);
        }, TargetFloorDelta: -5),
        new("M025-platform-drop-through", 13, true, static (x, y) =>
        {
            for (int tileX = x + 8; tileX <= x + 18; tileX++)
                SetPlatform(tileX, y - 5);
        }, StartCenterOffset: 11.5f, StartFloorDelta: -5,
            MinimumFallCount: 1, MinimumDropThroughCount: 1, RequireFallLanding: true),
        new("M026-slope-up-right", 30, true, static (x, y) =>
        {
            SetSlopeTile(x + 12, y - 1, 3);
            SetSlopeTile(x + 13, y - 1, 3);
        }),
        new("M026-slope-up-left", 30, true, static (x, y) =>
        {
            SetSlopeTile(x + 12, y - 1, 4);
            SetSlopeTile(x + 13, y - 1, 4);
        }),
        new("M027-half-block-step", 30, true, static (x, y) => SetHalfBlock(x + 12, y - 1)),
        new("M041-rope-climb-up", 20, true, static (x, y) =>
        {
            // The player must climb the real rope, detach with a vanilla jump,
            // and land on the supported platform to its right.
            SetRopeColumn(x + 18, y - 14, y - 1);
            SetRopeColumn(x + 19, y - 12, y - 12);
            SetPlatform(x + 20, y - 10);
            SetPlatform(x + 21, y - 10);
            SetPlatform(x + 22, y - 10);
        }, TargetFloorDelta: -10, RequireClimb: true, RequireRopeExitJump: true),
        new("M042-rope-climb-down", 17, true, static (x, y) =>
        {
            // Begin inside the rope and descend to an adjacent platform so
            // the final landing still has real support.
            SetRopeColumn(x + 18, y - 9, y - 1);
            SetPlatform(x + 16, y - 3);
            SetPlatform(x + 17, y - 3);
        }, StartCenterOffset: 18.5f, StartFloorDelta: -5,
            TargetFloorDelta: -3, RequireClimb: true),
        new("M028-zigzag-maze", 44, true, static (x, y) =>
        {
            SetMazeGate(x + 10, y, highOpening: false);
            SetMazeGate(x + 18, y, highOpening: true);
            SetMazeGate(x + 26, y, highOpening: false);
            SetMazeGate(x + 34, y, highOpening: true);
        }),
        new("M029-maze-dead-end", 52, false, static (x, y) =>
        {
            SetMazeGate(x + 10, y, highOpening: false);
            SetMazeGate(x + 18, y, highOpening: true);
            SetMazeGate(x + 26, y, highOpening: false);
            SetMazeGate(x + 34, y, highOpening: true);
            // The dead-end wall must exceed the highest reachable surface
            // in the preceding zigzag; an eight-tile wall was climbable from
            // the elevated final gate and therefore was not a true dead end.
            for (int tileY = 1; tileY <= 13; tileY++)
                SetSolid(x + 42, y - tileY);
        }),
        new("M011-low-ceiling-over-gap", 30, true, static (x, y) =>
        {
            SetFloorGap(x, y, 12, 2);
            for (int tileX = x + 8; tileX <= x + 18; tileX++)
                SetSolid(tileX, y - 4);
        }),
        new("M012-low-ceiling-blocked-jump", 30, false, static (x, y) =>
        {
            for (int tileX = x + 1; tileX <= x + 45; tileX++)
                SetSolid(tileX, y - 4);
            SetSolid(x + 12, y - 1);
        }),
        new("M018-unreachable-wide-gap", 46, false, static (x, y) => SetFloorGap(x, y, 10, 15)),
        new("M033-unreachable-seven-block-wall", 30, false, static (x, y) =>
        {
            for (int tileY = 1; tileY <= 7; tileY++)
                SetSolid(x + 12, y - tileY);
        }),
        new("M035-short-lava-gap", 30, true, static (x, y) =>
        {
            for (int offset = 12; offset < 16; offset++)
                SetLava(x + offset, y);
        }),
        new("M036-unreachable-lava-lake", 46, false, static (x, y) =>
        {
            for (int offset = 10; offset < 25; offset++)
                SetLava(x + offset, y);
        }),
        new("M008-low-clearance-corridor", 42, true, static (x, y) =>
        {
            for (int tileX = x + 8; tileX <= x + 46; tileX++)
                SetSolid(tileX, y - 4);
        }),
        new("M020-two-tile-platform-landing", 13, true, static (x, y) =>
        {
            SetFloorGap(x, y, 12, 4);
            SetPlatform(x + 12, y + 2);
            SetPlatform(x + 13, y + 2);
        }, TargetFloorDelta: 2),
        new("M030-maze-loops", 62, true, static (x, y) =>
        {
            SetMazeGate(x + 10, y, highOpening: false);
            SetMazeGate(x + 20, y, highOpening: true);
            SetMazeGate(x + 30, y, highOpening: false);
            SetMazeGate(x + 40, y, highOpening: true);
            SetMazeGate(x + 50, y, highOpening: false);
        }),
        new("M031-narrow-zigzag-turns", 46, true, static (x, y) =>
        {
            SetMazeGate(x + 12, y, highOpening: false);
            SetMazeGate(x + 17, y, highOpening: true);
            SetMazeGate(x + 22, y, highOpening: false);
            SetMazeGate(x + 27, y, highOpening: true);
            SetMazeGate(x + 32, y, highOpening: false);
        }),
        new("M032-multi-level-steps-and-platform", 58, true, static (x, y) =>
        {
            for (int step = 1; step <= 6; step++)
                for (int row = 1; row <= step; row++)
                    SetSolid(x + 8 + step * 4, y - row);
            for (int tileX = x + 36; tileX <= x + 44; tileX++)
                SetPlatform(tileX, y - 6);
        }),
        new("M037-long-segmented-route", 140, true, static (_, _) => { }),
        new("M038-world-changes-mid-route", 42, true, static (_, _) => { },
            BeforeTick: static (x, y, tick) =>
            {
                if (tick == 45)
                {
                    SetSolid(x + 18, y - 1);
                    SetSolid(x + 18, y - 2);
                }
            }),
        new("M039-start-with-rightward-momentum", 38, true, static (_, _) => { },
            StartVelocityX: 3.5f, ExpectedHorizontalDirection: 1,
            RequireNoJump: true, RequireGroundedThroughout: true),
        new("M040-seeded-random-parkour", 122, true, static (x, y) =>
        {
            var random = new Random(4040);
            for (int index = 0; index < 24; index++)
            {
                int tileX = x + random.Next(10, 118);
                int height = random.Next(1, 4);
                for (int row = 1; row <= height; row++)
                    SetSolid(tileX, y - row);
            }
        }, Seed: 4040, TickLimit: M040ScenarioTickLimit),
        new("M043-flat-long-walk-left", 20, true, static (_, _) => { },
            StartCenterOffset: 140.5f, ExpectedHorizontalDirection: -1,
            RequireHorizontalAcceleration: true, RequireNoJump: true,
            RequireGroundedThroughout: true),
        new("M044-flat-brake-and-stop-left", 13, true, static (_, _) => { },
            StartCenterOffset: 50.5f, RequireStopped: true,
            ExpectedHorizontalDirection: -1, RequireHorizontalAcceleration: true,
            RequireHorizontalBraking: true, RequireNoJump: true,
            RequireGroundedThroughout: true),
        new("M045-flat-reverse-left-momentum-to-right", 48, true, static (_, _) => { },
            StartCenterOffset: 18.5f, StartVelocityX: -3.5f, RequireStopped: true,
            ExpectedHorizontalDirection: 1, RequireHorizontalBraking: true,
            RequireDirectionReversal: true, RequireNoJump: true,
            RequireGroundedThroughout: true),
        new("M046-flat-short-approach-right", 10, true, static (_, _) => { },
            RequireStopped: true, ExpectedHorizontalDirection: 1,
            RequireHorizontalAcceleration: true, RequireHorizontalBraking: true,
            RequireNoJump: true, RequireGroundedThroughout: true),
        new("M047-flat-short-approach-left", 6, true, static (_, _) => { },
            StartCenterOffset: 14.5f, RequireStopped: true,
            ExpectedHorizontalDirection: -1, RequireHorizontalAcceleration: true,
            RequireHorizontalBraking: true, RequireNoJump: true,
            RequireGroundedThroughout: true),
        new("M048-jump-over-three-block-wall", 30, true, static (x, y) =>
        {
            for (int row = 1; row <= 3; row++)
                SetSolid(x + 12, y - row);
        }, RequireStopped: true, MinimumJumpCount: 1,
            MinimumJumpRisePixels: 60f, MaximumJumpRisePixels: 110f,
            RequireJumpLanding: true, RequireJumpReleaseAtApex: true,
            StableLandingTicks: 3),
        new("M049-jump-to-four-tile-ledge", 13, true, static (x, y) =>
        {
            for (int tileX = x + 12; tileX <= x + 15; tileX++)
                SetPlatform(tileX, y - 4);
        }, StartCenterOffset: 13.5f, TargetFloorDelta: -4,
            RequireStopped: true, MinimumJumpCount: 1,
            MinimumJumpRisePixels: 63f, MaximumJumpRisePixels: 110f,
            RequireJumpLanding: true, RequireJumpReleaseAtApex: true,
            StableLandingTicks: 3),
        new("M050-jump-to-five-tile-ledge", 13, true, static (x, y) =>
        {
            for (int tileX = x + 12; tileX <= x + 15; tileX++)
                SetPlatform(tileX, y - 5);
        }, StartCenterOffset: 13.5f, TargetFloorDelta: -5,
            RequireStopped: true, MinimumJumpCount: 1,
            MinimumJumpRisePixels: 79f, MaximumJumpRisePixels: 110f,
            RequireJumpLanding: true, RequireJumpReleaseAtApex: true,
            StableLandingTicks: 3),
        new("M051-jump-to-six-tile-ledge", 13, true, static (x, y) =>
        {
            for (int tileX = x + 12; tileX <= x + 15; tileX++)
                SetPlatform(tileX, y - 6);
        }, StartCenterOffset: 13.5f, TargetFloorDelta: -6,
            RequireStopped: true, MinimumJumpCount: 1,
            MinimumJumpRisePixels: 95f, MaximumJumpRisePixels: 110f,
            RequireJumpLanding: true, RequireJumpReleaseAtApex: true,
            StableLandingTicks: 3),
        new("M052-unreachable-seven-tile-ledge", 13, false, static (x, y) =>
        {
            for (int tileX = x + 12; tileX <= x + 15; tileX++)
                SetPlatform(tileX, y - 7);
        }, StartCenterOffset: 13.5f, TargetFloorDelta: -7),
        new("M053-jump-left-over-two-block-wall", 1, true, static (x, y) =>
        {
            SetSolid(x + 20, y - 1);
            SetSolid(x + 20, y - 2);
        }, StartCenterOffset: 30.5f, RequireStopped: true,
            MinimumJumpCount: 1, MinimumJumpRisePixels: 30f,
            MaximumJumpRisePixels: 110f, RequireJumpLanding: true,
            RequireJumpReleaseAtApex: true, StableLandingTicks: 3),
        new("M054-jump-across-six-tile-gap", 30, true, static (x, y) =>
            SetFloorGap(x, y, 12, 6),
            RequireStopped: true, MinimumJumpCount: 1,
            MinimumJumpRisePixels: 45f, MaximumJumpRisePixels: 110f,
            RequireJumpLanding: true, RequireJumpReleaseAtApex: true,
            StableLandingTicks: 3),
        new("M055-two-successive-wide-gap-jumps", 42, true, static (x, y) =>
        {
            SetFloorGap(x, y, 10, 4);
            SetFloorGap(x, y, 25, 4);
        }, RequireStopped: true, MinimumJumpCount: 2,
            MinimumJumpRisePixels: 25f, MaximumJumpRisePixels: 110f,
            RequireJumpLanding: true, RequireJumpReleaseAtApex: true,
            StableLandingTicks: 3,
            MinimumRoutePlans: 2),
        new("M056-low-ceiling-blocks-two-block-jump", 30, false, static (x, y) =>
        {
            SetSolid(x + 12, y - 1);
            SetSolid(x + 12, y - 2);
            for (int tileX = x + 1; tileX <= x + 45; tileX++)
                SetSolid(tileX, y - 4);
        }),
        new("M057-fall-off-raised-ledge-right", 16, true, static (x, y) =>
        {
            for (int tileX = x + 4; tileX <= x + 12; tileX++)
                SetSolid(tileX, y - 8);
        }, StartCenterOffset: 10.5f, StartFloorDelta: -8,
            ExpectedHorizontalDirection: 1,
            MinimumFallCount: 1, RequireFallLanding: true, RequireNoJump: true),
        new("M058-fall-off-raised-ledge-left", 84, true, static (x, y) =>
        {
            for (int tileX = x + 88; tileX <= x + 96; tileX++)
                SetSolid(tileX, y - 8);
        }, StartCenterOffset: 90.5f, StartFloorDelta: -8,
            ExpectedHorizontalDirection: -1,
            MinimumFallCount: 1, RequireFallLanding: true, RequireNoJump: true),
        new("M059-drop-through-to-lower-platform", 14, true, static (x, y) =>
        {
            for (int tileX = x + 8; tileX <= x + 18; tileX++)
            {
                SetPlatform(tileX, y - 10);
                SetPlatform(tileX, y - 5);
            }
        }, StartCenterOffset: 12.5f, StartFloorDelta: -10, TargetFloorDelta: -5,
            MinimumFallCount: 1, MinimumDropThroughCount: 1, RequireFallLanding: true),
        new("M060-drop-through-two-platform-layers", 13, true, static (x, y) =>
        {
            for (int tileX = x + 8; tileX <= x + 18; tileX++)
            {
                SetPlatform(tileX, y - 12);
                SetPlatform(tileX, y - 8);
                SetPlatform(tileX, y - 4);
            }
        }, StartCenterOffset: 12.5f, StartFloorDelta: -12, TargetFloorDelta: -4,
            MinimumFallCount: 2, MinimumDropThroughCount: 2, RequireFallLanding: true),
        new("M061-fall-to-narrow-platform", 16, true, static (x, y) =>
        {
            for (int tileX = x + 8; tileX <= x + 14; tileX++)
                SetSolid(tileX, y - 10);
            for (int tileX = x + 15; tileX <= x + 17; tileX++)
                SetPlatform(tileX, y - 5);
        }, StartCenterOffset: 12.5f, StartFloorDelta: -10, TargetFloorDelta: -5,
            ExpectedHorizontalDirection: 1,
            MinimumFallCount: 1, RequireFallLanding: true, RequireNoJump: true),
        new("M062-reject-fall-over-safe-limit", 13, false, static (x, y) =>
        {
            for (int tileX = x + 8; tileX <= x + 18; tileX++)
                SetPlatform(tileX, y - 21);
        }, StartCenterOffset: 12.5f, StartFloorDelta: -21),
        new("M063-fall-with-rightward-momentum", 17, true, static (x, y) =>
        {
            for (int tileX = x + 8; tileX <= x + 14; tileX++)
                SetSolid(tileX, y - 8);
        }, StartCenterOffset: 12.5f, StartFloorDelta: -8, StartVelocityX: 3.5f,
            ExpectedHorizontalDirection: 1,
            MinimumFallCount: 1, RequireFallLanding: true, RequireNoJump: true),
        new("M064-fall-with-leftward-momentum", 82, true, static (x, y) =>
        {
            for (int tileX = x + 86; tileX <= x + 92; tileX++)
                SetSolid(tileX, y - 8);
        }, StartCenterOffset: 88.5f, StartFloorDelta: -8, StartVelocityX: -3.5f,
            ExpectedHorizontalDirection: -1,
            MinimumFallCount: 1, RequireFallLanding: true, RequireNoJump: true),
        new("M065-one-block-step-down-without-jump", 30, true, static (x, y) =>
        {
            for (int tileX = x + 4; tileX <= x + 12; tileX++)
                SetSolid(tileX, y - 1);
        }, StartCenterOffset: 10.5f, StartFloorDelta: -1,
            ExpectedHorizontalDirection: 1, RequireNoJump: true, StableLandingTicks: 3),
        new("M066-fall-to-lower-supported-platform", 14, true, static (x, y) =>
        {
            for (int tileX = x + 8; tileX <= x + 12; tileX++)
                SetSolid(tileX, y - 12);
            for (int tileX = x + 13; tileX <= x + 15; tileX++)
                SetPlatform(tileX, y - 7);
        }, StartCenterOffset: 10.5f, StartFloorDelta: -12, TargetFloorDelta: -7,
            ExpectedHorizontalDirection: 1,
            MinimumFallCount: 1, RequireFallLanding: true, RequireNoJump: true),
        new("M067-exact-maximum-safe-drop", 13, true, static (x, y) =>
        {
            for (int tileX = x + 8; tileX <= x + 18; tileX++)
                SetPlatform(tileX, y - 20);
        }, StartCenterOffset: 12.5f, StartFloorDelta: -20,
            MinimumFallCount: 1, MinimumDropThroughCount: 1, RequireFallLanding: true),
        new("M068-three-consecutive-platform-drops", 13, true, static (x, y) =>
        {
            for (int tileX = x + 8; tileX <= x + 18; tileX++)
            {
                SetPlatform(tileX, y - 16);
                SetPlatform(tileX, y - 12);
                SetPlatform(tileX, y - 8);
                SetPlatform(tileX, y - 4);
            }
        }, StartCenterOffset: 12.5f, StartFloorDelta: -16, TargetFloorDelta: -4,
            MinimumFallCount: 3, MinimumDropThroughCount: 3, RequireFallLanding: true),
        new("M069-recover-after-unexpected-support-loss", 40, true, static (_, _) => { },
            StartCenterOffset: 8.5f,
            BeforeTick: static (x, y, tick) =>
            {
                if (tick == 35)
                {
                    // Turn a normal flat Walk corridor into a shallow trench under
                    // the moving player after the route has already been planned.
                    // This is an unexpected support loss, not a planned Fall edge.
                    for (int tileX = x + 10; tileX <= x + 13; tileX++)
                    {
                        ClearTile(tileX, y);
                        SetSolid(tileX, y + 2);
                    }
                }
            },
            RequiredRecoveryCause: GenuineRecoveryCause.UnexpectedSupportLoss,
            MinimumRecoveryEvents: 1),
        new("M070-recover-after-stalled-waypoint", 30, true, static (_, _) => { },
            BeforeTick: static (x, y, tick) =>
            {
                if (tick == 35)
                {
                    // The route is initially a clear straight Walk. A two-block
                    // wall appears only after planning, so the stale route stalls.
                    // Recovery must observe 2.6 s without progress and build a
                    // new real Jump edge around the changed geometry.
                    SetSolid(x + 12, y - 1);
                    SetSolid(x + 12, y - 2);
                }
            },
            RequiredRecoveryCause: GenuineRecoveryCause.StalledWaypoint,
            MinimumRecoveryEvents: 1,
            RequireJumpInRecoveryRoute: true),
        new("M071-alternate-route-after-failed-edge", 30, true,
            static (_, _) => { },
            SeedFailedFirstTransition: true,
            RequireAvoidFailedTransition: true),
        new("M072-frontier-expands-into-unvisited-sector", 30, true,
            static (_, _) => { },
            StartCenterOffset: 5.5f,
            RequireNoJump: true,
            RequireGroundedThroughout: true,
            ExpectedHorizontalDirection: 1,
            SeedVisitedFrontier: true),
        new("M073-recovery-selects-older-safe-platform", 5, true,
            static (x, y) =>
            {
                // The newest remembered surface is placed behind a naked-character
                // wall that exceeds the validated jump envelope.
                for (int row = 1; row <= 7; row++)
                    SetSolid(x + 12, y - row);
            },
            StartCenterOffset: 8.5f,
            ExpectedHorizontalDirection: -1,
            RequireNoJump: true,
            RequireGroundedThroughout: true,
            SeedSafeSpotFallback: true),
        new("M074-long-trip-checkpoints-survive-mid-route-change", 140, true,
            static (_, _) => { },
            BeforeTick: static (x, y, tick) =>
            {
                if (tick == 480)
                {
                    // A new three-block obstacle appears after the first long
                    // route segment should have been consumed. The second segment
                    // must replan from the current pose and keep the original goal.
                    for (int row = 1; row <= 3; row++)
                        SetSolid(x + 105, y - row);
                }
            },
            TickLimit: 1800,
            RequireTripCheckpoint: true,
            MinimumJumpCount: 1,
            MinimumJumpRisePixels: 25f,
            MaximumJumpRisePixels: 110f,
            RequireJumpLanding: true,
            RequireJumpReleaseAtApex: true,
            StableLandingTicks: 3),
        new("M075-seeded-mixed-terrain-west-to-east", 134, true,
            static (x, y) => BuildSeededMixedTerrain(x, y, 7075),
            Seed: 7075,
            TickLimit: 2400,
            RequireNoLavaContact: true,
            MinimumJumpCount: 1,
            MinimumJumpRisePixels: 25f,
            MaximumJumpRisePixels: 110f,
            RequireJumpLanding: true,
            RequireJumpReleaseAtApex: true,
            StableLandingTicks: 3),
        new("M076-seeded-mixed-terrain-east-to-west", 28, true,
            static (x, y) => BuildSeededMixedTerrain(x, y, 7076),
            StartCenterOffset: 140.5f,
            ExpectedHorizontalDirection: -1,
            Seed: 7076,
            TickLimit: 2400,
            RequireNoLavaContact: true,
            MinimumJumpCount: 1,
            MinimumJumpRisePixels: 25f,
            MaximumJumpRisePixels: 110f,
            RequireJumpLanding: true,
            RequireJumpReleaseAtApex: true,
            StableLandingTicks: 3),
        new("M077-seeded-world-window-boundaries", 134, true,
            static (x, y) => BuildSeededMixedTerrain(x, y, 7077),
            Seed: 7077,
            TickLimit: 2400,
            RequireNoLavaContact: true,
            RequireWorldBoundaryRejection: true,
            MinimumJumpCount: 1,
            MinimumJumpRisePixels: 25f,
            MaximumJumpRisePixels: 110f,
            RequireJumpLanding: true,
            RequireJumpReleaseAtApex: true,
            StableLandingTicks: 3),
        new("M078-short-runway-direct-jump", 7, true,
            static (x, y) =>
            {
                SetFloorGap(x, y, 3, 4);
                // The wall behind the starting stance prevents backing up to
                // manufacture a runway; the only valid option is a direct jump.
                for (int row = 1; row <= 7; row++)
                    SetSolid(x + 1, y - row);
            },
            StartCenterOffset: 2.75f,
            RequireNoRunUp: true,
            RequireStopped: true,
            MinimumJumpCount: 1,
            MinimumJumpRisePixels: 60f,
            MaximumJumpRisePixels: 110f,
            RequireJumpLanding: true,
            RequireJumpReleaseAtApex: true,
            StableLandingTicks: 3),
        new("M079-short-supported-run-up", 8, true,
            static (x, y) => SetFloorGap(x, y, 4, 4),
            // The route may use a supported forward takeoff position. The
            // planner must not credit an invented launch-speed bonus for it.
            StartCenterOffset: 1.5f,
            RequireRunUp: true,
            RequireStopped: true,
            MinimumJumpCount: 1,
            MinimumJumpRisePixels: 60f,
            MaximumJumpRisePixels: 110f,
            RequireJumpLanding: true,
            RequireJumpReleaseAtApex: true,
            StableLandingTicks: 3),
        new("M080-ten-tile-gap-short-approach", 17, true,
            static (x, y) => SetFloorGap(x, y, 4, 10),
            StartCenterOffset: 1.5f,
            RequireStopped: true,
            MinimumJumpCount: 1,
            MinimumJumpRisePixels: 60f,
            MaximumJumpRisePixels: 110f,
            RequireJumpLanding: true,
            RequireJumpReleaseAtApex: true,
            StableLandingTicks: 3),
        new("M081-ten-tile-gap-medium-runway", 35, true,
            static (x, y) => SetFloorGap(x, y, 22, 10),
            StartCenterOffset: 1.5f,
            RequireStopped: true,
            MinimumJumpCount: 1,
            MinimumJumpRisePixels: 60f,
            MaximumJumpRisePixels: 110f,
            RequireJumpLanding: true,
            RequireJumpReleaseAtApex: true,
            StableLandingTicks: 3),
        new("M082-ten-tile-gap-long-runway", 95, true,
            static (x, y) => SetFloorGap(x, y, 82, 10),
            StartCenterOffset: 1.5f,
            RequireStopped: true,
            TickLimit: 1800,
            MinimumJumpCount: 1,
            MinimumJumpRisePixels: 60f,
            MaximumJumpRisePixels: 110f,
            RequireJumpLanding: true,
            RequireJumpReleaseAtApex: true,
            StableLandingTicks: 3),
        new("M083-ten-tile-gap-with-forward-momentum", 17, true,
            static (x, y) => SetFloorGap(x, y, 4, 10),
            StartCenterOffset: 1.5f,
            StartVelocityX: 2.5f,
            MinimumJumpCount: 1,
            RequireJumpLanding: true,
            RequireJumpReleaseAtApex: true,
            StableLandingTicks: 3),
        new("M084-eleven-tile-gap-unreachable", 18, false,
            static (x, y) => SetFloorGap(x, y, 4, 11),
            StartCenterOffset: 1.5f),
        new("M085-partial-frontier-before-eleven-tile-gap", 18, false,
            static (x, y) => SetFloorGap(x, y, 4, 11),
            StartCenterOffset: 1.5f,
            RequireStopped: true,
            RequireNoJump: true,
            RequireGroundedThroughout: true,
            StableLandingTicks: 3,
            RequirePartialFrontierRoute: true),
        new("M086-engine-verified-ten-tile-gap", 17, true,
            static (x, y) => SetFloorGap(x, y, 4, 10),
            StartCenterOffset: 1.5f,
            RequireStopped: true,
            MinimumJumpCount: 1,
            MinimumJumpRisePixels: 60f,
            MaximumJumpRisePixels: 110f,
            RequireJumpLanding: true,
            RequireJumpReleaseAtApex: true,
            StableLandingTicks: 3,
            RequireEngineVerifiedJumpCandidates: true)
    ];

    /// <param name="filter">Optional comma-separated scenario ID prefixes, e.g. "M080,M084,M085,M086".</param>
    internal static string Start(string? filter = null)
    {
        if (_preview != null)
            return "visual preview is active; run /bot mobility preview clear before starting a mobility test";

        if (_session != null)
            return "mobility test is already running; use /bot mobility status";

        if (Main.netMode != 2)
            return "mobility tests require a Terraria dedicated server (netMode=2)";

        if (Plugin.Config.AutoStart)
            return "disable AutoStart in the test-server plugin config before running mobility tests";

        if (!string.Equals(Main.worldName, "TerrariaBotTest", StringComparison.OrdinalIgnoreCase))
            return "refusing to modify this world; load the separate TerrariaBotTest.wld test world first";

        Scenario[] selected = Scenarios;
        if (!string.IsNullOrWhiteSpace(filter))
        {
            string[] prefixes = filter.Split(',',
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            selected = Scenarios.Where(scenario => prefixes.Any(prefix =>
                scenario.Id.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))).ToArray();
            if (selected.Length == 0)
                return $"no mobility scenario matches '{filter}'";
        }

        for (int i = 0; i < Main.player.Length; i++)
        {
            if (Main.player[i]?.active == true)
                return $"refusing to start while player slot {i} is active; the test server must be empty";
        }

        int slot = -1;
        for (int i = Main.player.Length - 1; i >= 0; i--)
        {
            if (i != Main.myPlayer && Main.player[i]?.active != true)
            {
                slot = i;
                break;
            }
        }

        if (slot < 0)
            return "no unused Terraria player slot is available";

        int preferredOriginX = Math.Clamp(
            Main.maxTilesX / 2 - ArenaWidth / 2,
            20,
            Main.maxTilesX - ArenaWidth - 20);
        int preferredFloorY = Math.Clamp(
            (int)Main.worldSurface + 80,
            ArenaAboveTiles + 10,
            Main.maxTilesY - ArenaBelowTiles - 10);
        if (!TryFindSafeArena(
                preferredOriginX,
                preferredFloorY,
                out int originX,
                out int floorY,
                out string arenaFailure))
        {
            return "refusing to overwrite the test world: " + arenaFailure;
        }

        Player? originalPlayer = Main.player[slot];
        Player player = CreateBarePlayer(slot);

        // Snapshot the actual loaded world tile objects before touching any cell.
        // The player slot and every tile field are restored when the run ends.
        List<TileBackup> tileBackups;
        try
        {
            tileBackups = CaptureTiles(originX, floorY - ArenaAboveTiles, ArenaWidth, ArenaHeight);
        }
        catch (Exception ex)
        {
            return $"could not snapshot the vanilla tile arena: {ex.GetType().Name}: {ex.Message}";
        }

        var session = new Session
        {
            RunId = Guid.NewGuid().ToString("N"),
            Selected = selected,
            StartedUtc = DateTimeOffset.UtcNow,
            OriginX = originX,
            FloorY = floorY,
            PlayerSlot = slot,
            OriginalPlayer = originalPlayer,
            Player = player,
            TileBackups = tileBackups,
            OriginalAutoSave = Main.autoSave
        };

        try
        {
            Main.autoSave = false;
            Main.player[slot] = player;
            _session = session;
            Plugin.Log($"[mobility-test] started run={session.RunId} world='{Main.worldName}' slot={slot} origin=({originX},{floorY}) scenarios={selected.Length} engine={typeof(Player).Assembly.GetName().Version} autoSave=disabled");
            return $"started {selected.Length} vanilla-engine scenarios in TerrariaBotTest; player slot={slot}, run={session.RunId}";
        }
        catch (Exception ex)
        {
            Restore(session);
            return $"could not start mobility run: {ex.GetType().Name}: {ex.Message}";
        }
    }

    /// <summary>
    /// Builds the two diagnostic fixtures as persistent, visible terrain in the
    /// separate TShock test world. No player object is created and no movement is run.
    /// </summary>
    internal static string Preview()
    {
        if (_session != null)
            return "a mobility test is running; stop it before building the visual preview";
        PreviewSession? existingPreview = _preview;
        if (existingPreview != null)
            return $"visual preview already exists at tile origin=({existingPreview.OriginX},{existingPreview.FloorY}); use /bot mobility preview clear first";
        if (Main.netMode != 2)
            return "visual preview requires a Terraria dedicated server (netMode=2)";
        if (Plugin.Config.AutoStart)
            return "disable AutoStart in the test-server plugin config before building a preview";
        if (!string.Equals(Main.worldName, "TerrariaBotTest", StringComparison.OrdinalIgnoreCase))
            return "refusing to modify this world; load the separate TerrariaBotTest.wld test world first";

        for (int i = 0; i < Main.player.Length; i++)
        {
            if (Main.player[i]?.active == true)
                return $"refusing to build the preview while player slot {i} is active; run the command from the TShock server console with an empty server";
        }

        // Prefer an inspection area near the world spawn so an admin can
        // reach it easily after the fixtures are built.
        int preferredOriginX = Math.Clamp(
            Main.spawnTileX - ArenaWidth / 2,
            20,
            Main.maxTilesX - ArenaWidth - 20);
        int preferredFloorY = Math.Clamp(
            Main.spawnTileY,
            ArenaAboveTiles + 10,
            Main.maxTilesY - ArenaBelowTiles - 10);
        if (!TryFindSafeArena(
                preferredOriginX,
                preferredFloorY,
                out int originX,
                out int floorY,
                out string arenaFailure))
        {
            return "refusing to overwrite the test world: " + arenaFailure;
        }

        List<TileBackup> tileBackups;
        try
        {
            tileBackups = CaptureTiles(
                originX, floorY - ArenaAboveTiles, ArenaWidth, ArenaHeight);
        }
        catch (Exception ex)
        {
            return $"could not snapshot the preview area: {ex.GetType().Name}: {ex.Message}";
        }

        bool originalAutoSave = Main.autoSave;
        try
        {
            Main.autoSave = false;
            ResetArena(originX, floorY);

            Scenario parkour = Scenarios.Single(
                scenario => scenario.Id == "M040-seeded-random-parkour");
            Scenario rope = Scenarios.Single(
                scenario => scenario.Id == "M041-rope-climb-up");

            // M040 occupies the left ~123 tiles. M041 is the same fixture shifted
            // 130 tiles right, leaving a visible gap and keeping both inside the
            // original 160x73 protected arena.
            parkour.Build(originX, floorY);
            const int ropeSectionOffset = 130;
            rope.Build(originX + ropeSectionOffset, floorY);

            _preview = new PreviewSession
            {
                OriginX = originX,
                FloorY = floorY,
                TileBackups = tileBackups,
                OriginalAutoSave = originalAutoSave
            };

            int m040Start = originX + 2;
            int m040Goal = originX + 122;
            float m041Start = originX + ropeSectionOffset + 18.5f;
            int m041Rope = originX + ropeSectionOffset + 18;
            int m041Platform = originX + ropeSectionOffset + 20;
            Plugin.Log($"[mobility-test] visual preview built world='{Main.worldName}' origin=({originX},{floorY}) width={ArenaWidth} height={ArenaHeight} autosave=disabled");
            return $"visual preview built in TerrariaBotTest (no bot/player simulation). " +
                   $"M040 parkour (hold Right + repeat Jump): startX={m040Start}, finishX={m040Goal}, floorY={floorY}, seed=4040. " +
                   $"M041 rope (hold Up, then Right+Jump): startX={m041Start}, ropeX={m041Rope}, exitPlatformX={m041Platform}..{m041Platform + 2}, platformY={floorY - 10}. " +
                   $"Arena tile origin=({originX},{floorY}); autosave is disabled until /bot mobility preview clear. " +
                   "Connect to the test server to inspect; disconnect before clearing.";
        }
        catch (Exception ex)
        {
            try
            {
                foreach (TileBackup backup in tileBackups)
                    backup.Target.CopyFrom(backup.Snapshot);
            }
            catch (Exception restoreEx)
            {
                Plugin.Log($"[mobility-test] preview rollback failed: {restoreEx}");
            }
            finally
            {
                Main.autoSave = originalAutoSave;
            }

            return $"could not build visual preview: {ex.GetType().Name}: {ex.Message}";
        }
    }

    internal static string ClearPreview()
    {
        PreviewSession? preview = _preview;
        if (preview == null)
            return "no visual mobility preview is active";
        if (Main.netMode != 2 ||
            !string.Equals(Main.worldName, "TerrariaBotTest", StringComparison.OrdinalIgnoreCase))
            return "preview can only be cleared from the TerrariaBotTest dedicated server";

        for (int i = 0; i < Main.player.Length; i++)
        {
            if (Main.player[i]?.active == true)
                return $"disconnect player slot {i} before clearing the preview";
        }

        string? activeEntity = FindActiveEntityInArena(GetArenaBounds(preview.OriginX, preview.FloorY));
        if (activeEntity != null)
            return $"preview area is occupied by {activeEntity}; clear it only after the entity leaves";

        try
        {
            RestorePreview(preview);
            Plugin.Log($"[mobility-test] visual preview cleared origin=({preview.OriginX},{preview.FloorY})");
            return $"visual preview cleared; restored {preview.TileBackups.Count} original tile cells and autosave state";
        }
        catch (Exception ex)
        {
            Plugin.Log($"[mobility-test] preview restore failed: {ex}");
            return $"preview restore failed: {ex.GetType().Name}: {ex.Message}";
        }
    }

    internal static void Shutdown()
    {
        if (_session != null)
            Stop();

        PreviewSession? preview = _preview;
        if (preview != null)
        {
            try
            {
                RestorePreview(preview);
                Plugin.Log($"[mobility-test] visual preview restored during plugin unload origin=({preview.OriginX},{preview.FloorY})");
            }
            catch (Exception ex)
            {
                Plugin.Log($"[mobility-test] visual preview cleanup during plugin unload failed: {ex}");
            }
        }
    }

    private static void RestorePreview(PreviewSession preview)
    {
        foreach (TileBackup backup in preview.TileBackups)
            backup.Target.CopyFrom(backup.Snapshot);

        Main.autoSave = preview.OriginalAutoSave;
        if (ReferenceEquals(_preview, preview))
            _preview = null;
    }

    internal static string Status()
    {
        Session? session = _session;
        PreviewSession? preview = _preview;
        if (session == null)
            return preview == null
                ? "no mobility test is running"
                : $"no mobility test is running; visual preview active at tile origin=({preview.OriginX},{preview.FloorY}); clear with /bot mobility preview clear";

        string current = session.ScenarioIndex < session.Selected.Length
            ? session.Selected[session.ScenarioIndex].Id
            : "finishing";
        int passed = session.Results.Count(result => result.Passed);
        int failed = session.Results.Count - passed;
        return $"run={session.RunId} scenario={current} completed={session.Results.Count}/{session.Selected.Length} passed={passed} failed={failed} engineTicks={session.TotalTicks}";
    }

    internal static string Stop()
    {
        Session? session = _session;
        if (session == null)
            return _preview == null
                ? "no mobility test is running"
                : "no mobility test is running; visual preview remains active, use /bot mobility preview clear to restore the area";

        try
        {
            session.TerminationReason = "stopped by /bot mobility stop command";
            SaveReport(session, "stopped-by-command");
        }
        finally
        {
            Restore(session);
        }

        return $"mobility test stopped; restored player slot and {session.TileBackups.Count} real tile cells";
    }

    /// <summary>Called on the Terraria/TShock game-update thread once per server tick.</summary>
    internal static void Update()
    {
        Session? session = _session;
        if (session == null)
            return;

        try
        {
            if (Main.netMode != 2 ||
                !string.Equals(Main.worldName, "TerrariaBotTest", StringComparison.OrdinalIgnoreCase))
            {
                Abort(session, "server mode or world changed during the run");
                return;
            }

            if (!ReferenceEquals(Main.player[session.PlayerSlot], session.Player))
            {
                Abort(session, "reserved player slot was reused while tests were running");
                return;
            }

            for (int i = 0; i < Main.player.Length; i++)
            {
                if (i != session.PlayerSlot && Main.player[i]?.active == true)
                {
                    Abort(session, $"player slot {i} became active while tests were running");
                    return;
                }
            }

            string? activeEntity = FindActiveEntityInArena(GetArenaBounds(session.OriginX, session.FloorY));
            if (activeEntity != null)
            {
                Abort(session, $"{activeEntity} entered the reserved test arena");
                return;
            }

            session.TotalTicks++;
            if (session.NeedsScenarioSetup)
            {
                SetupScenario(session);
                return;
            }

            StepScenario(session);
        }
        catch (Exception ex)
        {
            Abort(session, $"exception: {ex.GetType().Name}: {ex.Message}");
            Plugin.Log($"[mobility-test] exception: {ex}");
        }
    }

    private static void SetupScenario(Session session)
    {
        if (session.ScenarioIndex >= session.Selected.Length)
        {
            FinishRun(session);
            return;
        }

        Scenario scenario = session.Selected[session.ScenarioIndex];
        if (session.ScenarioIndex > 0)
        {
            // A fresh vanilla object per case prevents old jump/fall/liquid and
            // accessory-effect state from contaminating later scenarios.
            Player freshPlayer = CreateBarePlayer(session.PlayerSlot);
            session.Player = freshPlayer;
            Main.player[session.PlayerSlot] = freshPlayer;
        }

        ResetArena(session.OriginX, session.FloorY);
        scenario.Build(session.OriginX, session.FloorY);
        session.TerrainDiagnostic = scenario.Id == "M040-seeded-random-parkour"
            ? DescribeRandomParkourTerrain(session)
            : string.Empty;

        Player player = session.Player;
        float startCenterX = (session.OriginX + scenario.StartCenterOffset) * 16f;
        float startFootY = (session.FloorY + scenario.StartFloorDelta) * 16f;
        session.StartX = startCenterX - player.width * 0.5f;
        session.StartY = startFootY - player.height;
        session.GoalX = (session.OriginX + scenario.TargetOffset + 0.5f) * 16f;
        session.GoalY = (session.FloorY + scenario.TargetFloorDelta - 1 + 0.5f) * 16f;

        ResetPlayer(player, session.StartX, session.StartY, scenario.StartVelocityX);
        session.StartVelocityX = scenario.StartVelocityX;
        session.ScenarioFrameStartIndex = session.Frames.Count;
        session.ScenarioTicks = 0;
        session.StableArrivalTicks = 0;
        session.ScenarioStartGrounded = GenuineClientManager.IsGrounded(
            player, player.position.X, player.position.Y, player.velocity.Y);
        session.ScenarioStartUtc = DateTime.UtcNow;
        session.RecoveryReplans = 0;
        session.TotalRecoveryReplans = 0;
        session.RecoveryCauses.Clear();
        session.FirstRecoveryTick = 0;
        session.HasGroundedSample = false;
        session.LastGroundedSample = false;
        session.JumpFlightObserved = false;
        session.RouteSignature = 0UL;
        session.FailedRouteSignatures.Clear();
        session.RecoveryRouteHadJump = false;
        session.NavigationMemory = new NavigationLearningStore(rootPath: null);
        session.FailedTransitionKey = null;
        session.RouteEdges.Clear();
        session.RouteEdgeProgressIndex = 0;
        session.RoutePlanSequence = 0;
        session.TotalPlannedRouteEdges = 0;
        session.ActiveEdgeStartTick = 0;
        session.ActiveEdgeStartCenterX = startCenterX;
        session.ActiveEdgeStartFootY = startFootY;
        session.ActiveEdgeStartVelocityX = scenario.StartVelocityX;
        session.ActiveEdgeStartVelocityY = 0f;
        session.TripCheckpointCount = 0;
        session.LavaTelemetryAvailable = false;
        session.LavaContactObserved = false;
        session.HasGroundedSample = true;
        session.LastGroundedSample = session.ScenarioStartGrounded;
        session.WaypointIndex = 0;
        session.LastProgressTick = 0;
        session.LastRoutePlanTick = 0;
        session.LastProgressX = startCenterX;
        session.LastProgressY = startFootY;
        session.SteeringMemory = new GenuineSteeringMemory(DateTime.MinValue, false, false, DateTime.MinValue);
        session.DropPulseUntilTick = 0;
        session.NextDropPulseTick = 0;
        session.NeedsScenarioSetup = false;

        if (scenario.RequireNoLavaContact &&
            !TryReadPlayerBooleanField(player, "lavaWet", out _))
        {
            CompleteScenario(session, false,
                "Terraria Player.lavaWet telemetry is unavailable; lava avoidance cannot be verified");
            return;
        }

        if (scenario.RequireWorldBoundaryRejection)
        {
            NavigationMap boundaryMap = NavigationMap.Capture(
                session.OriginX + 10, session.FloorY - 6,
                session.OriginX + 20, session.FloorY + 6);
            Vector2 outsideSnapshotPose = new(
                (session.OriginX + 22) * 16f,
                session.FloorY * 16f - player.height);
            bool snapshotBoundaryBlocks =
                boundaryMap.IntersectsUnknown(outsideSnapshotPose, player.width, player.height);

            float outsideWorldX = (Main.maxTilesX + 4) * 16f;
            SurfaceRouteResult? outsideWorldRoute = SurfaceNavigator.FindRoute(
                player, outsideWorldX, session.StartY,
                0f, 0f, session.GoalX, session.GoalY,
                TargetRangeX, TargetRangeY, out string outsideWorldDiagnostic);
            if (!snapshotBoundaryBlocks || outsideWorldRoute != null)
            {
                CompleteScenario(session, false,
                    $"world boundary contract failed: snapshotBlocks={snapshotBoundaryBlocks} " +
                    $"outsideWorldRoute={(outsideWorldRoute != null)} diagnostic=({outsideWorldDiagnostic})");
                return;
            }

            session.TerrainDiagnostic =
                $"snapshotBoundaryBlocks={snapshotBoundaryBlocks} " +
                $"outsideWorldRouteRejected=true diagnostic=({outsideWorldDiagnostic})";
        }

        if (scenario.RequireTripCheckpoint)
        {
            int tripTargetTileX = session.OriginX + scenario.TargetOffset;
            int tripTargetTileY = session.FloorY + scenario.TargetFloorDelta - 1;
            session.NavigationMemory.BeginOrResumeTrip(
                "mobility-test", "stage6-trip-fixture",
                scenario.Id, tripTargetTileX, tripTargetTileY,
                orderSequence: 1,
                startCenterX, startFootY,
                ScenarioTime(session));
        }

        if (scenario.SeedSafeSpotFallback)
        {
            const string safeSpotWorld = "stage5-safe-surface-fixture";
            float newestSafeX = (session.OriginX + 16.5f) * 16f;
            float olderSafeX = (session.OriginX + 5.5f) * 16f;
            float safeFootY = startFootY;

            session.NavigationMemory.RecordLandingOutcome(
                "mobility-test", safeSpotWorld,
                newestSafeX, safeFootY, "Fall",
                success: true, utcNow: ScenarioTime(session), grounded: true);
            session.NavigationMemory.RecordLandingOutcome(
                "mobility-test", safeSpotWorld,
                olderSafeX, safeFootY, "Walk",
                success: true, utcNow: ScenarioTime(session).AddMinutes(-10),
                grounded: true);

            IReadOnlyList<NavigationSafeSpot> safeSpots =
                session.NavigationMemory.GetSafeSpots(
                    "mobility-test", safeSpotWorld, maxCount: 16,
                    utcNow: ScenarioTime(session));
            if (safeSpots.Count < 2 ||
                Math.Abs(safeSpots[0].CenterX - newestSafeX) > 1f)
            {
                CompleteScenario(session, false,
                    "safe-surface memory did not return both platforms in newest-first order");
                return;
            }

            if (!SurfaceNavigator.TryFindSafeRecoveryRoute(
                    player,
                    player.position.X,
                    player.position.Y,
                    player.velocity.X,
                    player.velocity.Y,
                    safeSpots,
                    session.NavigationMemory.GetSnapshot("mobility-test", safeSpotWorld),
                    out NavigationSafeSpot selectedSafeSpot,
                    out Microsoft.Xna.Framework.Point safeTarget,
                    out SurfaceRouteResult? recoveryRoute,
                    out string recoveryDiagnostic) ||
                recoveryRoute == null)
            {
                CompleteScenario(session, false,
                    $"no remembered safe platform was reachable: {recoveryDiagnostic}");
                return;
            }

            if (Math.Abs(selectedSafeSpot.CenterX - olderSafeX) > 1f)
            {
                CompleteScenario(session, false,
                    $"recovery selected the wrong safe surface: ({selectedSafeSpot.CenterX:0.0},{selectedSafeSpot.FootY:0.0})");
                return;
            }

            session.GoalX = safeTarget.X * 16f + 8f;
            session.GoalY = safeTarget.Y * 16f + 8f;
            session.TerrainDiagnostic =
                $"newestUnsafeSafeSurface=({newestSafeX:0.0},{safeFootY:0.0}) " +
                $"selectedOlderSafeSurface=({selectedSafeSpot.CenterX:0.0},{selectedSafeSpot.FootY:0.0}) " +
                $"routePoints={recoveryRoute.Waypoints.Count}";
        }

        if (scenario.SeedVisitedFrontier)
        {
            int originTileX = (int)Math.Floor(startCenterX / 16f);
            int originTileY = (int)Math.Floor(
                (startFootY - player.height * 0.5f) / 16f);
            const string frontierWorld = "stage4-frontier-fixture";

            NavigationFrontierCandidate[] beforeVisit =
                session.NavigationMemory.GetFrontierCandidates(
                    "mobility-test", frontierWorld,
                    originTileX, originTileY, ScenarioTime(session)).ToArray();
            if (beforeVisit.Length == 0)
            {
                CompleteScenario(session, false,
                    "frontier planner returned no candidate before the visited-sector fixture");
                return;
            }

            NavigationFrontierCandidate exploredFrontier = beforeVisit[0];
            session.NavigationMemory.RecordFrontierVisited(
                "mobility-test", frontierWorld,
                exploredFrontier.X, exploredFrontier.Y,
                ScenarioTime(session));

            NavigationFrontierCandidate[] afterVisit =
                session.NavigationMemory.GetFrontierCandidates(
                    "mobility-test", frontierWorld,
                    originTileX, originTileY,
                    ScenarioTime(session).AddMinutes(1)).ToArray();
            NavigationFrontierCandidate[] nextFrontiers = afterVisit
                .Where(candidate =>
                    candidate.X > originTileX &&
                    candidate.X != exploredFrontier.X &&
                    Math.Sqrt(
                        Math.Pow(candidate.X - exploredFrontier.X, 2) +
                        Math.Pow(candidate.Y - exploredFrontier.Y, 2)) >= 18d)
                .Take(1)
                .ToArray();
            if (nextFrontiers.Length == 0)
            {
                CompleteScenario(session, false,
                    "frontier planner did not find an unvisited sector beyond the explored footprint");
                return;
            }

            NavigationFrontierCandidate nextFrontier = nextFrontiers[0];
            session.GoalX = nextFrontier.X * 16f + 8f;
            session.GoalY = nextFrontier.Y * 16f + 8f;
            session.TerrainDiagnostic =
                $"frontierOrigin=({originTileX},{originTileY}) " +
                $"previouslyVisited=({exploredFrontier.X},{exploredFrontier.Y}) " +
                $"selected=({nextFrontier.X},{nextFrontier.Y})";
        }

        if (scenario.SeedFailedFirstTransition)
        {
            SurfaceRouteResult? baselineRoute = SurfaceNavigator.FindRoute(
                player,
                player.position.X,
                player.position.Y,
                player.velocity.X,
                player.velocity.Y,
                session.GoalX,
                session.GoalY,
                TargetRangeX,
                TargetRangeY,
                out string baselineDiagnostic);
            if (baselineRoute == null || baselineRoute.TransitionEdges.Count == 0)
            {
                CompleteScenario(session, false,
                    $"could not seed the baseline graph edge for detour test: {baselineDiagnostic}");
                return;
            }

            SurfaceRouteEdge failedTransition = baselineRoute.TransitionEdges[0];
            session.FailedTransitionKey = NavigationLearningStore.TransitionKey(
                failedTransition.FromCenterX, failedTransition.FromFootY,
                failedTransition.ToCenterX, failedTransition.ToFootY,
                failedTransition.MoveKind.ToString());
            session.NavigationMemory.RecordTransitionOutcome(
                "mobility-test", "stage3-detour-fixture",
                failedTransition.FromCenterX, failedTransition.FromFootY,
                failedTransition.ToCenterX, failedTransition.ToFootY,
                failedTransition.MoveKind.ToString(), success: false,
                utcNow: ScenarioTime(session));
        }

        SurfaceRouteResult? route = SurfaceNavigator.FindRoute(
            player,
            player.position.X,
            player.position.Y,
            player.velocity.X,
            player.velocity.Y,
            session.GoalX,
            session.GoalY,
            TargetRangeX,
            TargetRangeY,
            out string diagnostic,
            session.NavigationMemory.GetSnapshot("mobility-test", "stage3-detour-fixture"),
            allowEngineVerifiedJumps: session.Selected[session.ScenarioIndex].RequireEngineVerifiedJumpCandidates,
            forceEngineVerifiedJumpCandidates: session.Selected[session.ScenarioIndex].RequireEngineVerifiedJumpCandidates);
        if (session.Selected[session.ScenarioIndex].RequireTripCheckpoint)
        {
            session.NavigationMemory.RecordTripObservation(
                "mobility-test", "stage6-trip-fixture",
                orderSequence: 1,
                player.position.X + player.width * 0.5f,
                player.position.Y + player.height,
                replanned: true,
                utcNow: ScenarioTime(session));
        }

        session.RouteFound = route != null;
        session.RouteDiagnostic = diagnostic;
        session.ExpandedNodes = route?.ExpandedNodes ?? 0;
        session.RoutePathTrace = route?.PathTrace ?? string.Empty;
        session.Waypoints = route?.Waypoints.ToList() ?? [];
        session.RouteEdges = route?.TransitionEdges.ToList() ?? [];
        session.RouteSignature = CalculateRouteSignature(session.Waypoints);
        if (scenario.RequireAvoidFailedTransition &&
            (session.FailedTransitionKey == null ||
             RouteContainsTransition(
                 session.RouteEdges, session.FailedTransitionKey)))
        {
            CompleteScenario(session, false,
                "planner reused a directed transition that was explicitly marked as failed");
            return;
        }
        session.RouteIntermediateSegment = route?.IsIntermediateSegment ?? false;
        if (scenario.RequireEngineVerifiedJumpCandidates &&
            (route == null || !route.IsEngineVerificationSegment ||
             route.EngineVerifiedCandidateEdges != 1))
        {
            CompleteScenario(session, false,
                $"engine-oracle route was not isolated to exactly one provisional jump segment: " +
                $"route={(route != null)} engineSegment={route?.IsEngineVerificationSegment ?? false} " +
                $"candidates={route?.EngineVerifiedCandidateEdges ?? 0} diagnostic=({diagnostic})");
            return;
        }
        session.LastProgressWaypointIndex = 0;
        session.LastBestWaypointDistance = route != null && session.Waypoints.Count > 0
            ? GetActiveWaypointDistance(session, player)
            : float.PositiveInfinity;

        if (scenario.RequirePartialFrontierRoute)
        {
            if (route != null)
            {
                string unexpectedEdges = string.Join(";", route.TransitionEdges.Select(edge =>
                    $"{edge.MoveKind}{(edge.RequiresEngineConfirmation ? "[engine]" : string.Empty)}:" +
                    $"{edge.FromCenterX:0.0},{edge.FromFootY:0.0}>" +
                    $"{edge.ToCenterX:0.0},{edge.ToFootY:0.0}" +
                    $" contact={edge.EffectiveLandingCenterX:0.0},{edge.EffectiveLandingFootY:0.0}"));
                string unexpectedWaypoints = string.Join(";", route.Waypoints.Select(waypoint =>
                    $"{waypoint.MoveKind}@{waypoint.CenterX:0.0},{waypoint.FootY:0.0}"));
                CompleteScenario(session, false,
                    "strict full-route search unexpectedly crossed the eleven-tile negative-control gap: " +
                    $"diagnostic=({diagnostic}) path=[{route.PathTrace}] " +
                    $"edges=[{unexpectedEdges}] waypoints=[{unexpectedWaypoints}]");
                return;
            }

            string strictFullRouteDiagnostic = session.RouteDiagnostic;
            bool strictGraphDiagnosticComplete =
                strictFullRouteDiagnostic.Contains("nearestReachable=", StringComparison.Ordinal) &&
                strictFullRouteDiagnostic.Contains("rejectedFrontier=", StringComparison.Ordinal) &&
                strictFullRouteDiagnostic.Contains("goalStances(reachable/total)=", StringComparison.Ordinal);
            if (!strictGraphDiagnosticComplete)
            {
                CompleteScenario(session, false,
                    $"strict graph diagnostic is incomplete: ({strictFullRouteDiagnostic})");
                return;
            }

            SurfaceRouteResult? frontier = SurfaceNavigator.FindRoute(
                player,
                player.position.X,
                player.position.Y,
                player.velocity.X,
                player.velocity.Y,
                session.GoalX,
                session.GoalY,
                TargetRangeX,
                TargetRangeY,
                out string partialDiagnostic,
                session.NavigationMemory.GetSnapshot("mobility-test", "stage3-detour-fixture"),
                allowPartialFrontier: true);

            float gapStartX = session.OriginX * 16f + 4f * 16f;
            float maximumSafeFrontierCenterX = gapStartX - player.width * 0.5f + 1f;
            bool frontierBeforeGap = frontier != null &&
                frontier.TransitionEdges.Count > 0 &&
                frontier.TransitionEdges[^1].ToCenterX <= maximumSafeFrontierCenterX + 0.1f;
            bool movedForward = frontier != null &&
                frontier.TransitionEdges.Count > 0 &&
                frontier.TransitionEdges[^1].ToCenterX >
                    startCenterX + SurfaceNavigatorMinimumFrontierProgressPixels;

            if (frontier == null || !frontier.IsIntermediateSegment ||
                frontier.Waypoints.Count == 0 || !frontierBeforeGap || !movedForward)
            {
                CompleteScenario(session, false,
                    $"partial frontier contract failed: route={(frontier != null)} " +
                    $"intermediate={frontier?.IsIntermediateSegment ?? false} " +
                    $"edges={frontier?.TransitionEdges.Count ?? 0} " +
                    $"beforeGap={frontierBeforeGap} forward={movedForward} " +
                    $"last={(frontier != null && frontier.TransitionEdges.Count > 0 ? frontier.TransitionEdges[^1].ToCenterX.ToString("0.0") : "n/a")} " +
                    $"gapLimit={maximumSafeFrontierCenterX:0.0} diagnostic=({partialDiagnostic})");
                return;
            }

            SurfaceRouteEdge lastFrontierEdge = frontier.TransitionEdges[^1];
            // This dedicated scenario changes its success envelope to the
            // validated frontier and then traverses the returned segment using
            // the same genuine Player.Update loop as every other positive case.
            // The production manager retains the original goal and replans
            // immediately after this intermediate segment is consumed.
            session.GoalX = lastFrontierEdge.ToCenterX;
            session.GoalY = lastFrontierEdge.ToFootY - player.height * 0.5f;
            // RouteFound remains false: the complete target is still unreachable.
            session.RouteDiagnostic =
                $"strict full route rejected: ({strictFullRouteDiagnostic}); " +
                $"validated partial frontier: ({partialDiagnostic})";
            session.ExpandedNodes = frontier.ExpandedNodes;
            session.RoutePathTrace = frontier.PathTrace;
            session.Waypoints = frontier.Waypoints.ToList();
            session.RouteEdges = frontier.TransitionEdges.ToList();
            session.RouteEdgeProgressIndex = 0;
            BeginEngineEdgeAudit(session, player);
            session.RouteSignature = CalculateRouteSignature(session.Waypoints);
            session.WaypointIndex = 0;
            session.RouteIntermediateSegment = false;
            session.LastProgressWaypointIndex = 0;
            session.LastBestWaypointDistance = GetActiveWaypointDistance(session, player);
            session.TerrainDiagnostic =
                $"strictFullRouteRejected=true partialFrontierValidated=true " +
                $"frontier=({lastFrontierEdge.ToCenterX:0.0},{lastFrontierEdge.ToFootY:0.0}) " +
                $"gapStartX={gapStartX:0.0}";
            Plugin.Log($"[mobility-test] scenario={scenario.Id} planned validated partial segment " +
                       $"waypoints={session.Waypoints.Count} expanded={frontier.ExpandedNodes} " +
                       $"frontier=({lastFrontierEdge.ToCenterX:0.0},{lastFrontierEdge.ToFootY:0.0})");
            return;
        }

        if (!scenario.ExpectRoute)
        {
            CompleteScenario(session, route == null,
                route == null ? "planner correctly rejected unreachable geometry" : "planner admitted a route through unreachable geometry");
            return;
        }

        if (route == null)
        {
            CompleteScenario(session, false, $"planner returned no route: {diagnostic}");
            return;
        }

        if (scenario.RequireRunUp &&
            (!session.Waypoints.Any(waypoint => waypoint.MoveKind == SurfaceMoveKind.RunUpStart) ||
             !session.Waypoints.Any(waypoint => waypoint.MoveKind == SurfaceMoveKind.RunUp)))
        {
            CompleteScenario(session, false,
                "planner reached the goal without preserving a supported partial run-up waypoint");
            return;
        }
        if (scenario.RequireNoRunUp &&
            session.Waypoints.Any(waypoint => waypoint.MoveKind is SurfaceMoveKind.RunUpStart or SurfaceMoveKind.RunUp))
        {
            CompleteScenario(session, false,
                "planner inserted a run-up waypoint although the source surface cannot support one");
            return;
        }

        if (scenario.RequireClimb &&
            !session.Waypoints.Any(waypoint => waypoint.MoveKind == SurfaceMoveKind.Climb))
        {
            CompleteScenario(session, false, "planner returned a route without a genuine rope-climb edge");
            return;
        }

        if (scenario.RequireRopeExitJump)
        {
            int lastClimbIndex = session.Waypoints.FindLastIndex(
                waypoint => waypoint.MoveKind == SurfaceMoveKind.Climb);
            bool hasRopeExitJump = lastClimbIndex >= 0 &&
                session.Waypoints.Skip(lastClimbIndex + 1)
                    .Any(waypoint => waypoint.MoveKind == SurfaceMoveKind.Jump);
            if (!hasRopeExitJump)
            {
                CompleteScenario(session, false,
                    "planner returned no jump edge after the final rope-climb waypoint");
                return;
            }
        }

        BeginEngineEdgeAudit(session, player);
        Plugin.Log($"[mobility-test] scenario={scenario.Id} tickLimit={scenario.TickLimit} planned waypoints={session.Waypoints.Count} expanded={route.ExpandedNodes} surfaces={route.SurfaceCount} startedAirborne={route.StartedAirborne}");
    }

    private static void StepScenario(Session session)
    {
        Scenario scenario = session.Selected[session.ScenarioIndex];
        Player player = session.Player;
        session.ScenarioTicks++;
        bool previouslyGrounded = session.HasGroundedSample && session.LastGroundedSample;
        scenario.BeforeTick?.Invoke(session.OriginX, session.FloorY, session.ScenarioTicks);

        AdapterInput input = GetNextInput(session);
        int observedWaypointIndex = session.WaypointIndex;
        SurfaceWaypoint? observedWaypoint = observedWaypointIndex < session.Waypoints.Count
            ? session.Waypoints[observedWaypointIndex]
            : null;

        player.controlLeft = input.Left;
        player.controlRight = input.Right;
        player.controlUp = input.Up;
        player.controlDown = input.Down;
        player.controlJump = input.Jump;
        bool groundedBeforeUpdate = GenuineClientManager.IsGrounded(
            player, player.position.X, player.position.Y, player.velocity.Y);
        float footYBeforeUpdate = player.position.Y + player.height;
        float centerXBeforeUpdate = player.position.X + player.width * 0.5f;
        player.controlUseItem = false;
        player.controlUseTile = false;

        // This is the original game method on the original Terraria.Player object.
        // It is called exactly once here, then the slot is hidden from the server's
        // ordinary player loop so the test character cannot receive a second update.
        player.active = true;
        try
        {
            player.Update(session.PlayerSlot);
        }
        finally
        {
            player.active = false;
        }

        bool groundedAfterUpdate = GenuineClientManager.IsGrounded(
            player, player.position.X, player.position.Y, player.velocity.Y);
        if (TryReadPlayerBooleanField(player, "lavaWet", out bool lavaWet))
        {
            session.LavaTelemetryAvailable = true;
            session.LavaContactObserved |= lavaWet;
        }
        session.HasGroundedSample = true;
        session.LastGroundedSample = groundedAfterUpdate;

        float centerX = player.position.X + player.width * 0.5f;
        float feetY = player.position.Y + player.height;
        Scenario activeScenario = session.Selected[session.ScenarioIndex];
        if (activeScenario.RequireTripCheckpoint)
        {
            session.NavigationMemory.RecordTripObservation(
                "mobility-test", "stage6-trip-fixture",
                orderSequence: 1, centerX, feetY,
                utcNow: ScenarioTime(session));
        }
        bool goalEnvelopeReached = groundedAfterUpdate &&
            Math.Abs(session.GoalX - centerX) <= TargetRangeX &&
            Math.Abs(session.GoalY - (player.position.Y + player.height * 0.5f)) <= TargetRangeY;
        GenuineRecoveryCause recoveryCause = GenuineRecoveryCause.None;
        if (!player.dead && player.statLife > 0 &&
            observedWaypoint is SurfaceWaypoint activeWaypoint &&
            !goalEnvelopeReached)
        {
            float waypointCenterY = activeWaypoint.FootY - player.height * 0.5f;
            bool lowerWalkDeparture = activeWaypoint.MoveKind == SurfaceMoveKind.Walk &&
                GenuineClientSteering.ShouldWalkOffSupportForLowerWalkWaypoint(
                    walkWaypoint: true,
                    grounded: groundedBeforeUpdate || previouslyGrounded,
                    currentCenterY: footYBeforeUpdate - player.height * 0.5f,
                    targetCenterY: waypointCenterY,
                    horizontalDelta: activeWaypoint.CenterX - centerXBeforeUpdate);
            // Treat support loss as a planned jump only after the original
            // Player.Update reports actual upward take-off. A held Jump key
            // while walking off an edge is not a successful jump.
            if (activeWaypoint.MoveKind == SurfaceMoveKind.Jump &&
                !groundedAfterUpdate &&
                player.velocity.Y < -0.15f &&
                (input.Jump || session.SteeringMemory.JumpHeld ||
                 session.SteeringMemory.JumpAirborne))
                session.JumpFlightObserved = true;

            bool expectedSupportLoss =
                (activeWaypoint.MoveKind == SurfaceMoveKind.Jump && session.JumpFlightObserved) ||
                activeWaypoint.MoveKind is SurfaceMoveKind.Fall or
                    SurfaceMoveKind.DropThrough or SurfaceMoveKind.Climb ||
                lowerWalkDeparture;

            bool unexpectedJumpLanding = GenuineClientSteering.IsUnexpectedJumpLanding(
                jumpWaypoint: activeWaypoint.MoveKind == SurfaceMoveKind.Jump,
                jumpWasAirborne: session.JumpFlightObserved,
                grounded: groundedAfterUpdate,
                currentCenterX: centerX,
                currentFootY: feetY,
                targetCenterX: activeWaypoint.CenterX,
                targetFootY: activeWaypoint.FootY);

            float recoveryWaypointDistance = GetActiveWaypointDistance(session, player);
            if (session.WaypointIndex != session.LastProgressWaypointIndex ||
                GenuineClientSteering.IsMeaningfulWaypointProgress(
                    session.LastBestWaypointDistance, recoveryWaypointDistance))
            {
                session.LastProgressWaypointIndex = session.WaypointIndex;
                session.LastBestWaypointDistance = recoveryWaypointDistance;
                session.LastProgressTick = session.ScenarioTicks;
                session.LastProgressX = centerX;
                session.LastProgressY = feetY;
            }

            DateTime lastProgressUtc = ScenarioTimeForTick(session, session.LastProgressTick);
            recoveryCause = GenuineClientSteering.DetectRecoveryCause(
                new GenuineRecoveryObservation(
                    MovementExpected: true,
                    AdapterBlocked: false,
                    PreviouslyGrounded: previouslyGrounded,
                    Grounded: groundedAfterUpdate,
                    ExpectedSupportLoss: expectedSupportLoss,
                    JumpWaypoint: activeWaypoint.MoveKind == SurfaceMoveKind.Jump,
                    JumpHeld: session.SteeringMemory.JumpHeld,
                    JumpAirborne: session.JumpFlightObserved,
                    JumpStartedUtc: session.SteeringMemory.JumpStartedUtc,
                    LastProgressUtc: lastProgressUtc,
                    Now: ScenarioTime(session),
                    UnexpectedJumpLanding: unexpectedJumpLanding));
        }

        // Match the live controller: retain the current airborne trajectory and
        // wait for a real landing before constructing a new supported-surface route.
        if (session.PendingSupportRecovery && groundedAfterUpdate)
        {
            session.PendingSupportRecovery = false;
            recoveryCause = GenuineRecoveryCause.UnexpectedSupportLoss;
        }
        else if (recoveryCause == GenuineRecoveryCause.UnexpectedSupportLoss && !groundedAfterUpdate)
        {
            session.PendingSupportRecovery = true;
            recoveryCause = GenuineRecoveryCause.None;
        }

        string recoveryDiagnostic = recoveryCause.ToString();
        if (recoveryCause != GenuineRecoveryCause.None)
        {
            if ((recoveryCause is GenuineRecoveryCause.StalledWaypoint or
                 GenuineRecoveryCause.FailedJumpTakeoff or
                 GenuineRecoveryCause.UnexpectedJumpLanding) &&
                observedWaypoint is SurfaceWaypoint failedWaypoint &&
                TryGetFailedScenarioTransition(
                    session.RouteEdges, session.RouteEdgeProgressIndex,
                    failedWaypoint, centerX, feetY,
                    out SurfaceRouteEdge failedTransition))
            {
                session.NavigationMemory.RecordTransitionOutcome(
                    "mobility-test", "stage3-detour-fixture",
                    failedTransition.FromCenterX, failedTransition.FromFootY,
                    failedTransition.ToCenterX, failedTransition.ToFootY,
                    failedTransition.MoveKind.ToString(), success: false,
                    utcNow: ScenarioTime(session),
                    failureReason: recoveryCause.ToString(),
                    failureCenterX: centerX, failureFootY: feetY);
                RecordEngineEdgeFailure(
                    session, player, failedTransition, recoveryCause.ToString());
            }

            if (observedWaypoint is SurfaceWaypoint landingFailureWaypoint)
            {
                session.NavigationMemory.RecordLandingOutcome(
                    "mobility-test", "stage3-detour-fixture",
                    landingFailureWaypoint.CenterX, landingFailureWaypoint.FootY,
                    landingFailureWaypoint.MoveKind.ToString(), success: false,
                    utcNow: ScenarioTime(session),
                    failureReason: recoveryCause.ToString(),
                    failureCenterX: centerX, failureFootY: feetY);
            }

            session.RecoveryCauses.Add(recoveryCause);
            if (session.FirstRecoveryTick == 0)
                session.FirstRecoveryTick = session.ScenarioTicks;

            bool repeatedFailedRoute = session.RouteSignature != 0UL &&
                session.FailedRouteSignatures.Contains(session.RouteSignature);
            if (session.RouteSignature != 0UL && !repeatedFailedRoute)
            {
                if (session.FailedRouteSignatures.Count >= 32)
                    session.FailedRouteSignatures.Clear();
                session.FailedRouteSignatures.Add(session.RouteSignature);
            }

            if (GenuineClientSteering.ShouldEscalateRecovery(
                session.RecoveryReplans, repeatedFailedRoute))
            {
                session.Frames.Add(CreateMobilityFrame(
                    scenario, session, player, observedWaypointIndex, observedWaypoint,
                    footYBeforeUpdate, input, groundedBeforeUpdate, groundedAfterUpdate,
                    recoveryDiagnostic));
                CompleteScenario(session, false,
                    $"tactical recovery exhausted cause={recoveryCause} attempts={session.RecoveryReplans} repeatedRoute={repeatedFailedRoute}");
                return;
            }

            session.RecoveryReplans++;
            session.TotalRecoveryReplans++;
            if (recoveryCause is GenuineRecoveryCause.FailedJumpTakeoff or
                GenuineRecoveryCause.UnexpectedJumpLanding)
            {
                // Preserve an explicit cooldown after a failed takeoff/landing.
                // Replanning is from the current vanilla pose; no position reset occurs.
                session.SteeringMemory = new GenuineSteeringMemory(
                    ScenarioTime(session) + GenuineClientSteering.FailedJumpTakeoffTimeout,
                    false, false, DateTime.MinValue);
                session.JumpFlightObserved = false;
            }
            else if (recoveryCause == GenuineRecoveryCause.UnexpectedSupportLoss)
            {
                session.JumpFlightObserved = false;
            }

            if (!Replan(session))
            {
                session.Frames.Add(CreateMobilityFrame(
                    scenario, session, player, observedWaypointIndex, observedWaypoint,
                    footYBeforeUpdate, input, groundedBeforeUpdate, groundedAfterUpdate,
                    recoveryDiagnostic));
                CompleteScenario(session, false,
                    $"replan after tactical recovery cause={recoveryCause} failed: {session.RouteDiagnostic}");
                return;
            }

            session.RecoveryRouteHadJump |= session.Waypoints.Any(
                waypoint => waypoint.MoveKind == SurfaceMoveKind.Jump);
            session.LastProgressTick = session.ScenarioTicks;
            session.LastProgressX = centerX;
            session.LastProgressY = feetY;
            session.LastProgressWaypointIndex = session.WaypointIndex;
            session.LastBestWaypointDistance = GetActiveWaypointDistance(session, player);
        }

        session.Frames.Add(CreateMobilityFrame(
            scenario, session, player, observedWaypointIndex, observedWaypoint,
            footYBeforeUpdate, input, groundedBeforeUpdate, groundedAfterUpdate,
            recoveryDiagnostic));

        if (player.dead || player.statLife <= 0)
        {
            CompleteScenario(session, false, "the vanilla player died during traversal");
            return;
        }

        bool arrived = goalEnvelopeReached;

        bool stopped = Math.Abs(player.velocity.X) <= 0.8f &&
                       Math.Abs(player.velocity.Y) <= 0.65f;
        session.StableArrivalTicks = arrived && stopped ? session.StableArrivalTicks + 1 : 0;
        bool stableLandingSatisfied = scenario.StableLandingTicks <= 0 ||
            session.StableArrivalTicks >= scenario.StableLandingTicks;
        if (arrived && (!scenario.RequireStopped || stopped) && stableLandingSatisfied)
        {
            CompleteScenario(session, true,
                "real Player.Update reached the target, landed, and satisfied the stop/stability condition");
            return;
        }

        float currentWaypointDistance = GetActiveWaypointDistance(session, player);
        if (session.WaypointIndex != session.LastProgressWaypointIndex ||
            GenuineClientSteering.IsMeaningfulWaypointProgress(
                session.LastBestWaypointDistance, currentWaypointDistance))
        {
            session.LastProgressWaypointIndex = session.WaypointIndex;
            session.LastBestWaypointDistance = currentWaypointDistance;
            session.LastProgressTick = session.ScenarioTicks;
            session.LastProgressX = centerX;
            session.LastProgressY = feetY;
        }

        if (session.ScenarioTicks >= scenario.TickLimit)
            CompleteScenario(session, false, $"timed out after {scenario.TickLimit} real engine ticks");
    }

    private static MobilityFrame CreateMobilityFrame(
        Scenario scenario,
        Session session,
        Player player,
        int waypointIndex,
        SurfaceWaypoint? waypoint,
        float footYBeforeUpdate,
        AdapterInput input,
        bool groundedBeforeUpdate,
        bool groundedAfterUpdate,
        string recoveryDiagnostic)
    {
        float? waypointCenterX = waypoint?.CenterX;
        float? waypointFootY = waypoint?.FootY;
        float? waypointDistance = null;
        if (waypoint is SurfaceWaypoint activeWaypoint)
        {
            float dx = activeWaypoint.CenterX - (player.position.X + player.width * 0.5f);
            float dy = activeWaypoint.FootY - player.height * 0.5f -
                       (player.position.Y + player.height * 0.5f);
            waypointDistance = MathF.Sqrt(dx * dx + dy * dy);
        }

        return new MobilityFrame(
            scenario.Id,
            session.ScenarioTicks,
            footYBeforeUpdate,
            player.position.X,
            player.position.Y,
            player.velocity.X,
            player.velocity.Y,
            input.Left,
            input.Right,
            input.Up,
            input.Down,
            input.Jump,
            groundedBeforeUpdate,
            groundedAfterUpdate,
            TryReadPlayerBooleanField(player, "lavaWet", out bool lavaWet) && lavaWet,
            waypointIndex,
            waypointCenterX,
            waypointFootY,
            waypoint?.MoveKind.ToString(),
            waypointDistance,
            recoveryDiagnostic,
            session.GoalX,
            session.GoalY);
    }

    private static AdapterInput GetNextInput(Session session)
    {
        Player player = session.Player;
        float centerX = player.position.X + player.width * 0.5f;
        float centerY = player.position.Y + player.height * 0.5f;
        float feetY = player.position.Y + player.height;
        bool grounded = GenuineClientManager.IsGrounded(
            player, player.position.X, player.position.Y, player.velocity.Y);

        for (int consumed = 0;
             consumed < 3 && session.WaypointIndex < session.Waypoints.Count;
             consumed++)
        {
            SurfaceWaypoint waypoint = session.Waypoints[session.WaypointIndex];
            float dx = waypoint.CenterX - centerX;
            float dy = waypoint.FootY - feetY;
            float horizontalTolerance = waypoint.MoveKind switch
            {
                SurfaceMoveKind.RunUpStart => 6f,
                SurfaceMoveKind.RunUp => 10f,
                SurfaceMoveKind.Takeoff => 6f,
                SurfaceMoveKind.Climb => GenuineClientSteering.ClimbHorizontalArrivalTolerance,
                _ => GenuineClientSteering.WaypointHorizontalArrivalTolerance
            };
            float verticalTolerance = waypoint.MoveKind is SurfaceMoveKind.Jump or SurfaceMoveKind.Fall or SurfaceMoveKind.DropThrough
                ? 12f
                : 8f;

            bool reached = Math.Abs(dx) <= horizontalTolerance &&
                           Math.Abs(dy) <= verticalTolerance;
            if (waypoint.MoveKind == SurfaceMoveKind.RunUp)
            {
                int launchDirection = session.WaypointIndex + 1 < session.Waypoints.Count &&
                                      session.Waypoints[session.WaypointIndex + 1].MoveKind == SurfaceMoveKind.Jump
                    ? Math.Sign(session.Waypoints[session.WaypointIndex + 1].CenterX - waypoint.CenterX)
                    : Math.Sign(dx);
                reached = GenuineClientSteering.IsRunUpReady(
                    dx, dy, player.velocity.X, launchDirection, grounded,
                    waypoint.MinimumLaunchSpeed > 0f
                        ? waypoint.MinimumLaunchSpeed
                        : GenuineClientSteering.MinimumRunUpLaunchSpeed);
            }
            else if (waypoint.MoveKind == SurfaceMoveKind.RunUpStart)
            {
                reached = GenuineClientSteering.IsRunUpStartReady(dx, dy, grounded);
            }
            else if (waypoint.MoveKind == SurfaceMoveKind.Takeoff)
            {
                reached = GenuineClientSteering.IsTakeoffReady(
                    dx, dy, grounded,
                    onRope: SurfaceNavigator.IsPlayerOnRope(
                        player, player.position.X, player.position.Y));
            }

            if (waypoint.MoveKind is SurfaceMoveKind.Jump or SurfaceMoveKind.Fall or SurfaceMoveKind.DropThrough)
                reached &= grounded;

            if (waypoint.MoveKind == SurfaceMoveKind.Climb)
                reached &= Math.Abs(player.velocity.Y) < 1.5f || Math.Abs(dy) <= 8f;

            if (!reached)
                break;

            if (session.Selected[session.ScenarioIndex].RequireTripCheckpoint)
            {
                session.NavigationMemory.RecordTripObservation(
                    "mobility-test", "stage6-trip-fixture",
                    orderSequence: 1, centerX, feetY,
                    confirmedWaypoint: true,
                    utcNow: ScenarioTime(session));
            }

            if (waypoint.MoveKind is not (SurfaceMoveKind.RunUpStart or SurfaceMoveKind.RunUp or SurfaceMoveKind.Takeoff) &&
                TryGetScenarioTransitionIndex(
                    session.RouteEdges, waypoint, session.RouteEdgeProgressIndex,
                    out int completedEdgeIndex))
            {
                for (int edgeIndex = session.RouteEdgeProgressIndex;
                     edgeIndex <= completedEdgeIndex;
                     edgeIndex++)
                {
                    SurfaceRouteEdge transition = session.RouteEdges[edgeIndex];
                    session.NavigationMemory.RecordTransitionOutcome(
                        "mobility-test", "stage3-detour-fixture",
                        transition.FromCenterX, transition.FromFootY,
                        transition.ToCenterX, transition.ToFootY,
                        transition.MoveKind.ToString(), success: true,
                        utcNow: ScenarioTime(session));
                }

                RecordEngineEdgeSuccess(
                    session, player, completedEdgeIndex);
                session.RouteEdgeProgressIndex = completedEdgeIndex + 1;
            }

            if (waypoint.MoveKind is not (SurfaceMoveKind.RunUpStart or SurfaceMoveKind.RunUp or SurfaceMoveKind.Takeoff))
            {
                session.NavigationMemory.RecordLandingOutcome(
                    "mobility-test", "stage3-detour-fixture",
                    waypoint.CenterX, waypoint.FootY,
                    waypoint.MoveKind.ToString(), success: true,
                    utcNow: ScenarioTime(session), grounded: grounded);
            }

            session.WaypointIndex++;
            session.RecoveryReplans = 0;
            session.FailedRouteSignatures.Clear();
            session.JumpFlightObserved = false;
        }

        // Long routes are returned as bounded intermediate segments. Replan
        // immediately from the observed vanilla pose when one segment is
        // consumed; do not sit idle until the ordinary stuck timeout fires.
        for (int segment = 0;
             session.WaypointIndex >= session.Waypoints.Count &&
             session.RouteIntermediateSegment &&
             segment < 4;
             segment++)
        {
            if (session.Selected[session.ScenarioIndex].RequireTripCheckpoint)
            {
                session.NavigationMemory.RecordTripObservation(
                    "mobility-test", "stage6-trip-fixture",
                    orderSequence: 1,
                    centerX, feetY,
                    completedSegment: true,
                    utcNow: ScenarioTime(session));
                session.TripCheckpointCount++;
            }

            if (!Replan(session))
                return default;
        }

        bool atGoal = Math.Abs(session.GoalX - centerX) <= TargetRangeX &&
                      Math.Abs(session.GoalY - centerY) <= TargetRangeY &&
                      grounded;

        // Match GenuineClientManager: when a route segment is consumed before
        // the actual target is reached, re-plan from the observed vanilla pose.
        // The production controller refreshes a completed route after 700 ms;
        // without this, the test runner can leave the player idle at the end of
        // a valid partial route and report a false timeout.
        if (session.WaypointIndex >= session.Waypoints.Count &&
            !atGoal &&
            (session.RouteIntermediateSegment ||
             session.ScenarioTicks - session.LastRoutePlanTick >= RouteRefreshTicks))
        {
            if (!Replan(session))
                return default;
        }

        if (session.WaypointIndex >= session.Waypoints.Count)
            return default;

        SurfaceWaypoint next = session.Waypoints[session.WaypointIndex];
        if (next.MoveKind == SurfaceMoveKind.RunUp)
        {
            int launchDirection = session.WaypointIndex + 1 < session.Waypoints.Count &&
                                  session.Waypoints[session.WaypointIndex + 1].MoveKind == SurfaceMoveKind.Jump
                ? Math.Sign(session.Waypoints[session.WaypointIndex + 1].CenterX - next.CenterX)
                : Math.Sign(next.CenterX - centerX);

            return GenuineClientSteering.SteerForRunUp(
                next.CenterX - centerX,
                launchDirection,
                grounded);
        }

        if (next.MoveKind == SurfaceMoveKind.DropThrough)
        {
            // Match the live controller: brief Down-only pulse and a 900 ms
            // cooldown across successive platform layers. Jump must stay released:
            // vanilla JumpMovement treats Down+Jump as an ordinary jump once the
            // initial releaseJump gate has been cleared.
            if (grounded && session.ScenarioTicks >= session.NextDropPulseTick)
            {
                session.DropPulseUntilTick = session.ScenarioTicks +
                    GenuineClientSteering.DropThroughPulseDurationTicks;
                session.NextDropPulseTick = session.ScenarioTicks +
                    GenuineClientSteering.DropThroughCooldownTicks;
            }

            AdapterInput fall = SteerTowardWaypoint(
                session, next, centerX, centerY, grounded, jumpRequested: false);
            bool drop = session.ScenarioTicks < session.DropPulseUntilTick;
            return GenuineClientSteering.ApplyDropThroughPulse(fall, drop);
        }

        AdapterInput input = SteerTowardWaypoint(
            session,
            next,
            centerX,
            centerY,
            grounded,
            jumpRequested: GenuineClientSteering.ShouldRequestWaypointJump(
                next.MoveKind == SurfaceMoveKind.Jump,
                grounded,
                next.CenterX - centerX,
                next.FootY - feetY));

        if (next.MoveKind == SurfaceMoveKind.Climb)
        {
            float climbTargetCenterY = GenuineClientSteering.GetClimbSteeringTargetCenterY(
                next.FootY, player.height, next.CenterX - centerX);
            input = input with
            {
                Up = climbTargetCenterY < centerY,
                Down = climbTargetCenterY > centerY,
                Jump = false
            };
        }

        return input;
    }

    private static AdapterInput SteerTowardWaypoint(
        Session session,
        SurfaceWaypoint waypoint,
        float centerX,
        float centerY,
        bool grounded,
        bool jumpRequested)
    {
        Player player = session.Player;
        float dx = waypoint.CenterX - centerX;
        float baseStopDistance = waypoint.MoveKind switch
        {
            SurfaceMoveKind.RunUpStart or SurfaceMoveKind.Takeoff => 2f,
            SurfaceMoveKind.Climb => GenuineClientSteering.ClimbHorizontalStopDistance,
            SurfaceMoveKind.Jump => GenuineClientSteering.JumpHorizontalStopDistance,
            _ => 16f
        };
        float arrivalTolerance = waypoint.MoveKind switch
        {
            SurfaceMoveKind.RunUpStart or SurfaceMoveKind.Takeoff => 6f,
            SurfaceMoveKind.Climb => GenuineClientSteering.ClimbHorizontalArrivalTolerance,
            _ => GenuineClientSteering.WaypointHorizontalArrivalTolerance
        };
        float targetCenterY = waypoint.MoveKind == SurfaceMoveKind.Climb
            ? GenuineClientSteering.GetClimbSteeringTargetCenterY(
                waypoint.FootY, player.height, dx)
            : waypoint.FootY - player.height * 0.5f;
        bool walkingOffEdge = waypoint.MoveKind is SurfaceMoveKind.Fall or SurfaceMoveKind.Jump &&
            GenuineClientSteering.ShouldWalkOffEdgeForFall(
                grounded, centerY, targetCenterY, dx);
        bool walkingDownStep = GenuineClientSteering.ShouldWalkOffSupportForLowerWalkWaypoint(
            waypoint.MoveKind == SurfaceMoveKind.Walk, grounded, centerY, targetCenterY, dx);
        float verticalDelta = targetCenterY - centerY;
        bool jumpWaypoint = waypoint.MoveKind == SurfaceMoveKind.Jump;
        float stopDistance = walkingOffEdge || walkingDownStep
            ? 0f
            : jumpWaypoint
                ? GenuineClientSteering.GetWaypointSteeringStopDistance(
                    baseStopDistance, dx, player.velocity.X, arrivalTolerance,
                    verticalDelta, player.velocity.Y)
                : GenuineClientSteering.GetWaypointBrakingStopDistance(
                    baseStopDistance, dx, player.velocity.X, arrivalTolerance);
        int horizontalDirectionOverride = jumpWaypoint
            ? GenuineClientSteering.GetJumpLandingCounterSteerDirection(
                dx, player.velocity.X, verticalDelta, player.velocity.Y)
            : 0;

        bool jumpEligible = grounded ||
            (waypoint.MoveKind == SurfaceMoveKind.Jump &&
             SurfaceNavigator.IsPlayerOnRope(player, player.position.X, player.position.Y));
        GenuineSteeringPlan plan = GenuineClientSteering.Compute(
            centerX,
            waypoint.CenterX,
            player.velocity.Y,
            stopDistance,
            grounded,
            ScenarioTime(session),
            session.SteeringMemory,
            jumpRequested,
            jumpEligible,
            horizontalDirectionOverride);

        session.SteeringMemory = plan.Memory;
        return plan.Input;
    }

    private static float GetActiveWaypointDistance(Session session, Player player)
    {
        float centerX = player.position.X + player.width * 0.5f;
        float centerY = player.position.Y + player.height * 0.5f;
        float targetX = session.GoalX;
        float targetY = session.GoalY;
        if (session.WaypointIndex < session.Waypoints.Count)
        {
            SurfaceWaypoint waypoint = session.Waypoints[session.WaypointIndex];
            targetX = waypoint.CenterX;
            targetY = waypoint.FootY - player.height * 0.5f;
        }

        float dx = targetX - centerX;
        float dy = targetY - centerY;
        return MathF.Sqrt(dx * dx + dy * dy);
    }

    private static bool Replan(Session session)
    {
        Player player = session.Player;
        session.LastRoutePlanTick = session.ScenarioTicks;
        session.LastProgressTick = session.ScenarioTicks;
        session.LastProgressX = player.position.X + player.width * 0.5f;
        session.LastProgressY = player.position.Y + player.height;
        SurfaceRouteResult? route = SurfaceNavigator.FindRoute(
            player,
            player.position.X,
            player.position.Y,
            player.velocity.X,
            player.velocity.Y,
            session.GoalX,
            session.GoalY,
            TargetRangeX,
            TargetRangeY,
            out string diagnostic,
            session.NavigationMemory.GetSnapshot("mobility-test", "stage3-detour-fixture"),
            allowEngineVerifiedJumps: session.Selected[session.ScenarioIndex].RequireEngineVerifiedJumpCandidates,
            forceEngineVerifiedJumpCandidates: session.Selected[session.ScenarioIndex].RequireEngineVerifiedJumpCandidates);

        session.RouteDiagnostic = diagnostic;
        if (route == null)
        {
            session.RouteIntermediateSegment = false;
            return false;
        }

        session.Waypoints = route.Waypoints.ToList();
        session.RouteEdges = route.TransitionEdges.ToList();
        session.RouteEdgeProgressIndex = 0;
        BeginEngineEdgeAudit(session, player);
        session.RouteSignature = CalculateRouteSignature(session.Waypoints);
        session.WaypointIndex = 0;
        session.ExpandedNodes = route.ExpandedNodes;
        session.RoutePathTrace = route.PathTrace;
        session.RouteIntermediateSegment = route.IsIntermediateSegment;
        session.LastProgressWaypointIndex = 0;
        session.LastBestWaypointDistance = session.Waypoints.Count > 0
            ? GetActiveWaypointDistance(session, player)
            : float.PositiveInfinity;
        return true;
    }

    private static void BeginEngineEdgeAudit(Session session, Player player)
    {
        if (session.RouteEdges.Count == 0)
            return;

        session.RoutePlanSequence++;
        session.TotalPlannedRouteEdges += session.RouteEdges.Count;
        session.ActiveEdgeStartTick = session.ScenarioTicks;
        session.ActiveEdgeStartCenterX = player.position.X + player.width * 0.5f;
        session.ActiveEdgeStartFootY = player.position.Y + player.height;
        session.ActiveEdgeStartVelocityX = player.velocity.X;
        session.ActiveEdgeStartVelocityY = player.velocity.Y;
    }

    private static void RecordEngineEdgeSuccess(
        Session session, Player player, int completedEdgeIndex)
    {
        if (session.RouteEdges.Count == 0)
            return;

        int firstEdge = Math.Clamp(
            session.RouteEdgeProgressIndex, 0, session.RouteEdges.Count);
        int lastEdge = Math.Clamp(completedEdgeIndex, firstEdge, session.RouteEdges.Count - 1);
        if (firstEdge > lastEdge)
            return;

        SurfaceRouteEdge[] coveredEdges = session.RouteEdges
            .Skip(firstEdge)
            .Take(lastEdge - firstEdge + 1)
            .ToArray();
        SurfaceRouteEdge first = coveredEdges[0];
        SurfaceRouteEdge last = coveredEdges[^1];
        int coveredEdgeCount = coveredEdges.Length;
        int candidateEdgeCount = coveredEdges.Count(edge => edge.RequiresEngineConfirmation);
        string moveKinds = string.Join("+",
            coveredEdges.Select(edge => edge.MoveKind.ToString()).Distinct());
        string outcome = coveredEdgeCount == 1
            ? "player-update-success"
            : "player-update-segment-success";

        float endCenterX = player.position.X + player.width * 0.5f;
        float endFootY = player.position.Y + player.height;
        var evidence = new EngineEdgeObservation(
            session.Selected[session.ScenarioIndex].Id,
            session.RoutePlanSequence,
            firstEdge,
            lastEdge,
            coveredEdgeCount,
            candidateEdgeCount,
            first.FromCenterX,
            first.FromFootY,
            last.EffectiveLandingCenterX,
            last.EffectiveLandingFootY,
            moveKinds,
            candidateEdgeCount > 0,
            outcome,
            session.ActiveEdgeStartTick,
            session.ScenarioTicks,
            session.ActiveEdgeStartCenterX,
            session.ActiveEdgeStartFootY,
            session.ActiveEdgeStartVelocityX,
            session.ActiveEdgeStartVelocityY,
            endCenterX,
            endFootY,
            player.velocity.X,
            player.velocity.Y,
            "terminal waypoint of the collapsed route segment was observed after genuine Terraria.Player.Update; " +
            $"coveredEdges={coveredEdgeCount} grounded=" +
            $"{GenuineClientManager.IsGrounded(player, player.position.X, player.position.Y, player.velocity.Y)}");
        session.EngineEdges.Add(evidence);

        string evidenceKind = coveredEdgeCount == 1 ? "engine-edge" : "engine-segment";
        string range = coveredEdgeCount == 1
            ? $"edge={firstEdge}"
            : $"edges={firstEdge}..{lastEdge} covered={coveredEdgeCount}";
        Plugin.Log(
            $"[mobility-test] {evidenceKind} PASS scenario={evidence.Scenario} plan={evidence.RoutePlan} " +
            $"{range} kind={evidence.MoveKind} engineCandidates={candidateEdgeCount} " +
            $"from=({first.FromCenterX:0.0},{first.FromFootY:0.0}) " +
            $"landingContact=({last.EffectiveLandingCenterX:0.0},{last.EffectiveLandingFootY:0.0}) " +
            $"ticks={evidence.StartTick}..{evidence.EndTick} " +
            $"actual=({endCenterX:0.0},{endFootY:0.0}) " +
            $"vel=({player.velocity.X:0.00},{player.velocity.Y:0.00}) oracle=Player.Update");

        session.ActiveEdgeStartTick = session.ScenarioTicks;
        session.ActiveEdgeStartCenterX = endCenterX;
        session.ActiveEdgeStartFootY = endFootY;
        session.ActiveEdgeStartVelocityX = player.velocity.X;
        session.ActiveEdgeStartVelocityY = player.velocity.Y;
    }

    private static void RecordEngineEdgeFailure(
        Session session, Player player, SurfaceRouteEdge failedEdge, string reason)
    {
        int edgeIndex = session.RouteEdges.FindIndex(
            Math.Clamp(session.RouteEdgeProgressIndex, 0, session.RouteEdges.Count),
            edge => edge.MoveKind == failedEdge.MoveKind &&
                    Math.Abs(edge.FromCenterX - failedEdge.FromCenterX) <= 1f &&
                    Math.Abs(edge.FromFootY - failedEdge.FromFootY) <= 1f &&
                    Math.Abs(edge.ToCenterX - failedEdge.ToCenterX) <= 1f &&
                    Math.Abs(edge.ToFootY - failedEdge.ToFootY) <= 1f);
        if (edgeIndex < 0)
            edgeIndex = Math.Clamp(session.RouteEdgeProgressIndex, 0, Math.Max(0, session.RouteEdges.Count - 1));

        if (edgeIndex < 0 || edgeIndex >= session.RouteEdges.Count)
            return;

        if (session.EngineEdges.Any(item =>
                item.Scenario == session.Selected[session.ScenarioIndex].Id &&
                item.RoutePlan == session.RoutePlanSequence &&
                item.EdgeIndex == edgeIndex))
            return;

        float endCenterX = player.position.X + player.width * 0.5f;
        float endFootY = player.position.Y + player.height;
        var evidence = new EngineEdgeObservation(
            session.Selected[session.ScenarioIndex].Id,
            session.RoutePlanSequence,
            edgeIndex,
            edgeIndex,
            1,
            failedEdge.RequiresEngineConfirmation ? 1 : 0,
            failedEdge.FromCenterX,
            failedEdge.FromFootY,
            failedEdge.EffectiveLandingCenterX,
            failedEdge.EffectiveLandingFootY,
            failedEdge.MoveKind.ToString(),
            failedEdge.RequiresEngineConfirmation,
            "player-update-failure",
            session.ActiveEdgeStartTick,
            session.ScenarioTicks,
            session.ActiveEdgeStartCenterX,
            session.ActiveEdgeStartFootY,
            session.ActiveEdgeStartVelocityX,
            session.ActiveEdgeStartVelocityY,
            endCenterX,
            endFootY,
            player.velocity.X,
            player.velocity.Y,
            reason);
        session.EngineEdges.Add(evidence);
        Plugin.Log(
            $"[mobility-test] engine-edge FAIL scenario={evidence.Scenario} plan={evidence.RoutePlan} " +
            $"edge={edgeIndex} kind={evidence.MoveKind} engineCandidate={evidence.RequiresEngineConfirmation} " +
            $"from=({failedEdge.FromCenterX:0.0},{failedEdge.FromFootY:0.0}) " +
            $"graphTarget=({failedEdge.ToCenterX:0.0},{failedEdge.ToFootY:0.0}) " +
            $"landingContact=({failedEdge.EffectiveLandingCenterX:0.0},{failedEdge.EffectiveLandingFootY:0.0}) " +
            $"ticks={evidence.StartTick}..{evidence.EndTick} " +
            $"actual=({endCenterX:0.0},{endFootY:0.0}) " +
            $"vel=({player.velocity.X:0.00},{player.velocity.Y:0.00}) " +
            $"cause={reason} oracle=Player.Update");
    }

    private static bool TryGetScenarioTransitionIndex(
        IReadOnlyList<SurfaceRouteEdge> routeEdges,
        SurfaceWaypoint waypoint,
        int firstEdgeIndex,
        out int transitionIndex)
    {
        transitionIndex = -1;
        for (int index = Math.Clamp(firstEdgeIndex, 0, routeEdges.Count);
             index < routeEdges.Count;
             index++)
        {
            SurfaceRouteEdge candidate = routeEdges[index];
            if (candidate.MoveKind == waypoint.MoveKind &&
                Math.Abs(candidate.EffectiveLandingCenterX - waypoint.CenterX) <= 1f &&
                Math.Abs(candidate.EffectiveLandingFootY - waypoint.FootY) <= 1f)
            {
                transitionIndex = index;
                return true;
            }
        }

        return false;
    }

    private static bool TryGetScenarioTransitionForWaypoint(
        IReadOnlyList<SurfaceRouteEdge> routeEdges,
        SurfaceWaypoint waypoint,
        int firstEdgeIndex,
        out SurfaceRouteEdge transition)
    {
        transition = default;
        if (!TryGetScenarioTransitionIndex(
                routeEdges, waypoint, firstEdgeIndex, out int index))
            return false;

        transition = routeEdges[index];
        return true;
    }

    private static bool TryGetFailedScenarioTransition(
        IReadOnlyList<SurfaceRouteEdge> routeEdges,
        int firstEdgeIndex,
        SurfaceWaypoint failedWaypoint,
        float centerX,
        float feetY,
        out SurfaceRouteEdge transition)
    {
        if ((failedWaypoint.MoveKind is SurfaceMoveKind.Jump or
             SurfaceMoveKind.Fall or SurfaceMoveKind.DropThrough or
             SurfaceMoveKind.Climb) &&
            TryGetScenarioTransitionForWaypoint(
                routeEdges, failedWaypoint, firstEdgeIndex, out transition))
            return true;

        transition = default;
        float bestDistanceSquared = float.PositiveInfinity;
        bool found = false;
        for (int edgeIndex = Math.Clamp(firstEdgeIndex, 0, routeEdges.Count);
             edgeIndex < routeEdges.Count;
             edgeIndex++)
        {
            SurfaceRouteEdge candidate = routeEdges[edgeIndex];
            float dx = candidate.ToCenterX - candidate.FromCenterX;
            float dy = candidate.ToFootY - candidate.FromFootY;
            float lengthSquared = dx * dx + dy * dy;
            float projection = lengthSquared > 0.001f
                ? Math.Clamp(
                    ((centerX - candidate.FromCenterX) * dx +
                     (feetY - candidate.FromFootY) * dy) / lengthSquared,
                    0f, 1f)
                : 0f;
            float nearestX = candidate.FromCenterX + dx * projection;
            float nearestY = candidate.FromFootY + dy * projection;
            float offsetX = nearestX - centerX;
            float offsetY = nearestY - feetY;
            float distanceSquared = offsetX * offsetX + offsetY * offsetY;
            if (distanceSquared <= bestDistanceSquared + 0.01f)
            {
                bestDistanceSquared = distanceSquared;
                transition = candidate;
                found = true;
            }
        }

        return found;
    }

    private static bool RouteContainsTransition(
        IReadOnlyList<SurfaceRouteEdge> routeEdges,
        string transitionKey)
        => routeEdges.Any(edge =>
            string.Equals(
                NavigationLearningStore.TransitionKey(
                    edge.FromCenterX, edge.FromFootY,
                    edge.ToCenterX, edge.ToFootY,
                    edge.MoveKind.ToString()),
                transitionKey,
                StringComparison.Ordinal));

    private static void BuildSeededMixedTerrain(int originX, int floorY, int seed)
    {
        var random = new Random(seed);

        // Interleaved one-to-three-block stacks create a repeatable but varied
        // player-sized obstacle field without making the arena impossible.
        for (int index = 0; index < 11; index++)
        {
            int tileX = originX + 12 + index * 9;
            if (random.Next(100) >= 72)
                continue;
            int height = random.Next(1, 4);
            for (int row = 1; row <= height; row++)
                SetSolid(tileX, floorY - row);
        }

        // A fixed four-block stack guarantees at least one genuine jump edge.
        for (int row = 1; row <= 4; row++)
            SetSolid(originX + 63, floorY - row);

        SetFloorGap(originX, floorY, 34, 2);
        SetFloorGap(originX, floorY, 77, 3);
        SetFloorGap(originX, floorY, 116, 2);
        SetLava(originX + 43, floorY);
        SetLava(originX + 44, floorY);
        SetLava(originX + 91, floorY);
        SetLava(originX + 92, floorY);

        // Intermediate platforms create alternate landing surfaces above the
        // mixed gaps and liquids; every route is still validated by A*.
        if ((seed & 1) == 1)
        {
            for (int tileX = originX + 41; tileX <= originX + 46; tileX++)
                SetPlatform(tileX, floorY - 5);
        }
        for (int tileX = originX + 88; tileX <= originX + 94; tileX++)
            SetPlatform(tileX, floorY - 6);

        // Vary a low overhead shelf across seeds, limiting which jump arcs fit.
        if (seed % 2 == 0)
        {
            for (int tileX = originX + 24; tileX <= originX + 31; tileX++)
                SetSolid(tileX, floorY - 4);
        }
    }

    private static bool TryReadPlayerBooleanField(
        Player player, string fieldName, out bool value)
    {
        value = false;
        FieldInfo? field = GetInstanceFields(player.GetType())
            .FirstOrDefault(candidate =>
                candidate.FieldType == typeof(bool) &&
                string.Equals(candidate.Name, fieldName, StringComparison.OrdinalIgnoreCase));
        if (field == null)
            return false;

        object? raw = field.GetValue(player);
        if (raw is not bool booleanValue)
            return false;

        value = booleanValue;
        return true;
    }

    private static string DescribeRandomParkourTerrain(Session session)
    {
        int wallTileX = session.OriginX + 14;
        float wallLeft = wallTileX * 16f;
        var map = NavigationMap.Capture(
            session.OriginX + 10, session.FloorY - 5,
            session.OriginX + 18, session.FloorY + 2);
        var blockedProbe = new Vector2(
            wallLeft - session.Player.width + 1f,
            session.FloorY * 16f - session.Player.height);
        bool mapBlocksPlayer = map.IntersectsSolid(
            blockedProbe, session.Player.width, session.Player.height - 2);

        var cells = new List<string>();
        for (int dx = 13; dx <= 16; dx++)
        {
            for (int row = 1; row <= 3; row++)
            {
                NavigationTile tile = NavigationTile.Capture(
                    Main.tile[session.OriginX + dx, session.FloorY - row]);
                cells.Add(
                    $"{dx}/{row}:{(tile.Active ? "A" : "-")}{(tile.Solid ? "S" : "-")}" +
                    $"{(tile.Actuated ? "X" : "-")}{(tile.SolidTop ? "P" : "-")}" +
                    $"/{tile.Type}/{tile.Shape}");
            }
        }

        var allStacks = new List<string>();
        for (int dx = 10; dx < 118; dx++)
        {
            var rows = new List<int>();
            for (int row = 1; row <= 3; row++)
            {
                NavigationTile tile = NavigationTile.Capture(
                    Main.tile[session.OriginX + dx, session.FloorY - row]);
                if (tile.Active && tile.Solid && !tile.Actuated && !tile.SolidTop)
                    rows.Add(row);
            }
            if (rows.Count > 0)
                allStacks.Add($"{dx}:{string.Join(",", rows)}");
        }

        return $"firstWallTile={wallTileX} probeX={blockedProbe.X:0.0} " +
               $"mapBlocksProbe={mapBlocksPlayer} cells={string.Join(";", cells)} " +
               $"parkourStacks={string.Join(";", allStacks)}";
    }

    private static Player CreateBarePlayer(int slot)
    {
        // Terraria's constructor creates the vanilla inventory/buff/mount state;
        // no items, accessories, mounts, hooks or mobility buffs are installed.
        return new Player
        {
            whoAmI = slot,
            name = "TerrariaBotMobilityTest",
            active = false,
            dead = false,
            direction = 1,
            gravDir = 1f,
            width = 20,
            height = 42,
            statLifeMax = 100,
            statLife = 100,
            statManaMax = 20,
            statMana = 20
        };
    }

    private static DateTime ScenarioTime(Session session)
        => ScenarioTimeForTick(session, session.ScenarioTicks);

    private static DateTime ScenarioTimeForTick(Session session, int tick)
        => session.ScenarioStartUtc.AddTicks((long)tick * TimeSpan.TicksPerSecond / 60);

    private static ulong CalculateRouteSignature(IReadOnlyList<SurfaceWaypoint> route)
    {
        if (route.Count == 0)
            return 0UL;

        const ulong offsetBasis = 14695981039346656037UL;
        const ulong prime = 1099511628211UL;
        ulong hash = offsetBasis;
        foreach (SurfaceWaypoint waypoint in route)
        {
            hash ^= (uint)(int)waypoint.MoveKind;
            hash *= prime;
            hash ^= unchecked((uint)BitConverter.SingleToInt32Bits(waypoint.CenterX));
            hash *= prime;
            hash ^= unchecked((uint)BitConverter.SingleToInt32Bits(waypoint.FootY));
            hash *= prime;
        }

        hash ^= (uint)route.Count;
        hash *= prime;
        return hash == 0UL ? 1UL : hash;
    }

    private static void ResetPlayer(Player player, float x, float y, float initialVelocityX = 0f)
    {
        player.active = false;
        player.dead = false;
        player.direction = 1;
        player.gravDir = 1f;
        SetEntityVector(player, "position", new Vector2(x, y));
        SetEntityVector(player, "velocity", new Vector2(initialVelocityX, 0f));
        player.statLifeMax = 100;
        player.statLife = 100;
        player.statManaMax = 20;
        player.statMana = 20;
        player.controlLeft = false;
        player.controlRight = false;
        player.controlUp = false;
        player.controlDown = false;
        player.controlJump = false;
        player.controlUseItem = false;
        player.controlUseTile = false;
    }

    private static void SetEntityVector(Player player, string fieldName, Vector2 value)
    {
        for (Type? type = player.GetType(); type != null; type = type.BaseType)
        {
            FieldInfo? field = type.GetField(
                fieldName,
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
            if (field == null)
                continue;

            if (field.FieldType != typeof(Vector2))
                throw new InvalidOperationException($"Unexpected {fieldName} field type: {field.FieldType.FullName}");

            field.SetValue(player, value);
            return;
        }

        throw new MissingFieldException(typeof(Player).FullName, fieldName);
    }

    private static void ResetArena(int originX, int floorY)
    {
        for (int x = originX; x < originX + ArenaWidth; x++)
        {
            for (int y = floorY - ArenaAboveTiles; y <= floorY + ArenaBelowTiles; y++)
                SetTile(Main.tile[x, y] ?? throw new InvalidOperationException($"null tile at ({x},{y})"), false);
        }

        for (int x = originX + 1; x < originX + ArenaWidth - 1; x++)
            SetSolid(x, floorY);
    }

    private static Rectangle GetArenaBounds(int originX, int floorY)
        => new(
            originX * 16,
            (floorY - ArenaAboveTiles) * 16,
            ArenaWidth * 16,
            ArenaHeight * 16);

    private static bool TryFindSafeArena(
        int preferredOriginX,
        int preferredFloorY,
        out int selectedOriginX,
        out int selectedFloorY,
        out string failure)
    {
        const int horizontalMargin = 20;
        int minOriginX = horizontalMargin;
        int maxOriginX = Main.maxTilesX - ArenaWidth - horizontalMargin;
        int minFloorY = ArenaAboveTiles + 10;
        int maxFloorY = Main.maxTilesY - ArenaBelowTiles - 10;
        selectedOriginX = preferredOriginX;
        selectedFloorY = preferredFloorY;
        failure = "could not reserve a safe in-world test arena";

        if (maxOriginX < minOriginX || maxFloorY < minFloorY)
            return false;

        preferredOriginX = Math.Clamp(preferredOriginX, minOriginX, maxOriginX);
        preferredFloorY = Math.Clamp(preferredFloorY, minFloorY, maxFloorY);

        int maxHorizontalOffset = Math.Max(
            preferredOriginX - minOriginX,
            maxOriginX - preferredOriginX);
        int horizontalStride = Math.Max(1, ArenaWidth / 2);
        var horizontalCandidates = new List<int>();

        void AddHorizontalCandidate(int originX)
        {
            if (originX >= minOriginX &&
                originX <= maxOriginX &&
                !horizontalCandidates.Contains(originX))
            {
                horizontalCandidates.Add(originX);
            }
        }

        for (int offset = 0; offset <= maxHorizontalOffset; offset += horizontalStride)
        {
            AddHorizontalCandidate(preferredOriginX - offset);
            if (offset > 0)
                AddHorizontalCandidate(preferredOriginX + offset);
        }
        AddHorizontalCandidate(minOriginX);
        AddHorizontalCandidate(maxOriginX);

        int maxVerticalOffset = Math.Max(
            preferredFloorY - minFloorY,
            maxFloorY - preferredFloorY);
        int verticalStride = Math.Max(1, ArenaHeight / 2);
        var floorCandidates = new List<int>();

        void AddFloorCandidate(int floorY)
        {
            if (floorY >= minFloorY &&
                floorY <= maxFloorY &&
                !floorCandidates.Contains(floorY))
            {
                floorCandidates.Add(floorY);
            }
        }

        // Search the preferred underground level first, then scan both upward
        // and downward with overlapping arena-height steps. Together with the
        // horizontal scan this covers the full world without editing any tile.
        for (int offset = 0; offset <= maxVerticalOffset; offset += verticalStride)
        {
            AddFloorCandidate(preferredFloorY - offset);
            if (offset > 0)
                AddFloorCandidate(preferredFloorY + offset);
        }
        AddFloorCandidate(minFloorY);
        AddFloorCandidate(maxFloorY);

        string? firstBlockedReason = null;
        int firstBlockedOriginX = -1;
        int firstBlockedFloorY = -1;
        int checkedPositions = 0;

        foreach (int floorY in floorCandidates)
        {
            foreach (int originX in horizontalCandidates)
            {
                if (!WorldGen.InWorld(originX, floorY - ArenaAboveTiles, 10) ||
                    !WorldGen.InWorld(originX + ArenaWidth - 1, floorY + ArenaBelowTiles, 10))
                {
                    continue;
                }

                checkedPositions++;

                string? activeEntity = FindActiveEntityInArena(GetArenaBounds(originX, floorY));
                if (activeEntity != null)
                {
                    firstBlockedReason ??= activeEntity;
                    if (firstBlockedOriginX < 0)
                    {
                        firstBlockedOriginX = originX;
                        firstBlockedFloorY = floorY;
                    }
                    continue;
                }

                string? unsafeTile = FindUnsafeTileInArena(originX, floorY);
                if (unsafeTile != null)
                {
                    firstBlockedReason ??= unsafeTile;
                    if (firstBlockedOriginX < 0)
                    {
                        firstBlockedOriginX = originX;
                        firstBlockedFloorY = floorY;
                    }
                    continue;
                }

                selectedOriginX = originX;
                selectedFloorY = floorY;
                failure = string.Empty;
                return true;
            }
        }

        failure = $"no safe {ArenaWidth}-tile-wide arena found after checking {checkedPositions} positions across {floorCandidates.Count} vertical levels";
        if (firstBlockedOriginX >= 0 && firstBlockedReason != null)
        {
            failure += $"; first blocked candidate x={firstBlockedOriginX}, floorY={firstBlockedFloorY}: {firstBlockedReason}";
        }
        return false;
    }

    private static string? FindUnsafeTileInArena(int originX, int floorY)
    {
        int topY = floorY - ArenaAboveTiles;
        int bottomY = floorY + ArenaBelowTiles;
        int framedCells = 0;
        int liquidCells = 0;

        for (int x = originX; x < originX + ArenaWidth; x++)
        {
            for (int y = topY; y <= bottomY; y++)
            {
                ITile tile = Main.tile[x, y]
                    ?? throw new InvalidOperationException($"null tile at ({x},{y})");
                if (tile.liquid > 0)
                    liquidCells++;

                if (!tile.active())
                    continue;

                int type = tile.type;
                bool frameImportant = type < Main.tileFrameImportant.Length &&
                                      Main.tileFrameImportant[type];
                bool container = type < Main.tileContainer.Length &&
                                 Main.tileContainer[type];
                bool sign = type < Main.tileSign.Length &&
                            Main.tileSign[type];
                if (frameImportant || container || sign)
                    framedCells++;
            }
        }

        if (framedCells > 0)
            return $"area contains {framedCells} frame-important/container/sign tile cells";
        if (liquidCells > 0)
            return $"area contains {liquidCells} liquid-filled cells";
        return null;
    }

    private static string? FindActiveEntityInArena(Rectangle bounds)
    {
        for (int i = 0; i < Main.npc.Length; i++)
        {
            NPC? npc = Main.npc[i];
            if (npc?.active == true &&
                new Rectangle((int)npc.position.X, (int)npc.position.Y, npc.width, npc.height).Intersects(bounds))
                return $"NPC slot {i}";
        }

        for (int i = 0; i < Main.projectile.Length; i++)
        {
            Projectile? projectile = Main.projectile[i];
            if (projectile?.active != true)
                continue;

            // Natural Falling Stars are world-owned friendly projectiles. They can
            // drift down from the sky into the reserved arena at night; they cannot
            // damage the test player, so they must not abort an otherwise safe run.
            // Keep rejecting every other projectile, including hostile projectiles.
            if (projectile.type == ProjectileID.FallingStar &&
                projectile.owner == Main.maxPlayers &&
                projectile.friendly &&
                !projectile.hostile)
                continue;

            if (new Rectangle(
                    (int)projectile.position.X,
                    (int)projectile.position.Y,
                    projectile.width,
                    projectile.height).Intersects(bounds))
                return $"projectile slot {i} type={projectile.type} owner={projectile.owner} friendly={projectile.friendly} hostile={projectile.hostile} " +
                       $"pos=({projectile.position.X:0.0},{projectile.position.Y:0.0}) " +
                       $"velocity=({projectile.velocity.X:0.00},{projectile.velocity.Y:0.00}) timeLeft={projectile.timeLeft}";
        }

        return null;
    }

    private static List<TileBackup> CaptureTiles(int originX, int topY, int width, int height)
    {
        var snapshots = new List<TileBackup>(width * height);
        for (int x = originX; x < originX + width; x++)
        {
            for (int y = topY; y < topY + height; y++)
            {
                ITile source = Main.tile[x, y]
                    ?? throw new InvalidOperationException($"null tile at ({x},{y})");
                if (source is not Tile target)
                    throw new InvalidOperationException(
                        $"tile provider returned {source.GetType().FullName}, which is not a vanilla Terraria.Tile");

                // OTAPI providers may return heap-backed Tile subclasses. A shallow
                // reflection copy only retains the shared backing byte[] and cannot
                // undo writes. Terraria.Tile.CopyFrom copies actual tile values into
                // an independent vanilla Tile instance.
                var snapshot = new Tile();
                snapshot.CopyFrom(target);
                snapshots.Add(new TileBackup(target, snapshot));
            }
        }

        return snapshots;
    }

    private static void SetSolid(int x, int y) => SetTile(
        Main.tile[x, y] ?? throw new InvalidOperationException($"null tile at ({x},{y})"),
        true);

    private static void SetFloorGap(int originX, int floorY, int offset, int length)
    {
        for (int x = originX + offset; x < originX + offset + length; x++)
            SetTile(Main.tile[x, floorY] ?? throw new InvalidOperationException($"null tile at ({x},{floorY})"), false);
    }

    private static void SetLava(int x, int y)
    {
        ITile tile = Main.tile[x, y]
            ?? throw new InvalidOperationException($"null tile at ({x},{y})");
        tile.ClearEverything();
        SetTileValue(tile, "liquid", byte.MaxValue);
        SetTileValue(tile, "liquidType", (byte)1);
    }

    private static void SetRopeColumn(int x, int topY, int bottomY)
    {
        int ropeType = Array.FindIndex(Main.tileRope, static isRope => isRope);
        if (ropeType < 0)
            throw new InvalidOperationException("Terraria did not expose any vanilla rope tile type");

        for (int y = topY; y <= bottomY; y++)
        {
            ITile tile = Main.tile[x, y]
                ?? throw new InvalidOperationException($"null tile at ({x},{y})");
            tile.ClearEverything();
            SetTileValue(tile, "type", (ushort)ropeType);
            SetTileValue(tile, "active", true);
        }
    }

    private static void SetMazeGate(int wallX, int floorY, bool highOpening)
    {
        for (int tileY = 1; tileY <= 8; tileY++)
        {
            bool opening = highOpening
                ? tileY >= 6 && tileY <= 8
                : tileY <= 3;
            if (!opening)
                SetSolid(wallX, floorY - tileY);
        }
    }

    private static void SetPlatform(int x, int y)
    {
        ITile tile = Main.tile[x, y]
            ?? throw new InvalidOperationException($"null tile at ({x},{y})");
        tile.ClearEverything();
        SetTileValue(tile, "type", (ushort)TileID.Platforms);
        SetTileValue(tile, "active", true);
    }

    private static void SetSlopeTile(int x, int y, byte slope)
    {
        SetTile(Main.tile[x, y] ?? throw new InvalidOperationException($"null tile at ({x},{y})"), true);
        SetTileValue(Main.tile[x, y]!, "slope", slope);
    }

    private static void SetHalfBlock(int x, int y)
    {
        SetTile(Main.tile[x, y] ?? throw new InvalidOperationException($"null tile at ({x},{y})"), true);
        SetTileValue(Main.tile[x, y]!, "halfBrick", true);
    }

    private static void ClearTile(int x, int y)
    {
        if (!WorldGen.InWorld(x, y, 2))
            throw new InvalidOperationException($"cannot clear recovery fixture tile outside the world at ({x},{y})");
        ITile source = Main.tile[x, y]
            ?? throw new InvalidOperationException($"null recovery fixture tile at ({x},{y})");
        if (source is not Tile vanillaTile)
            throw new InvalidOperationException(
                $"tile provider returned {source.GetType().FullName}, which is not a vanilla Terraria.Tile");
        vanillaTile.ClearEverything();
    }

    private static void SetTile(object tile, bool solid)
    {
        if (tile is not Tile vanillaTile)
            throw new InvalidOperationException(
                $"tile provider returned {tile.GetType().FullName}, which is not a vanilla Terraria.Tile");

        // Clear the complete OTAPI tile record first, including wall, headers,
        // actuator/slope flags, liquid and frames. The fixture then sets only
        // the two values needed for an ordinary dirt cell.
        vanillaTile.ClearEverything();
        SetTileValue(vanillaTile, "type", (ushort)TileID.Dirt);
        SetTileValue(vanillaTile, "active", solid);
    }

    private static void SetTileValue(object tile, string memberName, object value)
    {
        Type runtimeType = tile.GetType();
        BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        PropertyInfo? property = runtimeType.GetProperties(flags)
            .FirstOrDefault(candidate =>
                candidate.Name.Equals(memberName, StringComparison.OrdinalIgnoreCase) &&
                candidate.GetIndexParameters().Length == 0 &&
                candidate.SetMethod != null);
        if (property != null)
        {
            property.SetValue(tile, ConvertValue(value, property.PropertyType));
            return;
        }

        FieldInfo? field = GetInstanceFields(runtimeType)
            .FirstOrDefault(candidate =>
                candidate.Name.Equals(memberName, StringComparison.OrdinalIgnoreCase) &&
                !candidate.IsInitOnly);
        if (field != null)
        {
            field.SetValue(tile, ConvertValue(value, field.FieldType));
            return;
        }

        MethodInfo? setter = runtimeType.GetMethods(flags)
            .FirstOrDefault(method =>
                method.Name.Equals(memberName, StringComparison.OrdinalIgnoreCase) &&
                method.GetParameters().Length == 1);
        if (setter != null)
        {
            setter.Invoke(tile, [ConvertValue(value, setter.GetParameters()[0].ParameterType)]);
            return;
        }

        foreach (Type iface in runtimeType.GetInterfaces())
        {
            MethodInfo? interfaceSetter = iface.GetMethods()
                .FirstOrDefault(method =>
                    method.Name.Equals(memberName, StringComparison.OrdinalIgnoreCase) &&
                    method.GetParameters().Length == 1);
            if (interfaceSetter != null)
            {
                interfaceSetter.Invoke(tile, [ConvertValue(value, interfaceSetter.GetParameters()[0].ParameterType)]);
                return;
            }
        }

        MethodInfo? extensionSetter = FindTileExtensionSetter(runtimeType, memberName);
        if (extensionSetter != null)
        {
            ParameterInfo[] parameters = extensionSetter.GetParameters();
            extensionSetter.Invoke(null,
            [
                tile,
                ConvertValue(value, parameters[1].ParameterType)
            ]);
            return;
        }

        throw new MissingMethodException(runtimeType.FullName, $"tile setter '{memberName}'");
    }

    private static MethodInfo? FindTileExtensionSetter(Type tileType, string memberName)
    {
        foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            foreach (Type type in GetLoadableTypes(assembly))
            {
                if (!type.IsAbstract || !type.IsSealed)
                    continue;

                foreach (MethodInfo method in type.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
                {
                    if (!method.Name.Equals(memberName, StringComparison.OrdinalIgnoreCase))
                        continue;

                    ParameterInfo[] parameters = method.GetParameters();
                    if (parameters.Length != 2 || !parameters[0].ParameterType.IsAssignableFrom(tileType))
                        continue;

                    return method;
                }
            }
        }

        return null;
    }

    private static IEnumerable<FieldInfo> GetInstanceFields(Type type)
    {
        const BindingFlags flags =
            BindingFlags.Instance |
            BindingFlags.Public |
            BindingFlags.NonPublic |
            BindingFlags.DeclaredOnly;

        // Type.GetFields() does not return private fields declared by base
        // classes. Walk the hierarchy so OTAPI tile wrappers and vanilla Tile
        // expose every writable instance field to the fixture adapter.
        for (Type? current = type; current != null; current = current.BaseType)
        {
            foreach (FieldInfo field in current.GetFields(flags))
                yield return field;
        }
    }

    private static IEnumerable<Type> GetLoadableTypes(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            return ex.Types.OfType<Type>();
        }
        catch
        {
            return [];
        }
    }

    private static object ConvertValue(object value, Type destinationType)
    {
        Type target = Nullable.GetUnderlyingType(destinationType) ?? destinationType;
        if (target.IsInstanceOfType(value))
            return value;
        if (target.IsEnum)
            return Enum.ToObject(target, value);
        return Convert.ChangeType(value, target);
    }

    private static string BuildMovementTrace(IReadOnlyList<MobilityFrame> frames)
    {
        if (frames == null || frames.Count == 0)
            return string.Empty;

        // Keep failure reports useful without serializing every engine frame.
        // Capture regular samples plus every input, support, waypoint and recovery
        // transition so a failed jump can be distinguished from a missed takeoff,
        // premature braking, rope-detach failure, or an unexpected landing.
        var selected = new SortedSet<int> { 0, frames.Count - 1 };
        for (int i = 0; i < frames.Count; i++)
        {
            MobilityFrame current = frames[i];
            if (i % 12 == 0 || !string.IsNullOrEmpty(current.RecoveryCause))
                selected.Add(i);
            if (i == 0)
                continue;

            MobilityFrame previous = frames[i - 1];
            if (current.Jump != previous.Jump ||
                current.Grounded != previous.Grounded ||
                current.WaypointIndex != previous.WaypointIndex ||
                current.WaypointMoveKind != previous.WaypointMoveKind)
                selected.Add(i);
        }

        const int maximumSamples = 120;
        if (selected.Count > maximumSamples)
        {
            int[] all = selected.ToArray();
            selected.Clear();
            for (int i = 0; i < maximumSamples; i++)
            {
                int sampleIndex = (int)Math.Round(
                    i * (all.Length - 1d) / (maximumSamples - 1d));
                selected.Add(all[sampleIndex]);
            }
        }

        return string.Join(";", selected.Select(index =>
        {
            MobilityFrame frame = frames[index];
            string keys = (frame.Left ? "L" : string.Empty) +
                (frame.Right ? "R" : string.Empty) +
                (frame.Up ? "U" : string.Empty) +
                (frame.Down ? "D" : string.Empty) +
                (frame.Jump ? "J" : string.Empty);
            string waypoint = frame.WaypointMoveKind == null
                ? "-"
                : $"{frame.WaypointIndex}:{frame.WaypointMoveKind}@{frame.WaypointCenterX:0},{frame.WaypointFootY:0}";
            string recovery = string.IsNullOrEmpty(frame.RecoveryCause)
                ? string.Empty
                : $"!{frame.RecoveryCause}";
            return $"t{frame.Tick}:p={frame.X:0.0},{frame.Y:0.0}:v={frame.VelocityX:0.00},{frame.VelocityY:0.00}:g={(frame.Grounded ? 1 : 0)}:k={keys}:wp={waypoint}{recovery}";
        }));
    }

    private static void CompleteScenario(Session session, bool passed, string reason)
    {
        Scenario scenario = session.Selected[session.ScenarioIndex];
        Player player = session.Player;
        MobilityFrame[] scenarioFrames = session.Frames.Skip(session.ScenarioFrameStartIndex).ToArray();
        bool hasMotionSequenceContract =
            scenario.ExpectedHorizontalDirection != 0 &&
            (scenario.RequireHorizontalAcceleration || scenario.RequireHorizontalBraking ||
             scenario.RequireDirectionReversal || scenario.RequireNoJump ||
             scenario.RequireGroundedThroughout || scenario.RequireStopped);
        string motionSequenceDiagnostic = hasMotionSequenceContract
            ? GenuineClientSteering.ValidateHorizontalMotionSequence(
                scenarioFrames.Select(frame => new HorizontalMotionSample(
                    frame.X + player.width * 0.5f, frame.GoalCenterX, frame.VelocityX,
                    frame.VelocityY, frame.Left, frame.Right, frame.Jump, frame.Grounded)).ToArray(),
                scenario.ExpectedHorizontalDirection, scenario.RequireHorizontalAcceleration,
                scenario.RequireHorizontalBraking, scenario.RequireDirectionReversal,
                scenario.RequireNoJump, scenario.RequireGroundedThroughout, scenario.RequireStopped)
            : "not-required";

        var jumpSamples = new JumpMotionSample[scenarioFrames.Length];
        bool groundedBefore = session.ScenarioStartGrounded;
        float previousFootY = session.StartY + player.height;
        for (int i = 0; i < scenarioFrames.Length; i++)
        {
            MobilityFrame frame = scenarioFrames[i];
            jumpSamples[i] = new JumpMotionSample(frame.Tick, previousFootY,
                frame.Y + player.height, frame.VelocityY, frame.Jump, groundedBefore, frame.Grounded);
            groundedBefore = frame.Grounded;
            previousFootY = frame.Y + player.height;
        }

        bool hasJumpMotionContract = scenario.MinimumJumpCount > 0 ||
            scenario.MinimumJumpRisePixels > 0f || scenario.MaximumJumpRisePixels > 0f ||
            scenario.RequireJumpLanding || scenario.RequireJumpReleaseAtApex;
        JumpMotionResult jumpMotion = hasJumpMotionContract
            ? GenuineClientSteering.ValidateJumpMotionSequence(jumpSamples,
                scenario.MinimumJumpCount, scenario.MinimumJumpRisePixels, scenario.MaximumJumpRisePixels,
                scenario.RequireJumpLanding, scenario.RequireJumpReleaseAtApex)
            : new JumpMotionResult(true, 0, 0f, 0f, 0, 0, 0, 0, 0, "not-required");

        bool hasFallMotionContract = scenario.MinimumFallCount > 0 ||
            scenario.MinimumDropThroughCount > 0 || scenario.RequireFallLanding;
        FallMotionResult fallMotion = hasFallMotionContract
            ? GenuineClientSteering.ValidateFallMotionSequence(
                scenarioFrames.Select(frame => new FallMotionSample(
                    frame.Tick, frame.FootYBefore, frame.Y + player.height,
                    frame.VelocityY, frame.Down, frame.Jump,
                    frame.GroundedBefore, frame.Grounded)).ToArray(),
                scenario.MinimumFallCount, scenario.MinimumDropThroughCount,
                scenario.RequireFallLanding)
            : new FallMotionResult(true, 0, 0, 0, 0, 0, 0, 0, "not-required");

        if (passed && motionSequenceDiagnostic.StartsWith("FAIL", StringComparison.Ordinal))
        { passed = false; reason = $"{reason}; {motionSequenceDiagnostic}"; }
        if (passed && !jumpMotion.Passed)
        { passed = false; reason = $"{reason}; {jumpMotion.Diagnostic}"; }
        if (passed && !fallMotion.Passed)
        { passed = false; reason = $"{reason}; {fallMotion.Diagnostic}"; }
        if (passed && session.RecoveryCauses.Count < scenario.MinimumRecoveryEvents)
        {
            passed = false;
            reason = $"{reason}; required at least {scenario.MinimumRecoveryEvents} tactical recovery events, observed {session.RecoveryCauses.Count}";
        }
        if (passed && scenario.RequiredRecoveryCause != GenuineRecoveryCause.None &&
            !session.RecoveryCauses.Contains(scenario.RequiredRecoveryCause))
        {
            passed = false;
            reason = $"{reason}; required recovery cause {scenario.RequiredRecoveryCause} was not observed";
        }
        if (passed && scenario.RequireJumpInRecoveryRoute && !session.RecoveryRouteHadJump)
        {
            passed = false;
            reason = $"{reason}; recovery route did not contain a genuine Jump edge";
        }

        if (scenario.RequireNoLavaContact &&
            (!session.LavaTelemetryAvailable || session.LavaContactObserved ||
             scenarioFrames.Any(frame => frame.LavaWet)))
        {
            passed = false;
            reason = $"{reason}; lava contact must remain false throughout every genuine Player.Update frame";
        }

        if (scenario.RequireTripCheckpoint)
        {
            if (!session.NavigationMemory.TryGetTripProgress(
                    "mobility-test", "stage6-trip-fixture",
                    out NavigationTripProgress tripProgress))
            {
                passed = false;
                reason = $"{reason}; long-trip progress record was lost";
            }
            else if (passed &&
                (tripProgress.CompletedSegments < 1 ||
                 tripProgress.ConfirmedWaypoints < 1 ||
                 session.TripCheckpointCount < 1 ||
                 tripProgress.BestDistancePixels > tripProgress.StartDistancePixels - 64f))
            {
                passed = false;
                reason = $"{reason}; expected a persisted segment checkpoint and monotonic goal progress " +
                         $"(segments={tripProgress.CompletedSegments}, waypoints={tripProgress.ConfirmedWaypoints}, " +
                         $"best={tripProgress.BestDistancePixels:0.0}/{tripProgress.StartDistancePixels:0.0})";
            }

            if (session.NavigationMemory.TryGetTripProgress(
                    "mobility-test", "stage6-trip-fixture",
                    out NavigationTripProgress tripTelemetry))
            {
                session.TerrainDiagnostic +=
                    $" tripStart={tripTelemetry.StartDistancePixels:0.0}" +
                    $" tripBest={tripTelemetry.BestDistancePixels:0.0}" +
                    $" tripWaypoints={tripTelemetry.ConfirmedWaypoints}" +
                    $" tripSegments={tripTelemetry.CompletedSegments}" +
                    $" tripReplans={tripTelemetry.ReplanCount}" +
                    $" runnerCheckpoints={session.TripCheckpointCount}";
            }
        }

        EngineEdgeObservation[] scenarioEdgeEvidence = session.EngineEdges
            .Where(item => string.Equals(item.Scenario, scenario.Id, StringComparison.Ordinal))
            .ToArray();
        EngineEdgeObservation? firstFailedEngineEdge = scenarioEdgeEvidence
            .FirstOrDefault(item => item.Outcome == "player-update-failure");

        if (passed && scenario.RequireEngineVerifiedJumpCandidates)
        {
            int plannedCandidateEdges = scenarioEdgeEvidence.Sum(
                edge => edge.EngineCandidateEdgeCount);
            int observedCandidateEdges = scenarioEdgeEvidence
                .Where(edge => edge.Outcome is "player-update-success" or "player-update-segment-success")
                .Sum(edge => edge.EngineCandidateEdgeCount);
            int failedCandidateEdges = scenarioEdgeEvidence
                .Where(edge => edge.Outcome == "player-update-failure")
                .Sum(edge => edge.EngineCandidateEdgeCount);
            EngineEdgeObservation[] latestPlanEdges = scenarioEdgeEvidence
                .Where(edge => edge.RoutePlan == session.RoutePlanSequence)
                .ToArray();
            int latestPlanSuccesses = latestPlanEdges
                .Where(edge => edge.Outcome is "player-update-success" or "player-update-segment-success")
                .Sum(edge => edge.CoveredEdgeCount);
            if (plannedCandidateEdges == 0 || observedCandidateEdges == 0 ||
                failedCandidateEdges > 0 ||
                latestPlanSuccesses != session.RouteEdges.Count ||
                session.RouteEdgeProgressIndex != session.RouteEdges.Count)
            {
                passed = false;
                reason = $"{reason}; engine candidate path was not fully confirmed by Player.Update " +
                         $"(plannedCandidateEdges={plannedCandidateEdges}, observedCandidateEdges={observedCandidateEdges}, " +
                         $"failedCandidateEdges={failedCandidateEdges}, " +
                         $"latestPlanCoverage={latestPlanSuccesses}/{session.RouteEdges.Count}, " +
                         $"edgeIndex={session.RouteEdgeProgressIndex}/{session.RouteEdges.Count})";
            }
        }

        if (passed && scenario.RequirePartialFrontierRoute)
        {
            int successfulEngineEdges = scenarioEdgeEvidence
                .Where(item => item.Outcome is "player-update-success" or "player-update-segment-success")
                .Sum(item => item.CoveredEdgeCount);
            int failedEngineEdges = scenarioEdgeEvidence
                .Where(item => item.Outcome == "player-update-failure")
                .Sum(item => item.CoveredEdgeCount);
            if (successfulEngineEdges != session.RouteEdges.Count ||
                failedEngineEdges > 0 ||
                session.RouteEdgeProgressIndex != session.RouteEdges.Count)
            {
                passed = false;
                reason = $"{reason}; engine-edge oracle did not confirm every partial-route transition " +
                         $"(observed={successfulEngineEdges}/{session.RouteEdges.Count}, " +
                         $"failed={failedEngineEdges}, " +
                         $"edgeIndex={session.RouteEdgeProgressIndex}/{session.RouteEdges.Count})";
            }
        }

        if (passed && scenario.MinimumRoutePlans > 0 &&
            session.RoutePlanSequence < scenario.MinimumRoutePlans)
        {
            passed = false;
            reason = $"{reason}; receding-horizon route count was below contract " +
                     $"(plans={session.RoutePlanSequence}, required={scenario.MinimumRoutePlans})";
        }

        int observedEngineEdges = scenarioEdgeEvidence
            .Where(item => item.Outcome is "player-update-success" or "player-update-segment-success")
            .Sum(item => item.CoveredEdgeCount);
        int failedEngineEdgesCount = scenarioEdgeEvidence
            .Where(item => item.Outcome == "player-update-failure")
            .Sum(item => item.CoveredEdgeCount);
        int engineCandidateEdges = scenarioEdgeEvidence.Sum(
            item => item.EngineCandidateEdgeCount);
        int engineSegments = scenarioEdgeEvidence.Count(
            item => item.Outcome == "player-update-segment-success");
        string engineEdgeSummary =
            $"plan={session.RoutePlanSequence} " +
            $"observed={observedEngineEdges} failed={failedEngineEdgesCount} " +
            $"engineCandidates={engineCandidateEdges} " +
            $"observations={scenarioEdgeEvidence.Length} segments={engineSegments} " +
            $"planned={session.TotalPlannedRouteEdges} " +
            $"firstFailure={(firstFailedEngineEdge == null ? "none" :
                $"{firstFailedEngineEdge.MoveKind}@{firstFailedEngineEdge.FromCenterX:0.0},{firstFailedEngineEdge.FromFootY:0.0}" +
                $">{firstFailedEngineEdge.ToCenterX:0.0},{firstFailedEngineEdge.ToFootY:0.0}" +
                $" edges={firstFailedEngineEdge.FirstEdgeIndex}..{firstFailedEngineEdge.EdgeIndex}" +
                $" actual={firstFailedEngineEdge.EndCenterX:0.0},{firstFailedEngineEdge.EndFootY:0.0}" +
                $" cause={firstFailedEngineEdge.Evidence}")}";
        if (!passed && firstFailedEngineEdge != null)
            reason += $"; first engine-confirmed edge failure: {engineEdgeSummary}";

        ScenarioResult result = new(
            scenario.Id,
            scenario.Seed,
            passed,
            scenario.ExpectRoute,
            session.RouteFound,
            reason,
            session.ScenarioTicks,
            scenario.TickLimit,
            session.TotalRecoveryReplans,
            session.RecoveryCauses.Count,
            string.Join("->", session.RecoveryCauses),
            session.FirstRecoveryTick,
            session.RecoveryRouteHadJump,
            session.StartX,
            session.StartY,
            player.width,
            player.height,
            session.StartVelocityX,
            player.position.X,
            player.position.Y,
            player.velocity.X,
            player.velocity.Y,
            session.ExpandedNodes,
            session.Waypoints.Count,
            session.WaypointIndex,
            session.WaypointIndex < session.Waypoints.Count
                ? session.Waypoints[session.WaypointIndex].MoveKind.ToString()
                : null,
            session.WaypointIndex < session.Waypoints.Count
                ? session.Waypoints[session.WaypointIndex].CenterX
                : null,
            session.WaypointIndex < session.Waypoints.Count
                ? session.Waypoints[session.WaypointIndex].FootY
                : null,
            motionSequenceDiagnostic,
            jumpMotion.JumpCount,
            jumpMotion.MinimumPeakRisePixels,
            jumpMotion.MaximumPeakRisePixels,
            jumpMotion.FirstTakeoffTick,
            jumpMotion.FirstApexTick,
            jumpMotion.FirstLandingTick,
            jumpMotion.FirstReleaseTick,
            jumpMotion.TotalJumpHoldTicks,
            jumpMotion.Diagnostic,
            fallMotion.FallCount,
            fallMotion.DropThroughCount,
            fallMotion.FirstFallTakeoffTick,
            fallMotion.FirstFallLandingTick,
            fallMotion.FirstDropThroughTick,
            fallMotion.FirstDropLandingTick,
            fallMotion.MaximumDropPulseTicks,
            fallMotion.Diagnostic,
            session.LavaContactObserved,
            session.RouteDiagnostic,
            string.Join(";", session.Waypoints.Select(waypoint =>
                $"{waypoint.MoveKind}@{waypoint.CenterX:0.0},{waypoint.FootY:0.0}")),
            session.RoutePathTrace,
            session.TerrainDiagnostic,
            passed ? string.Empty : BuildMovementTrace(scenarioFrames),
            engineEdgeSummary);

        session.Results.Add(result);
        Plugin.Log($"[mobility-test] {(passed ? "PASS" : "FAIL")} {scenario.Id}: {reason}; " +
                   $"engineEdges=({engineEdgeSummary}); recovery={session.RecoveryCauses.Count}[{string.Join("->", session.RecoveryCauses)}]; " +
                   $"recoveryJump={session.RecoveryRouteHadJump}; replans={session.TotalRecoveryReplans}; " +
                   $"jump={jumpMotion.Diagnostic}; fall={fallMotion.Diagnostic}; ticks={session.ScenarioTicks} " +
                   $"pos=({player.position.X:0.0},{player.position.Y:0.0}) vel=({player.velocity.X:0.00},{player.velocity.Y:0.00})");
        session.ScenarioIndex++;
        session.NeedsScenarioSetup = true;
    }

    private static void FinishRun(Session session)
    {
        int passed = session.Results.Count(result => result.Passed);
        int failed = session.Results.Count - passed;
        string path = SaveReport(session, "completed");
        Plugin.Log($"[mobility-test] completed run={session.RunId} passed={passed} failed={failed}/{session.Results.Count} report='{path}'");
        Restore(session);
    }

    private static string SaveReport(Session session, string status)
    {
        string assemblyPath = typeof(Player).Assembly.Location;
        string assemblyHash = "";
        if (!string.IsNullOrWhiteSpace(assemblyPath) && File.Exists(assemblyPath))
        {
            using FileStream stream = File.OpenRead(assemblyPath);
            assemblyHash = Convert.ToHexString(SHA256.HashData(stream));
        }

        var report = new RunReport(
            session.RunId,
            status,
            session.TerminationReason,
            session.StartedUtc,
            DateTimeOffset.UtcNow,
            Main.worldName,
            typeof(Player).Assembly.GetName().Name ?? "Terraria",
            typeof(Player).Assembly.GetName().Version?.ToString() ?? "unknown",
            typeof(Player).Assembly.ManifestModule.ModuleVersionId.ToString("D"),
            assemblyHash,
            session.OriginX,
            session.FloorY,
            session.PlayerSlot,
            session.Results.ToArray(),
            session.Frames.ToArray(),
            session.EngineEdges.ToArray());

        string root = Path.GetFullPath(Path.Combine(TShock.SavePath, Plugin.PluginName, "mobility-tests"));
        Directory.CreateDirectory(root);
        string path = Path.Combine(root, $"mobility-{session.RunId}-{status}.json");
        File.WriteAllText(path, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
        return path;
    }

    private static void Abort(Session session, string reason)
    {
        session.TerminationReason = reason;
        Plugin.Log($"[mobility-test] ABORT run={session.RunId}: {reason}");
        try
        {
            SaveReport(session, "aborted");
        }
        catch (Exception ex)
        {
            Plugin.Log($"[mobility-test] report save failed: {ex.Message}");
        }
        finally
        {
            Restore(session);
        }
    }

    private static void Restore(Session session)
    {
        if (!ReferenceEquals(_session, session) &&
            !ReferenceEquals(Main.player.ElementAtOrDefault(session.PlayerSlot), session.Player))
        {
            Main.autoSave = session.OriginalAutoSave;
            return;
        }

        try
        {
            foreach (TileBackup backup in session.TileBackups)
                backup.Target.CopyFrom(backup.Snapshot);
        }
        catch (Exception ex)
        {
            Plugin.Log($"[mobility-test] tile restore error: {ex}");
        }

        try
        {
            if (session.PlayerSlot >= 0 && session.PlayerSlot < Main.player.Length &&
                ReferenceEquals(Main.player[session.PlayerSlot], session.Player))
                Main.player[session.PlayerSlot] = session.OriginalPlayer!;
        }
        catch (Exception ex)
        {
            Plugin.Log($"[mobility-test] player slot restore error: {ex}");
        }
        finally
        {
            Main.autoSave = session.OriginalAutoSave;
            if (ReferenceEquals(_session, session))
                _session = null;
        }
    }
}

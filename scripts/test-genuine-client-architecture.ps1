$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Push-Location $root
try {
    # Git removes tracked source files, but a local pull does not remove
    # ignored/untracked build output (bin/obj). Ignore those leftovers while
    # still rejecting any actual legacy C# project/source in the old folder.
    $legacyRoot = 'client/BotClient'
    if (Test-Path -LiteralPath $legacyRoot -PathType Container) {
        $legacySources = Get-ChildItem -LiteralPath $legacyRoot -Recurse -File -ErrorAction Stop |
            Where-Object {
                $_.FullName -notmatch '[\\/](bin|obj)([\\/]|$)' -and
                $_.Extension -in @('.cs', '.csproj', '.props', '.targets')
            }
        if ($legacySources) {
            $legacySources | ForEach-Object { Write-Host "Legacy source: $($_.FullName)" }
            throw 'Legacy simulated movement source still exists under client/BotClient.'
        }
    }

    $forbidden = @(
        'plugin/TerrariaBot/TrClient.cs',
        'plugin/TerrariaBot/GoalDriver.cs',
        'plugin/TerrariaBot/PathExecutor.cs',
        'plugin/TerrariaBot/TileDigger.cs',
        'plugin/TerrariaBot/Builder.cs'
    )
    foreach ($path in $forbidden) {
        if (Test-Path -LiteralPath $path -PathType Leaf) {
            throw "Legacy simulated movement source still exists: $path"
        }
    }

    $sources = Get-ChildItem 'plugin/TerrariaBot' -Filter '*.cs' -File
    $patterns = @(
        'new\s+TrClient\s*\(',
        '\.GameLoop\s*\(',
        '\bPlayerControls\b',
        '\b(?:player|plr|body)\s*\.\s*(?:position|velocity)\s*=(?!=)',
        '\.TPlayer\s*\.\s*(?:position|velocity)\s*=(?!=)',
        '\bTeleport\s*\('
    )
    $hits = $sources | Select-String -Pattern $patterns
    if ($hits) {
        $hits | ForEach-Object { Write-Host "$($_.Path):$($_.LineNumber): $($_.Line)" }
        throw 'Plugin source contains a legacy/manual player movement path.'
    }

    $botCmd = Get-Content 'plugin/TerrariaBot/BotCmd.cs' -Raw
    if ($botCmd -notmatch 'GenuineClientManager\.Start\(name,\s*info\)') {
        throw 'BotCmd.StartBody no longer starts the genuine Terraria client.'
    }
    $plugin = Get-Content 'plugin/TerrariaBot/Plugin.cs' -Raw
    if ($plugin -notmatch 'GenuineClientManager\.Drive\(\)') {
        throw 'Genuine client input driver is not called from the TShock game update.'
    }

    $adapterSources = Get-ChildItem 'client/ClientAdapter' -Filter '*.cs' -File
    $adapterPatterns = @(
        '\b(?:localPlayer|player)\s*\.\s*(?:position|velocity)\s*=(?!=)',
        '\b_player(?:Position|Velocity)\s*\.\s*SetValue\s*\(',
        '\b(?:SetPlayerPosition|SetPlayerVelocity|Teleport)\s*\('
    )
    $adapterHits = $adapterSources | Select-String -Pattern $adapterPatterns
    if ($adapterHits) {
        $adapterHits | ForEach-Object { Write-Host "$($_.Path):$($_.LineNumber): $($_.Line)" }
        throw 'ClientAdapter contains a direct local-player movement/teleport path.'
    }

    $gameRefs = Get-Content 'client/ClientAdapter/GameRefs.cs' -Raw
    if ($gameRefs -notmatch 'SetTrigger\(' -or $gameRefs -notmatch 'SetMouseButtons\(') {
        throw 'ClientAdapter no longer writes actual Terraria input triggers/mouse buttons.'
    }

    $dummy = Get-Content 'plugin/TerrariaBot/DummyPlayer.cs' -Raw
    $legacyBodyState = @(
        '\bCurrentPath\b', '\bPathIndex\b', '\bPathStartedTick\b',
        '\bPathTargetPoint\b', '\bGoalKind\b', '\bGoalCount\b',
        '\bGoalTileNoPathFailures\b', '\bGoalTileBlacklistUntil\b',
        '\bDigX\b', '\bDigY\b', '\bDigRemaining\b',
        '\bDigSwingCD\b', '\bBuildKind\b', '\bBuildStage\b',
        '\bBuildTargetX\b', '\bRoamPos\b', '\bNextRoamTime\b',
        '\bStuckPos\b', '\bProjCycleIdx\b', '\bDodgeCD\b',
        '\bUseTime\b'
    )
    $legacyStateHits = $legacyBodyState | Where-Object { $dummy -match $_ }
    if ($legacyStateHits) {
        throw "DummyPlayer still contains legacy simulated-body state: $($legacyStateHits -join ', ')"
    }

    $panel = Get-Content 'scripts/terrariabot-control-panel.ps1' -Raw
    $updaterScript = Get-Content 'scripts/update-build-deploy.ps1' -Raw
    if ($panel -match 'BotClientDll|BotClient process started|BotClient according') {
        throw 'Control panel still depends on the removed BotClient runtime.'
    }
    if (-not $panel.Contains('genuine-client') -or -not $panel.Contains('started real Terraria process')) {
        throw 'Control panel does not recognize genuine Terraria client startup.'
    }

    $botCommands = Get-Content 'plugin/TerrariaBot/BotCmd.cs' -Raw
    $panelAsyncHttp = Get-Content 'scripts/TerrariaBotPanelAsyncHttp.cs' -Raw
    if ($panel -notmatch 'System\.Windows\.Forms\.TabControl' -or
        $panel -notmatch 'Консоль TShock' -or
        $panel -notmatch 'Задачи бота' -or
        $panel -notmatch '\$script:DevelopmentTrackBar' -or
        $panel -notmatch '\$developmentPanel\.SetColumnSpan\(\$developmentHint,\s*4\)' -or
        $panel -match '\[System\.Windows\.Forms\.TableLayoutPanel\]::SetColumnSpan' -or
        $panel -notmatch 'bot development' -or
        $panel -notmatch 'Применить' -or
        $updaterScript -notmatch 'function Close-ControlPanelForUpdate' -or
        $updaterScript -notmatch '\.CloseMainWindow\(\)' -or
        $updaterScript -notmatch 'Start-ControlPanelAfterUpdate' -or
        $panel -notmatch 'Логи' -or
        $panel -notmatch 'function Flush-PanelLogQueue' -or
        $panel -notmatch 'function Complete-PanelHttpRequests' -or
        $panel -notmatch 'TerrariaBotPanelAsyncHttp\]::GetAsync' -or
        $panel -notmatch 'bot tasks' -or
        $panel -notmatch 'LOCALAPPDATA.*TerrariaBot\\Logs' -or
        $panel -notmatch 'BotLogPath') {
        throw 'Control panel must provide separate overview, TShock console, bot task and log tabs, persistent log paths, and queued/async UI updates.'
    }
    $timerStart = $panel.IndexOf('$timer.Add_Tick({')
    $timerEnd = $panel.IndexOf('$script:Form.Add_FormClosed({', $timerStart)
    if ($timerStart -lt 0 -or $timerEnd -lt 0) {
        throw 'Control panel timer block could not be located.'
    }
    $timerBody = $panel.Substring($timerStart, $timerEnd - $timerStart)
    foreach ($blockingCall in @('Test-LlmHealth', 'Find-ProjectLlmProcess', 'Get-ExternalTShockProcess', 'Invoke-TShockRestRequest')) {
        if ($timerBody.Contains($blockingCall)) {
            throw "Control panel timer must not perform blocking operation: $blockingCall"
        }
    }
    if ($botCommands -notmatch 'case "tasks"' -or
        $botCommands -notmatch 'TASK\|' -or
        $botCommands -notmatch 'BrainHttp\.CurrentOrder' -or
        $botCommands -notmatch 'BrainHttp\.Tel') {
        throw 'The /bot tasks command must expose the current order and live genuine-client telemetry.'
    }
    if ($panelAsyncHttp -notmatch 'GetResponseAsync' -or
        $panelAsyncHttp -notmatch 'Task\.WhenAny' -or
        $panelAsyncHttp -notmatch 'request\.Abort') {
        throw 'The panel HTTP helper must use async requests with a bounded timeout and cancellation.'
    }

    $navigationMap = Get-Content 'plugin/TerrariaBot/NavigationMap.cs' -Raw
    if ($navigationMap -notmatch 'internal readonly bool Known;' -or
        $navigationMap -notmatch 'if \(active && !validType\)' -or
        $navigationMap -notmatch 'if \(!tile\.Known\)' -or
        $navigationMap -notmatch 'IntersectsUnknown\(position, width, height\)') {
        throw 'NavigationMap must treat unknown active tiles and out-of-snapshot player poses as blocked, never as empty air or support.'
    }

    $mobilityRunnerSource = Get-Content 'plugin/TerrariaBot/MobilityTestRunner.cs' -Raw
    $engineSandbox = Get-Content 'plugin/TerrariaBot/EngineSandbox.cs' -Raw
    $mobilityRunner = $mobilityRunnerSource + "`n" + $engineSandbox
    if ($mobilityRunnerSource -notmatch 'EngineSandbox\.StepScenario\(player, session\.PlayerSlot, input\)' -or
        $mobilityRunnerSource -cmatch 'player\.Update\s*\(' -or
        $engineSandbox -notmatch 'player\.Update\(playerSlot\)') {
        throw 'MobilityTestRunner must delegate one genuine Player.Update step to the shared EngineSandbox.'
    }
    $oracleForbiddenPhysics = @(
        'BaseJumpSpeed',
        'BaseJumpDuration',
        'GravityEnvelope',
        'BaseRunAcceleration',
        'MaxJumpHeight',
        'MaxJumpHorizontal',
        'MaxSafeDrop',
        'RunSpeedEnvelope',
        'LandingEdgeOverlapPixels',
        'EngineCandidateLandingOverlapPixels',
        'EstimatedVerticalGravityPerTick',
        'HorizontalNoInputDeceleration',
        'EstimateHorizontalCoastBeforeLanding',
        'CalculateBaseJumpHorizontalDistance'
    )
    foreach ($forbiddenPhysics in $oracleForbiddenPhysics) {
        if ($engineSandbox.Contains($forbiddenPhysics)) {
            throw "EngineSandbox must delegate physical behavior to Terraria.Player.Update; forbidden model symbol found: $forbiddenPhysics"
        }
    }
    if ($engineSandbox -notmatch 'player\.Update\(playerSlot\)' -or
        $engineSandbox -notmatch 'player\.active = true' -or
        $engineSandbox -notmatch 'player\.active = false') {
        throw 'EngineSandbox must execute exactly the original Player.Update on the temporary test player.'
    }
    $oracleHost = Get-Content 'plugin/TerrariaBot/EngineOracleHost.cs' -Raw
    $navMapSource = Get-Content 'plugin/TerrariaBot/NavigationMap.cs' -Raw
    $configuration = Get-Content 'plugin/TerrariaBot/Configuration.cs' -Raw
    $pluginSource = Get-Content 'plugin/TerrariaBot/Plugin.cs' -Raw
    $oracleChecks = @(
        @{ Name = 'OracleMode defaults to false'; Passed = $configuration.Contains('public bool OracleMode { get; set; } = false;') },
        @{ Name = 'Oracle pipe/world settings exist'; Passed = $configuration.Contains('OraclePipeName') -and $configuration.Contains('OracleWorldName') },
        @{ Name = 'Oracle startup branches before bot initialization'; Passed = $pluginSource.Contains('if (loadedConfig?.OracleMode == true)') -and $pluginSource.Contains('EngineOracleHost.Configure') },
        @{ Name = 'Oracle mode has a dedicated update hook'; Passed = $pluginSource.Contains('OnOracleGameUpdate') },
        @{ Name = 'Oracle requires dedicated mode and exact world'; Passed = $oracleHost.Contains('Main.netMode != 2') -and $oracleHost.Contains('string.Equals(Main.worldName, _worldName, StringComparison.Ordinal)') },
        @{ Name = 'Oracle disables autosave'; Passed = $oracleHost.Contains('Main.autoSave = false') },
        @{ Name = 'Oracle uses a local named pipe'; Passed = $oracleHost.Contains('NamedPipeServerStream') },
        @{ Name = 'Oracle loads a real NavigationMap tile snapshot'; Passed = $oracleHost.Contains('EngineSandbox.LoadArenaSnapshot(arena)') -and $navMapSource.Contains('ToEngineOracleArenaDto()') },
        @{ Name = 'Oracle creates a fresh player clone from state'; Passed = $oracleHost.Contains('EngineSandbox.CreateBarePlayer(slot)') -and $oracleHost.Contains('EngineSandbox.ApplyPlayerState(player, _playerState)') },
        @{ Name = 'Oracle executes original Player.Update once per server update'; Passed = $oracleHost.Contains('EngineSandbox.StepScenario(rollout.Player, rollout.PlayerSlot, input)') -and $oracleHost.Contains('StepActiveRollout();') },
        @{ Name = 'Oracle isolates deterministic random state'; Passed = $oracleHost.Contains('new Terraria.Utilities.UnifiedRandom(options.Seed)') -and $oracleHost.Contains('Main.rand = rollout.Random') },
        @{ Name = 'Oracle emits per-tick engine trace'; Passed = $oracleHost.Contains('EngineOracleFrameSampleDto') -and $oracleHost.Contains('rollout.Frames.ToArray()') }
        @{ Name = 'Oracle benchmarks original Player.Update over at least ten thousand calls'; Passed = $oracleHost.Contains('EngineOracleProtocol.Benchmark => HandleBenchmark(request)') -and $oracleHost.Contains('player.Update(slot)') -and $oracleHost.Contains('Stopwatch.GetTimestamp()') -and $oracleHost.Contains('options.UpdateCalls < 10000') }
    )
    foreach ($check in $oracleChecks) {
        if (-not $check.Passed) {
            throw "OracleMode architecture check failed: $($check.Name)"
        }
    }
    $steering = Get-Content 'plugin/TerrariaBot/GenuineClientSteering.cs' -Raw
    $clientManager = Get-Content 'plugin/TerrariaBot/GenuineClientManager.cs' -Raw
    $steeringTests = Get-Content 'tests/TerrariaBot.SteeringTests/Program.cs' -Raw
    $mobilityTestScript = Get-Content 'scripts/run-bot-mobility-tests.ps1' -Raw
    if ($mobilityRunner -notmatch 'string Status,' -or
        $mobilityRunner -notmatch 'string\? TerminationReason,' -or
        $mobilityRunner -notmatch 'session\.TerminationReason = reason;' -or
        $mobilityTestScript -notmatch '\$null -eq \$abortedReport') {
        throw 'Mobility terminal reports must preserve the abort reason, and the separate mobility test runner must not send a redundant stop after an aborted report.'
    }
    if ($mobilityRunner -notmatch 'GenuineClientSteering\.DropThroughPulseDurationTicks' -or
        $mobilityRunner -notmatch 'GenuineClientSteering\.DropThroughCooldownTicks' -or
        $mobilityRunner -notmatch 'GenuineClientSteering\.ApplyDropThroughPulse' -or
        $clientManager -notmatch 'GenuineClientSteering\.ApplyDropThroughPulse' -or
        $steering -notmatch 'internal static AdapterInput ApplyDropThroughPulse' -or
        $steering -notmatch 'Jump = false' -or
        $steering -notmatch 'DropThroughPulseDurationTicks = 2' -or
        $steering -notmatch 'DropThroughCooldownTicks = 54' -or
        $steering -notmatch 'DropThroughRetryDelay = TimeSpan\.FromMilliseconds\(900\)' -or
        $steering -notmatch 'one-way-platform drops must use Down without Jump' -or
        $clientManager -notmatch 'entry\.NextDropUtc = now \+ GenuineClientSteering\.DropThroughRetryDelay' -or
        $clientManager -match 'if \(waypoint\.MoveKind == SurfaceMoveKind\.DropThrough\)\s*entry\.NextDropUtc = DateTime\.MinValue') {
        throw 'Successive platform drops must preserve the shared 900 ms retry cooldown in the live controller and engine runner.'
    }
    if ($mobilityRunner -notmatch 'internal static IEnumerable<FieldInfo> GetInstanceFields\(Type type\)' -or
        $mobilityRunner -notmatch 'BindingFlags\.DeclaredOnly' -or
        $mobilityRunner -notmatch 'current = current\.BaseType') {
        throw 'EngineSandbox must enumerate private instance fields across the complete Tile inheritance chain.'
    }
    $mobilityScenarioIds = [regex]::Matches($mobilityRunner, 'new\("(?<id>M\d{3}-[^"]+)"')
    if ($mobilityScenarioIds.Count -ne 84) {
        throw "Expected 84 vanilla mobility scenarios (77 existing cases + seven horizontal-gap/frontier regressions), found $($mobilityScenarioIds.Count)."
    }
    foreach ($requiredScenario in @(
        'M080-ten-tile-gap-short-approach',
        'M081-ten-tile-gap-medium-runway',
        'M082-ten-tile-gap-long-runway',
        'M083-ten-tile-gap-with-forward-momentum',
        'M084-eleven-tile-gap-unreachable',
        'M085-partial-frontier-before-eleven-tile-gap',
        'M086-engine-verified-ten-tile-gap'
    )) {
        if ($mobilityRunner -notmatch [regex]::Escape($requiredScenario)) {
            throw "Mobility regression suite is missing required horizontal-jump scenario: $requiredScenario"
        }
    }
    $surfaceNavigator = Get-Content 'plugin/TerrariaBot/SurfaceNavigator.cs' -Raw
    if ($surfaceNavigator -match 'initialHorizontalSpeed\s*=\s*Math\.Max\(\s*MinimumRunUpLaunchSpeed') {
        throw 'SurfaceNavigator must not grant synthetic horizontal launch speed for a RunUp waypoint.'
    }
    foreach ($requiredScenario in @(
        'M005-brake-to-stop',
        'M006-reverse-under-momentum',
        'M007-stop-before-edge',
        'M012-low-ceiling-blocked-jump',
        'M031-narrow-zigzag-turns',
        'M032-multi-level-steps-and-platform',
        'M038-world-changes-mid-route',
        'M039-start-with-rightward-momentum',
        'M041-rope-climb-up',
        'RequireRopeExitJump: true',
        'M042-rope-climb-down',
        'M043-flat-long-walk-left',
        'M044-flat-brake-and-stop-left',
        'M045-flat-reverse-left-momentum-to-right',
        'M046-flat-short-approach-right',
        'M047-flat-short-approach-left',
        'M048-jump-over-three-block-wall',
        'M049-jump-to-four-tile-ledge',
        'M050-jump-to-five-tile-ledge',
        'M051-jump-to-six-tile-ledge',
        'M052-unreachable-seven-tile-ledge',
        'M053-jump-left-over-two-block-wall',
        'M054-jump-across-six-tile-gap',
        'M055-two-successive-wide-gap-jumps',
        'M056-low-ceiling-blocks-two-block-jump',
        'M057-fall-off-raised-ledge-right',
        'M058-fall-off-raised-ledge-left',
        'M059-drop-through-to-lower-platform',
        'M060-drop-through-two-platform-layers',
        'M061-fall-to-narrow-platform',
        'M062-reject-fall-over-safe-limit',
        'M063-fall-with-rightward-momentum',
        'M064-fall-with-leftward-momentum',
        'M065-one-block-step-down-without-jump',
        'M066-fall-to-lower-supported-platform',
        'M067-exact-maximum-safe-drop',
        'M068-three-consecutive-platform-drops',
        'M069-recover-after-unexpected-support-loss',
        'RequiredRecoveryCause: GenuineRecoveryCause.UnexpectedSupportLoss',
        'M070-recover-after-stalled-waypoint',
        'RequiredRecoveryCause: GenuineRecoveryCause.StalledWaypoint',
        'M071-alternate-route-after-failed-edge',
        'SeedFailedFirstTransition: true',
        'RequireAvoidFailedTransition: true',
        'M072-frontier-expands-into-unvisited-sector',
        'SeedVisitedFrontier: true',
        'frontierOrigin=',
        'previouslyVisited=',
        'selected=',
        'M073-recovery-selects-older-safe-platform',
        'SeedSafeSpotFallback: true',
        'newestUnsafeSafeSurface=',
        'selectedOlderSafeSurface=',
        'M074-long-trip-checkpoints-survive-mid-route-change',
        'RequireTripCheckpoint: true',
        'completedSegment: true',
        'TripCheckpointCount',
        'M075-seeded-mixed-terrain-west-to-east',
        'M076-seeded-mixed-terrain-east-to-west',
        'M077-seeded-world-window-boundaries',
        'M078-short-runway-direct-jump',
        'M079-short-supported-run-up',
        'RequireRunUp: true',
        'MinimumJumpRisePixels: 60f',
        'BuildSeededMixedTerrain',
        'Seed: 7075',
        'Seed: 7076',
        'Seed: 7077',
        'RequireNoLavaContact: true',
        'RequireWorldBoundaryRejection: true',
        'outsideWorldRouteRejected=true',
        'snapshotBoundaryBlocks=',
        'TryReadPlayerBooleanField',
        'LavaContactObserved',
        'RecordTransitionOutcome',
        'TryGetScenarioTransitionForWaypoint',
        'TryGetFailedScenarioTransition',
        'RouteContainsTransition',
        'RequireJumpInRecoveryRoute: true',
        'MinimumRecoveryEvents: 1',
        'ValidateFallMotionSequence',
        'FallMotionSample',
        'groundedBeforeUpdate',
        'MinimumFallCount: 1',
        'MinimumDropThroughCount: 1',
        'RequireFallLanding: true',
        'ValidateHorizontalMotionSequence',
        'ValidateJumpMotionSequence',
        'MinimumJumpRisePixels: 95f',
        'StableLandingTicks: 3',
        'RequireHorizontalAcceleration: true',
        'RequireHorizontalBraking: true',
        'RequireDirectionReversal: true',
        'RequireGroundedThroughout: true'
    )) {
        if (-not $mobilityRunner.Contains($requiredScenario)) {
            throw "Vanilla mobility scenario is missing: $requiredScenario"
        }
    }
    if ($mobilityRunner -notmatch 'ArenaWidth = 160' -or
        $mobilityRunner -notmatch 'FindUnsafeTileInArena' -or
        $mobilityRunner -notmatch 'Main\.tileFrameImportant' -or
        $mobilityRunner -notmatch 'Main\.tileContainer' -or
        $mobilityRunner -notmatch 'Main\.tileSign' -or
        $mobilityRunner -notmatch 'tile\.liquid > 0' -or
        $mobilityRunner -notmatch 'OriginalAutoSave = Main\.autoSave' -or
        $mobilityRunner -notmatch 'Main\.autoSave = false' -or
        $mobilityRunner -notmatch 'Main\.autoSave = session\.OriginalAutoSave' -or
        $mobilityRunner -notmatch 'for\s*\(\s*int\s+step\s*=\s*1;\s*step\s*<=\s*6;\s*step\+\+\)' -or
        $mobilityRunner -notmatch 'SetMazeGate\(x \+ 12, y, highOpening: false\)') {
        throw 'Mobility scenario geometry and test-arena safety/restore invariants regressed.'
    }

    $navigationLearning = Get-Content 'plugin/TerrariaBot/NavigationLearning.cs' -Raw
    $surfaceNavigator = Get-Content 'plugin/TerrariaBot/SurfaceNavigator.cs' -Raw
    if ($navigationLearning -notmatch 'Dictionary<string, NavigationTransitionMemory> Transitions' -or
        $navigationLearning -notmatch '45d' -or
        $navigationLearning -notmatch 'TransitionKey' -or
        $surfaceNavigator -notmatch 'GetTransitionCostAdjustment' -or
        $surfaceNavigator -notmatch 'record struct SurfaceRouteEdge' -or
        $surfaceNavigator -notmatch 'TransitionEdges' -or
        $clientManager -notmatch 'NavigationLearning\.RecordTransitionOutcome' -or
        $clientManager -notmatch 'TryGetFailedRouteTransition' -or
        $clientManager -notmatch 'RouteEdges' -or
        $mobilityRunner -notmatch 'NavigationMemory\.GetSnapshot' -or
        $mobilityRunner -notmatch 'TryGetFailedScenarioTransition' -or
        $mobilityRunner -notmatch 'RouteEdges' -or
        $steeringTests -notmatch 'TestNavigationTransitionLearning') {
        throw 'Stage 3 detour planning must persist bounded failed-edge memory, feed it into the surface A* costs, and test it.'
    }

    if ($mobilityRunner -notmatch 'player\.Update\(playerSlot\)' -or
        $mobilityRunner -notmatch 'SurfaceNavigator\.FindRoute' -or
        $mobilityRunner -notmatch 'GenuineClientSteering\.Compute' -or
        $mobilityRunner -notmatch 'float StartVelocityX = 0f' -or
        $mobilityRunner -notmatch 'scenario\.StartVelocityX' -or
        $mobilityRunner -notmatch 'ScenarioTime\(session\)' -or
        $mobilityRunner -notmatch 'RouteIntermediateSegment' -or
        $mobilityRunner -notmatch 'bool RequireStopped = false' -or
        $mobilityRunner -notmatch 'Action<int, int, int>\? BeforeTick' -or
        $mobilityRunner -notmatch 'scenario\.BeforeTick\?\.Invoke' -or
        $mobilityRunner -notmatch 'scenario\.RequireStopped' -or
        $mobilityRunner -notmatch 'scenario\.RequireRunUp' -or
        $mobilityRunner -notmatch 'scenario\.RequireNoRunUp' -or
        $mobilityRunner -notmatch 'SurfaceMoveKind\.RunUp' -or
        $mobilityRunner -notmatch 'scenario\.RequireRopeExitJump' -or
        $mobilityRunner -notmatch 'scenario\.MinimumFallCount' -or
        $mobilityRunner -notmatch 'scenario\.MinimumDropThroughCount' -or
        $mobilityRunner -notmatch 'scenario\.RequireFallLanding' -or
        $mobilityRunner -notmatch 'scenario\.MinimumRecoveryEvents' -or
        $mobilityRunner -notmatch 'scenario\.RequiredRecoveryCause' -or
        $mobilityRunner -notmatch 'scenario\.BeforeTick\?\.Invoke' -or
        $mobilityRunner -notmatch 'ClearTile\(tileX, y\)' -or
        $mobilityRunner -notmatch 'fallMotion\.Diagnostic' -or
        $mobilityRunner -notmatch 'waypoint\.MoveKind == SurfaceMoveKind\.Jump' -or
        $mobilityRunner -notmatch 'Math\.Abs\(player\.velocity\.X\) <= 0\.8f' -or
        $mobilityRunner -notmatch 'scenario\.Seed' -or
        $mobilityRunner -notmatch 'session\.RecoveryReplans' -or
        $mobilityRunner -notmatch 'ScenarioIndex > 0' -or
        $mobilityRunner -notmatch 'CreateBarePlayer\(session\.PlayerSlot\)' -or
        $mobilityRunner -notmatch 'snapshot\.CopyFrom\(target\)' -or
        $mobilityRunner -notmatch 'backup\.Target\.CopyFrom\(backup\.Snapshot\)' -or
        $mobilityRunner -notmatch 'vanillaTile\.ClearEverything\(\)' -or
        $mobilityRunner -notmatch 'ArenaAboveTiles = 24' -or
        $mobilityRunner -notmatch 'ArenaBelowTiles = 48' -or
        $mobilityRunner -notmatch 'FindActiveEntityInArena' -or
        $mobilityRunner -notmatch 'string\.Equals\(Main\.worldName, "TerrariaBotTest"' -or
        $mobilityRunner -notmatch 'Main\.npc\.Length' -or
        $mobilityRunner -notmatch 'Main\.projectile\.Length' -or
        $mobilityRunner -notmatch 'projectile\.type == ProjectileID\.FallingStar' -or
        $mobilityRunner -notmatch 'projectile\.owner == Main\.maxPlayers' -or
        $mobilityRunner -notmatch 'projectile\.friendly' -or
        $mobilityRunner -notmatch '!projectile\.hostile' -or
        $mobilityRunner -notmatch 'SetRopeColumn' -or
        $mobilityRunner -notmatch 'Main\.tileRope' -or
        $mobilityRunner -match 'player\.position\s*=' -or
        $mobilityRunner -match 'player\.velocity\s*=' -or
        $mobilityRunner -match 'Terraria\.exe|Process\.Start') {
        throw 'Mobility tests must call the real Terraria Player.Update and production planner/steering, without a second physics implementation or a client process.'
    }
    if ($plugin -notmatch 'MobilityTestRunner\.Update\(\)' -or
        $botCmd -notmatch 'MobilityTestRunner\.Start\(\)' -or
        $botCmd -notmatch 'MobilityTestRunner\.Status\(\)' -or
        $botCmd -notmatch 'MobilityTestRunner\.Stop\(\)') {
        throw 'Vanilla engine mobility runner is not wired to the server tick and /bot mobility command.'
    }

    $hybrid = Get-Content 'plugin/TerrariaBot/HybridBodies.cs' -Raw
    if ($hybrid -notmatch 'LoginTimeoutTicks\s*=\s*5\s*\*\s*60\s*\*\s*60') {
        throw 'Genuine-client login timeout must allow five minutes for game startup.'
    }

    $startingKitPath = 'plugin/TerrariaBot/StartingKit.cs'
    if (Test-Path -LiteralPath $startingKitPath -PathType Leaf) {
        throw 'Manual starter-kit implementation still exists.'
    }
    if ($hybrid -match 'StartingKit|SyncEquipment') {
        throw 'HybridBodies still mutates the genuine client inventory during binding.'
    }
    if ($panel -match 'BotPendingAt|TotalSeconds\s*-gt\s*180|не подтвердил запуск за \d+') {
        throw 'Control panel still has a client startup timeout.'
    }

    $gameRefs = Get-Content 'client/ClientAdapter/GameRefs.cs' -Raw
    if ($gameRefs -notmatch 'Terraria\.GameContent\.UI\.States\.UICharacterCreation' -or
        $gameRefs -notmatch '_playerWidth = RequireField\(_playerType, "width"' -or
        $gameRefs -notmatch '_playerHeight = RequireField\(_playerType, "height"' -or
        $gameRefs -notmatch 'snap\.Width = \(int\)_playerWidth\.GetValue\(player\)' -or
        $gameRefs -notmatch 'snap\.Height = \(int\)_playerHeight\.GetValue\(player\)' -or
        $gameRefs -notmatch 'FinishCreatingCharacter' -or
        $gameRefs -notmatch 'SetupPlayerStatsAndInventoryBasedOnDifficulty' -or
        $gameRefs -notmatch '_playerFileDataCreateAndSave\.Invoke' -or
        $gameRefs -notmatch 'File\.Copy\(source, destination, false\)') {
        throw 'Bot characters must use Terraria UICharacterCreation, its native starter-inventory routine, and a backup of the old local file.'
    }
    if ($gameRefs -match 'SetDefaults\(3507|SetDefaults\(3509|SetDefaults\(3506') {
        throw 'ClientAdapter must not inject starter items directly; Terraria owns character creation.'
    }
    $adapterHost = Get-Content 'client/ClientAdapter/AdapterHost.cs' -Raw
    if ($adapterHost -notmatch 'CharacterCreationWarmupCallbacks\s*=\s*300' -or
        $adapterHost -notmatch '_menuCallbacks\s*<\s*CharacterCreationWarmupCallbacks') {
        throw 'Character creation must wait for Terraria menu/content initialization before invoking its UI flow.'
    }

    $adapterProtocol = Get-Content 'client/ClientAdapter/Protocol.cs' -Raw
    foreach ($required in @('recreateCharacterOnFirstLaunch', 'characterInitializationMarkerPath', 'characterBackupDirectory')) {
        if (-not $adapterProtocol.Contains($required)) {
            throw "Adapter character initialization configuration is missing: $required"
        }
    }

    $manager = Get-Content 'plugin/TerrariaBot/GenuineClientManager.cs' -Raw
    if ($manager -notmatch 'recreateCharacterOnFirstLaunch\s*=\s*true' -or
        $manager -notmatch 'characterInitializationMarkerPath' -or
        $manager -notmatch 'ReadInt\(root, "width"\)' -or
        $manager -notmatch 'ReadInt\(root, "height"\)' -or
        $manager -notmatch 'adapterWidth != body\.width' -or
        $manager -notmatch 'adapterHeight != body\.height') {
        throw 'GenuineClientManager must request a one-time bot character reset and fail closed when client/server hitboxes disagree.'
    }
    $adapterProtocol = Get-Content 'client/ClientAdapter/Protocol.cs' -Raw
    $adapterHost = Get-Content 'client/ClientAdapter/AdapterHost.cs' -Raw
    if ($adapterProtocol -notmatch 'DataMember\(Name = "width", Order = 65\)' -or
        $adapterProtocol -notmatch 'DataMember\(Name = "height", Order = 66\)' -or
        $adapterHost -notmatch 'Width = s\.Width' -or
        $adapterHost -notmatch 'Height = s\.Height') {
        throw 'ClientAdapter telemetry must expose the genuine local-player hitbox dimensions.'
    }

    $needs = Get-Content 'plugin/TerrariaBot/NeedsDriver.cs' -Raw
    $manualRoute = Get-Content 'plugin/TerrariaBot/ManualRouteRunner.cs' -Raw
    if ($manualRoute -notmatch 'ReleaseBlockedMovementOrder\(bot, challenge, "finish"\)' -or
        $manualRoute -notmatch 'ReleaseBlockedMovementOrder\(bot, challenge, "start"\)' -or
        $manualRoute -notmatch 'BrainHttp\.SetOrder\(bot\.Name, "rest", 0, 0, "manual-stage1-blocked", 0\)') {
        throw 'A blocked Stage 1 route must save its failure and replace the stale goto order with rest so recovery cannot continue moving the bot.'
    }

    if ($needs -notmatch 'FindSurfaceRouteToTile' -or
        $needs -notmatch 'NavigationBlockedUntilTicks' -or
        $needs -notmatch 'NavigationBlockedBackoffTicks = 15 \* 60' -or
        $needs -notmatch 'MarkNavigationBlocked' -or
        $needs -notmatch 'ClearNavigationBlocked' -or
        $needs -notmatch 'IsValidCombatNpc\(NPC\? npc\)' -or
        $needs -notmatch '!npc\.SpawnedFromStatue' -or
        $needs -notmatch 'IsNavigationTargetBlocked' -or
        $needs -notmatch 'Where\(c => !IsNavigationTargetBlocked\(name, c\.X, c\.Y\)\)' -or
        $needs -notmatch 'SurfaceNavigator\.FindRoute' -or
        $needs -match 'PathFinder\.' -or
        $needs -notmatch 'scanStep = tileType == TileID\.Trees \? 1 : 4' -or
        $needs -notmatch 'GroupBy\(candidate => candidate\.X\)' -or
        $needs -notmatch 'ManualRouteRunner\.ControlsBot\(name\)' -or
        $manualRoute -notmatch 'internal static bool ControlsBot\(string name\)') {
        throw 'Autonomous exploration, retreat and resource selection must use the same surface graph, and tree scans must not skip one-tile trunks or retest the same trunk repeatedly.'
    }

    $navigationMap = Get-Content 'plugin/TerrariaBot/NavigationMap.cs' -Raw
    if ($navigationMap -notmatch 'tile\.halfBrick\(\)' -or
        $navigationMap -notmatch 'tile\.slope\(\)' -or
        $navigationMap -notmatch 'tile\.liquidType\(\)' -or
        $navigationMap -notmatch 'return new NavigationMap\(left, top, right, bottom\)') {
        throw 'Navigation map must preserve hammered tile geometry and liquid metadata.'
    }
    $surfaceNavigator = Get-Content 'plugin/TerrariaBot/SurfaceNavigator.cs' -Raw
    if ($surfaceNavigator -notmatch 'NavigationMap\.Capture' -or
        $surfaceNavigator -notmatch 'Collision\.SolidCollision' -or
        $surfaceNavigator -notmatch 'HasVanillaSolidSupport' -or
        $surfaceNavigator -notmatch 'node.Platform || HasVanillaSolidSupport' -or
        $surfaceNavigator -notmatch 'map\.HasSupportBelow' -or
        $surfaceNavigator -notmatch 'Collision\.LavaCollision') {
        throw 'Surface navigation must use the vanilla solid-collision kernel with snapshot-boundary, lava and door checks.'
    }
    $manager = Get-Content 'plugin/TerrariaBot/GenuineClientManager.cs' -Raw
    $steering = Get-Content 'plugin/TerrariaBot/GenuineClientSteering.cs' -Raw
    if ($steering -notmatch 'RunUpLaunchTolerancePixels = 6f' -or
        $steering -notmatch 'CalculateRunUpLaunchOffset' -or
        $steering -notmatch 'ticksToLaunchSpeed' -or
        $steering -notmatch 'CalculateRunDistance' -or
        $surfaceNavigator -notmatch 'CalculateEarliestRunUpLaunchOffset' -or
        $surfaceNavigator -notmatch 'TryBuildSupportedRunUpPose' -or
        $surfaceNavigator -notmatch 'HasStableSupport\(player, map, candidate\)' -or
        $surfaceNavigator -notmatch 'MaximumRunUpDistance = 64f') {
        throw 'Run-up jump planning must account for the launch window and acceleration distance, then validate the complete supported contour to the actual launch point.'
    }
    if ($surfaceNavigator -notmatch 'runUpFallback = "run-up unavailable behind take-off stance"' -or
        $surfaceNavigator -notmatch 'TryFindSupportedRunUpStart' -or
        $surfaceNavigator -notmatch 'direct jump rejected' -or
        $steeringTests -notmatch 'shortRunwayDirectReach') {
        throw 'When a supported runway cannot be found behind the take-off stance, the navigator must fall back to a collision-checked direct jump without inventing speed.'
    }
    if ($surfaceNavigator -notmatch 'allowPartialFrontier' -or
        $surfaceNavigator -notmatch 'goalIndex = frontierIndex' -or
        $surfaceNavigator -notmatch 'nearestReachable=' -or
        $surfaceNavigator -notmatch 'rejectedFrontier=' -or
        $surfaceNavigator -notmatch 'IsPartialFrontier' -or
        $surfaceNavigator -notmatch 'IsEngineVerificationSegment' -or
        $surfaceNavigator -notmatch 'EffectiveLandingCenterX' -or
        $surfaceNavigator -notmatch 'EffectiveLandingFootY' -or
        $surfaceNavigator -notmatch 'jumpLandingSegment' -or
        $manager -notmatch 'EffectiveLandingCenterX' -or
        $mobilityRunner -notmatch 'EffectiveLandingCenterX' -or
        $surfaceNavigator -notmatch 'parentMoves\[cursor\] == SurfaceMoveKind\.Jump' -or
        $surfaceNavigator -notmatch 'routeDestination\.X' -or
        $surfaceNavigator -notmatch 'RequiresEngineConfirmation' -or
        $surfaceNavigator -notmatch 'CanJumpEngineCandidate' -or
        $surfaceNavigator -notmatch 'EngineVerifiedJumpPenalty' -or
        $clientManager -notmatch 'allowPartialFrontier: true' -or
        $clientManager -notmatch 'allowEngineVerifiedJumps: true' -or
        $needs -notmatch 'allowPartialFrontier: true' -or
        $needs -notmatch 'allowEngineVerifiedJumps: true' -or
        $clientManager -notmatch 'engine-edge result=observed-success' -or
        $clientManager -notmatch 'engine-edge result=observed-failure' -or
        $clientManager -notmatch 'engineVerificationSegment=\{result\.IsEngineVerificationSegment\}' -or
        $mobilityRunner -notmatch 'RequirePartialFrontierRoute' -or
        $mobilityRunner -notmatch 'RequireEngineVerifiedJumpCandidates' -or
        $mobilityRunner -notmatch 'forceEngineVerifiedJumpCandidates') {
        throw 'The planner must distinguish strict/partial routes, use bounded engine-verified candidates, and record live engine outcomes.'
    }
    $candidateStart = $surfaceNavigator.IndexOf('private static bool CanJumpEngineCandidate')
    if ($candidateStart -lt 0) {
        throw 'The provisional jump candidate filter could not be located.'
    }
    $candidateEnd = $surfaceNavigator.IndexOf('private static bool CanJump(', $candidateStart)
    if ($candidateEnd -le $candidateStart) {
        throw 'The provisional jump candidate filter boundary could not be located.'
    }
    $candidateBody = $surfaceNavigator.Substring($candidateStart, $candidateEnd - $candidateStart)
    if ($surfaceNavigator -notmatch 'MaxEngineVerifiedJumpCandidateAttempts = 128' -or
        $surfaceNavigator -notmatch 'engineCandidateAttempts < MaxEngineVerifiedJumpCandidateAttempts' -or
        $candidateBody -notmatch 'flightDistance > MaxJumpHorizontal' -or
        $candidateBody -notmatch 'HasStableSupport\(player, map, landing\)' -or
        $candidateBody -notmatch 'PoseClear\(player, map, landing\.X' -or
        $candidateBody -notmatch 'map\.IntersectsUnknown\(flightEnvelope' -or
        $candidateBody -notmatch 'map\.IntersectsLava\(flightEnvelope' -or
        $candidateBody -match 'CalculateBaseJumpHorizontalDistance|CanReachJumpLanding|landingTime|JumpApexTime') {
        throw 'Provisional jumps must use bounded topology/landing/hazard checks, a per-search candidate cap, and must not reapply the strict analytical ballistic reach filter.'
    }
    if ($mobilityRunner -notmatch 'EngineEdgeObservation' -or
        $mobilityRunner -notmatch 'EngineEdges\.ToArray\(\)' -or
        $mobilityRunner -notmatch 'RecordEngineEdgeSuccess' -or
        $mobilityRunner -notmatch 'RecordEngineEdgeFailure' -or
        $mobilityRunner -notmatch 'oracle=Player\.Update' -or
        $mobilityRunner -notmatch 'player\.Update\(playerSlot\)' -or
        $mobilityRunner -notmatch 'strictGraphDiagnosticComplete' -or
        $mobilityRunner -notmatch 'engine-edge oracle did not confirm every partial-route transition' -or
        $mobilityRunner -notmatch 'engine candidate path was not fully confirmed by Player.Update' -or
        $mobilityRunner -notmatch 'route\.IsEngineVerificationSegment' -or
        $mobilityRunner -notmatch 'route\.EngineVerifiedCandidateEdges != 1' -or
        $mobilityRunner -notmatch 'MinimumRoutePlans' -or
        $mobilityRunner -notmatch 'receding-horizon route count was below contract' -or
        $surfaceNavigator -notmatch 'EngineVerifiedCandidateEdges') {
        throw 'Mobility tests must record each real Player.Update edge outcome, verify graph diagnostics, exercise provisional jumps, and enforce replanning between jump segments.'
    }
    foreach ($required in @(
        'SurfaceMoveKind\.RunUpStart',
        'SurfaceMoveKind\.RunUp',
        'SurfaceMoveKind\.Takeoff',
        'SurfaceMoveKind\.Jump',
        'SurfaceMoveKind\.Fall',
        'SurfaceMoveKind\.DropThrough',
        'SurfaceMoveKind\.Climb',
        'CalculateRunUpDistance',
        'MaxJumpHeight = CalculateBaseJumpApexHeight\(\)',
        'BaseJumpSpeed = 5\.01f',
        'BaseJumpDuration = 15',
        'GravityEnvelope = 0\.4f',
        'JumpPhaseTwoStartSpeed = BaseJumpSpeed - GravityEnvelope \* 2f',
        'for \(float upwardSpeed = JumpPhaseTwoStartSpeed',
        'BaseRunAcceleration = 0\.08f',
        'CalculateRunSpeedAfterDistance',
        'CalculateBaseJumpHorizontalDistance',
        'availableHorizontalDistance',
        'RunSpeedEnvelope = 3f',
        'MinimumRunUpLaunchSpeed = GenuineClientSteering\.MinimumRunUpLaunchSpeed',
        'MaxFallSpeed = 10f',
        'MaxFallFrames = 90f',
        'MaxSafeDrop = 320f',
        'velocityY < -0.15f || velocityY > 0.65f',
        'MaxSegmentSpanPixels = 96f \* 16f',
        'map\.HasSupportBelow',
        'Collision\.SolidCollision',
        'map\.IntersectsLava',
        'CrossesOneWayPlatform',
        'IsClimbCorridorClear',
        'currentIndex == 0 && startedAirborne && move == SurfaceMoveKind\.Jump',
        'Collision\.LavaCollision'
    )) {
        if ($surfaceNavigator -notmatch $required) {
            throw "Surface navigation is missing a required movement primitive or collision check: $required"
        }
    }
    if ($manager -notmatch 'SurfaceNavigator\.FindRoute' -or
        $manager -notmatch 'RoutePlanFailures' -or
        $manager -notmatch 'RouteTerminalFailure' -or
        $manager -notmatch 'NeedsDriver\.MarkNavigationBlocked' -or
        $manager -notmatch 'route blocked after' -or
        $manager -notmatch 'SurfaceWaypoint' -or
        $manager -notmatch 'jumpRequested' -or
        $manager -notmatch 'GenuineClientSteering\.IsRunUpReady' -or
        $manager -notmatch 'GenuineClientSteering\.IsRunUpStartReady' -or
        $manager -notmatch 'GenuineClientSteering\.SteerForRunUp' -or
        $manager -notmatch 'GenuineClientSteering\.ApplyDropThroughPulse' -or
        $manager -notmatch 'Up = targetY' -or
        $manager -notmatch 'intermediateSegment' -or
        $manager -notmatch 'verticalVelocity < -0.15f || verticalVelocity > 0.65f') {
        throw 'Genuine client movement must execute surface waypoints using live telemetry, speed-gated run-ups, and real directional/jump/drop inputs.'
    }
    if ($steering -notmatch 'ResourceInteractionRangePixels = 80f' -or
        $needs -notmatch 'TileReachMath\.IsInTileInteractionRange' -or
        $needs -notmatch 'TileReachMath\.GetCenterRangePixels' -or
        $needs -notmatch 'Player\.tileRangeX' -or
        $needs -notmatch 'Player\.tileRangeY' -or
        $manager -notmatch 'TileReachMath\.IsInTileInteractionRange' -or
        $manager -notmatch 'TileReachMath\.GetCenterRangePixels' -or
        $manager -notmatch 'Player\.tileRangeX' -or
        $manager -notmatch 'Player\.tileRangeY' -or
        $manager -notmatch 'interactionTileBoost: toolTileBoost' -or
        $needs -notmatch 'ShouldInterruptWorkOrder' -or
        $needs -notmatch 'activeOrderThreat' -or
        $steering -notmatch 'MinimumRunUpLaunchSpeed = 2.0f' -or
        $steering -notmatch 'MaxRoutePlanFailures = 3' -or
        $steering -notmatch 'MaxStuckRouteReplans = 4' -or
        $steering -notmatch 'horizontalVelocity \* launchDirection >= minimumLaunchSpeed' -or
        $steering -notmatch 'deltaToLaunch \* launchDirection < -RunUpOvershootTolerance') {
        throw 'Run-up movement must reach the planned take-off marker at launch speed and correct overshoots.'
    }
    if ($steering -notmatch 'if \(!jumpHeld && !releasedJumpThisTick && wasJumpArmed &&\s*\(grounded \|\| jumpEligible\) && now >= nextJump && jumpRequested\)' -or
        $steering -notmatch 'if \(!jumpHeld && !jumpArmed\)\s*jumpArmed = true' -or
        $steering -notmatch 'RunUpOvershootTolerance = 18f' -or
        $steering -notmatch 'MinimumRunUpLaunchSpeed = 2.0f' -or
        $steering -notmatch 'reachedApex = jumpAirborne && verticalVelocity >= -0.15f' -or
        $manager -notmatch 'moveKind == SurfaceMoveKind\.Jump &&\s*SurfaceNavigator\.IsPlayerOnRope\(player, clientX, clientY\)' -or
        $surfaceNavigator -notmatch 'SurfaceNodeSampleStep = 4' -or
        $surfaceNavigator -notmatch 'node.EdgeSupport \|\| slopeSupport' -or
        $surfaceNavigator -notmatch 'horizontal < 48f && rise < 64f' -or
        $surfaceNavigator -notmatch 'MinimumSupportedRunUpSpeed = 1.0f' -or
        $surfaceNavigator -notmatch 'LandingEdgeOverlapPixels = 1f' -or
        $surfaceNavigator -notmatch 'TryBuildEdgeLandingNode' -or
        $surfaceNavigator -notmatch 'Node jumpLanding = TryBuildEdgeLandingNode' -or
        $mobilityRunner -notmatch 'tileY <= 13' -or
        $surfaceNavigator -notmatch 'for \(int tileX = map\.MinX; tileX <= map\.MaxX; tileX\+\+\)' -or
        $mobilityRunner -notmatch 'SurfaceMoveKind\.Jump => GenuineClientSteering\.JumpHorizontalStopDistance' -or
        $manager -notmatch 'verticalDelta, clientVelocityY' -or
        $steering -notmatch 'verticalVelocity > 0\.15f' -or
        $steering -match 'timeToContact|distanceBeforeContact' -or
        $surfaceNavigator -notmatch 'left \+ 0.5f' -or
        $surfaceNavigator -notmatch 'right - 0.5f' -or
        $surfaceNavigator -notmatch 'GetSolidEdgeLandingSweepAllowance' -or
        $surfaceNavigator -notmatch 'solidSupport: !to\.Platform && !to\.Slope' -or
        $surfaceNavigator -notmatch 'CanReachJumpLanding' -or
        $surfaceNavigator -notmatch 'SurfaceMoveKind.RunUp, plannedLaunchSpeed' -or
        $surfaceNavigator -notmatch 'internal static bool IsPlayerOnRope\(' -or
        $manager -match 'HasObstacleAhead|CompactRoute|JumpPulseUntilUtc|ClimbTargetY|ClimbStartY' -or
        $steering -match 'CompactRoute|obstacleAhead|ShortJumpPulse|reachedTargetHeight') {
        throw 'Jump execution must follow an explicit surface-graph edge, require grounded support or verified rope contact, and hold the validated vanilla arc until the observed apex.'
    }
    if ($steering -notmatch 'JumpMotionSample' -or
        $steering -notmatch 'GroundedBefore && !sample.GroundedAfter && sample.JumpPressed' -or
        $steering -notmatch 'jumpPressedAgainAfterRelease' -or
        -not $steering.Contains('landingIndex + 2') -or
        $steering -notmatch 'firstRelease={firstReleaseTick}' -or
        $mobilityRunner -notmatch 'jumpMotion.FirstReleaseTick' -or
        $mobilityRunner -notmatch 'scenario.MinimumJumpRisePixels' -or
        $mobilityRunner -notmatch 'scenario.StableLandingTicks' -or
        $mobilityRunner -notmatch 'jumpMotion.FirstApexTick' -or
        $mobilityRunner -notmatch 'jumpMotion.FirstLandingTick') {
        throw 'Stage 1B must validate measured jump height, apex key release, landing and stable ground contact from genuine engine frames.'
    }
    if ($steering -notmatch 'DetectRecoveryCause' -or
        $steering -notmatch 'FailedJumpTakeoffTimeout' -or
        $steering -notmatch 'StuckWaypointTimeout' -or
        $steering -notmatch 'IsUnexpectedJumpLanding' -or
        $steering -notmatch 'ShouldEscalateRecovery' -or
        $manager -notmatch 'GenuineClientSteering\.DetectRecoveryCause' -or
        $manager -notmatch 'TryRecoverFromRouteFailure' -or
        $manager -notmatch 'CalculateRouteSignature' -or
        $manager -notmatch 'FailedRouteSignatures' -or
        $manager -notmatch 'entry\.RouteReplans = 0;' -or
        $mobilityRunner -notmatch 'GenuineClientSteering\.DetectRecoveryCause' -or
        $mobilityRunner -notmatch 'session\.FailedRouteSignatures' -or
        $mobilityRunner -notmatch 'session\.TotalRecoveryReplans' -or
        $mobilityRunner -notmatch 'session\.RecoveryRouteHadJump' -or
        $mobilityRunner -notmatch 'scenario\.RequireJumpInRecoveryRoute' -or
        $mobilityRunner -notmatch 'RecoveryCauses' -or
        $steeringTests -notmatch 'TestRecoveryCauseDetection' -or
        $steeringTests -notmatch 'TestUnexpectedJumpLandingDetection' -or
        $steeringTests -notmatch 'TestRecoveryEscalation') {
        throw 'Stage 2 must detect unexpected support loss, failed takeoff, wrong landing and stalls; replan from observed pose and stop repeated routes within a bounded budget.'
    }
    if ($steering -notmatch 'ShouldWalkOffSupportForLowerWalkWaypoint' -or
        $manager -notmatch 'walkingDownStep' -or
        $mobilityRunner -notmatch 'walkingDownStep') {
        throw 'A grounded Walk waypoint below the current support must clear the ledge before normal horizontal braking.'
    }
    $learning = Get-Content 'plugin/TerrariaBot/NavigationLearning.cs' -Raw
    if ($learning -notmatch 'GetLandingCostAdjustment' -or
        $learning -notmatch 'LastFailureUtc' -or
        $learning -notmatch 'LastVisitedUtc' -or
        $learning -notmatch 'SaveAll' -or
        $learning -notmatch 'File.Move\(temporary, path, overwrite: true\)' -or
        $manager -notmatch 'NavigationLearning\.GetSnapshot' -or
        $manager -notmatch 'NavigationLearning\.RecordLandingOutcome' -or
        $surfaceNavigator -notmatch 'landingAdjustment' -or
        $needs -notmatch 'GetFrontierCandidates' -or
        $needs -match 'Main\.rand\.Next\(2\)') {
        throw 'Navigation memory must persist per bot/world, bias but never override physical route checks, and replace random exploration with learned frontier candidates.'
    }

    if ($navigationLearning -notmatch 'GetSafeSpots' -or
        $navigationLearning -notmatch 'IsSafeSurface' -or
        $navigationLearning -notmatch 'LastFailureReason' -or
        $navigationLearning -notmatch 'NavigationFailureEvidence' -or
        $surfaceNavigator -notmatch 'TryFindSafeRecoveryRoute' -or
        $clientManager -notmatch 'NavigationLearning\.GetSafeSpots' -or
        $clientManager -notmatch 'precomputedResult' -or
        $clientManager -notmatch 'failureReason: cause\.ToString\(\)' -or
        $mobilityRunner -notmatch 'SeedSafeSpotFallback' -or
        $steeringTests -notmatch 'GetSafeSpots' -or
        $steeringTests -notmatch 'TryGetTransitionFailureEvidence') {
        throw 'Stage 5 must retain multiple verified safe surfaces, choose a reachable fallback, and persist failure reasons with observed poses.'
    }

    if ($navigationLearning -notmatch 'NavigationTripMemory' -or
        $navigationLearning -notmatch 'BeginOrResumeTrip' -or
        $navigationLearning -notmatch 'CompletedSegments' -or
        $navigationLearning -notmatch 'BestDistancePixels' -or
        $navigationLearning -notmatch 'RecordTripObservation' -or
        $clientManager -notmatch 'NavigationLearning\.BeginOrResumeTrip' -or
        $clientManager -notmatch 'NavigationLearning\.RecordTripObservation' -or
        $clientManager -notmatch 'NavigationLearning\.CompleteTrip' -or
        $mobilityRunner -notmatch 'BeginOrResumeTrip' -or
        $mobilityRunner -notmatch 'completedSegment: true' -or
        $steeringTests -notmatch 'long-trip memory must preserve confirmed waypoints' -or
        $steeringTests -notmatch 'long-trip checkpoints and best progress must survive an atomic store reload') {
        throw 'Stage 6 must persist resumable long-trip goals, monotonic progress, confirmed waypoints and intermediate segment checkpoints.'
    }

    if ($navigationMap -notmatch 'IntersectsUnknown' -or
        $navigationMap -notmatch 'out-of-snapshot tile cell' -or
        $surfaceNavigator -notmatch 'WorldGen\.InWorld' -or
        $surfaceNavigator -notmatch 'start outside navigation bounds' -or
        $mobilityRunner -notmatch 'RequireNoLavaContact' -or
        $mobilityRunner -notmatch 'LavaWet' -or
        $mobilityRunner -notmatch 'outsideWorldRoute' -or
        $mobilityRunner -notmatch 'BuildSeededMixedTerrain' -or
        $mobilityRunner -notmatch 'TryReadPlayerBooleanField') {
        throw 'Stage 7 must exercise seeded mixed terrain, record lava contact on genuine engine frames, and reject unknown/world-exterior navigation.'
    }

    if ($navigationMap -notmatch 'internal readonly bool Known' -or
        $navigationMap -notmatch 'if \(!tile\.Known\)\s*return true' -or
        $navigationMap -notmatch 'IntersectsUnknown' -or
        $navigationMap -notmatch 'Unknown cells must never be interpreted as support') {
        throw 'Missing tile data must block navigation and must never be accepted as walkable air or a landing support.'
    }
    if ($learning -notmatch 'GetSafeSpots' -or
        $learning -notmatch 'IsSafeSurface' -or
        $learning -notmatch 'LastSafeSpot' -or
        $manager -notmatch 'TryStartSafeRecovery' -or
        $manager -notmatch 'RecoveryGoalActive' -or
        $manager -notmatch 'NavigationLearning\.GetSafeSpots' -or
        $surfaceNavigator -notmatch 'TryFindSafeRecoveryRoute' -or
        $manager -notmatch 'bool hasRecoveryFailureEvidence =\s*entry\.RouteReplans > 0' -or
        $manager -notmatch 'entry\.RecoveryEventCount > 0' -or
        $manager -notmatch 'entry\.LastRecoveryCause != GenuineRecoveryCause\.None' -or
        $manager -notmatch 'if \(!entry\.RouteTerminalFailure &&\s*hasRecoveryFailureEvidence &&\s*!entry\.RecoveryGoalActive &&\s*TryStartSafeRecovery' -or
        $manager -notmatch 'recovered to last safe surface') {
        throw 'Bounded recovery must try multiple remembered safe landings and revalidate each through the production surface planner.'
    }
    if ($navigationMap -notmatch 'position\.X < MinX \* 16f' -or
        $navigationMap -notmatch 'right > \(MaxX \+ 1\) \* 16f' -or
        $surfaceNavigator -notmatch 'map\.IntersectsUnknown\(position, player\.width, player\.height\)') {
        throw 'Player-sized collision probes must reject unknown terrain both inside and beyond the captured tile window.'
    }
    if ($surfaceNavigator -notmatch 'HasWorldChanged' -or
        $surfaceNavigator -notmatch 'WorldFingerprint' -or
        $manager -notmatch 'RouteLastFingerprintCheckUtcTicks' -or
        $manager -notmatch 'navigation terrain changed; replanning' -or
        $navigationMap -notmatch 'MixFingerprint') {
        throw 'A route must detect navigation-relevant world changes in its captured segment and replan from current client telemetry.'
    }
    if ($surfaceNavigator -notmatch 'IntermediateSegmentHorizontalDetourPixels = 32f \* 16f' -or
        $surfaceNavigator -notmatch 'IntermediateSegmentVerticalDetourPixels = 12f \* 16f' -or
        $surfaceNavigator -notmatch 'terminalRangeX = Math\.Max' -or
        $surfaceNavigator -notmatch 'terminalRangeY = Math\.Max') {
        throw 'Long-trip segments must accept reachable nearby detour stances and replan toward the original goal.'
    }
    if ($learning -notmatch 'Math\.Abs\(radius - 28d\) \* 0\.5d' -or
        $learning -notmatch 'exploredRadiusTiles = 18d' -or
        $learning -notmatch 'LastDirectionUtc' -or
        $learning -notmatch 'ConsecutiveDirectionVisits' -or
        $learning -notmatch 'LastObservedUtc' -or
        $needs -notmatch 'GetFrontierCandidates' -or
        $manager -notmatch 'RecordFrontierVisited' -or
        $manager -notmatch 'LastFrontierOutcomeOrderSeq != order\.Seq') {
        throw 'Exploration must record observed footprints, avoid recently explored sectors, diversify direction, and keep every candidate subject to the genuine surface planner.'
    }
    if ($steering -notmatch 'IsPositionDiscontinuity' -or
        $manager -notmatch 'HasClientPose' -or
        $manager -notmatch 'poseDiscontinuity' -or
        $manager -notmatch 'discarded stale route and will plan from new telemetry') {
        throw 'Teleport/respawn/discontinuous client telemetry must invalidate the old route and plan from the new genuine pose.'
    }
    if ($manager -match 'PathFinder\.' -or $needs -match 'PathFinder\.') {
        throw 'The legacy tile-center A* planner must not remain in any live navigation or goal-selection path.'
    }
    if ($needs -match 'Main\.rand\.Next\(12\)\s*-\s*6') {
        throw 'Autonomous exploration must not choose an arbitrary airborne Y coordinate.'
    }

    if (-not $needs.Contains('if (plr.dead) return;') -or
        -not $needs.Contains('activeOrderThreat = activeWorkOrder ? FindNearestEnemy(plr, name) : null;') -or
        -not $needs.Contains('ShouldInterruptWorkOrder') -or
        -not $needs.Contains('rest/work interrupted by hostile npc=')) {
        throw 'Hybrid work orders must yield to nearby hostile NPCs and emergency healing, and dead players must wait for the genuine respawn flow.'
    }

    $hybrid = Get-Content 'plugin/TerrariaBot/HybridBodies.cs' -Raw
    if ($hybrid -notmatch 'Main\.ServerSideCharacter' -or $hybrid -notmatch 'serverInventory=') {
        throw 'Body binding must log authoritative inventory slots and TShock SSC state.'
    }

    if ($surfaceNavigator -notmatch 'launchHorizontalSpeed = GenuineClientSteering\.CalculateRunSpeedAfterDistance' -or
        $manager -notmatch 'GenuineClientSteering\.IsTakeoffReady' -or
        $manager -notmatch 'SurfaceMoveKind\.Takeoff' -or
        $steering -notmatch 'internal static float CalculateRunSpeedAfterDistance' -or
        $steeringTests -notmatch 'TestRunUpSpeedSaturation' -or
        $steeringTests -notmatch 'TestTakeoffWaypoint') {
        throw 'Jump planning must credit only acceleration measured over a supported runway and must reach an explicit grounded takeoff waypoint before requesting Jump.'
    }

    if ($manager -notmatch 'clientVelocityY < -0\.15f' -or
        $mobilityRunner -notmatch 'player\.velocity\.Y < -0\.15f' -or
        $steeringTests -notmatch 'missedJumpTakeoff') {
        throw 'A Jump waypoint may classify support loss as expected only after real upward take-off is observed.'
    }

    if ($surfaceNavigator -notmatch 'CalculateBaseJumpHorizontalDistance\(launchHorizontalSpeed, time\)' -or
        $surfaceNavigator -notmatch 'TryFindSupportedRunUpStart' -or
        $surfaceNavigator -notmatch 'SurfaceMoveKind\.RunUpStart' -or
        $manager -notmatch 'GenuineClientSteering\.IsRunUpStartReady' -or
        $mobilityRunner -notmatch 'GenuineClientSteering\.IsRunUpStartReady' -or
        $mobilityRunner -notmatch 'SurfaceMoveKind\.RunUpStart' -or
        $steeringTests -notmatch 'TestRunUpStartWaypoint') {
        throw 'Jump arc collision sampling must use the same predicted launch speed as the reach envelope, and run-up must be staged on supported ground behind take-off.'
    }

    Write-Host 'Genuine-client architecture check passed: genuine-client movement uses a collision-checked surface graph with walk, run-up, jump, fall, platform drop-through and rope primitives.'
}
finally {
    Pop-Location
}

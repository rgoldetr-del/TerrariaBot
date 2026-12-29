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
    if ($panel -match 'BotClientDll|BotClient process started|BotClient according') {
        throw 'Control panel still depends on the removed BotClient runtime.'
    }
    if (-not $panel.Contains('genuine-client') -or -not $panel.Contains('started real Terraria process')) {
        throw 'Control panel does not recognize genuine Terraria client startup.'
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

    Write-Host 'Genuine-client architecture check passed: no legacy simulated movement runtime remains.'
}
finally {
    Pop-Location
}

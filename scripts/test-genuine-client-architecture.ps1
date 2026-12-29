$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Push-Location $root
try {
    $forbidden = @(
        'client/BotClient',
        'plugin/TerrariaBot/TrClient.cs',
        'plugin/TerrariaBot/GoalDriver.cs',
        'plugin/TerrariaBot/PathExecutor.cs',
        'plugin/TerrariaBot/TileDigger.cs',
        'plugin/TerrariaBot/Builder.cs'
    )
    foreach ($path in $forbidden) {
        if (Test-Path -LiteralPath $path) {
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

    Write-Host 'Genuine-client architecture check passed: no legacy simulated movement runtime remains.'
}
finally {
    Pop-Location
}

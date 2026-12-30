param(
    [string]$ReportDirectory = (Join-Path (Split-Path -Parent $PSScriptRoot) 'local\tests\engine-api')
)

$ErrorActionPreference = 'Stop'

$reports = @(
    (Join-Path $ReportDirectory 'Terraria-1.4.6.2.json'),
    (Join-Path $ReportDirectory 'OTAPI-1.4.6.2.json')
)

$callPattern = 'Player::.*(Update|Movement|Physics|Collision|Jump|Fall|Controls)|Collision::.*Collision|Main::.*(Update|DoUpdate|NPC|Projectile)|NPC::(Update|AI)|Projectile::(Update|AI)'

foreach ($path in $reports) {
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
        Write-Warning "Report not found: $path"
        continue
    }

    $report = Get-Content -LiteralPath $path -Raw | ConvertFrom-Json
    Write-Output ""
    Write-Output "========== $($report.AssemblyName) =========="
    Write-Output ""
    Write-Output "--- Reverse call sites for player/world tick methods ---"

    $report.RelevantCallSites |
        Where-Object {
            $_.TargetMethod -match 'Terraria.Player::Update|Terraria.Main::(DoUpdateInWorld|ShouldUpdateEntities|UpdatePlayers)'
        } |
        ForEach-Object {
            Write-Output ("TARGET {0}" -f $_.TargetMethod)
            Write-Output ("  FROM {0}::{1}" -f $_.CallerType, $_.CallerMethod)
        }

    foreach ($typeName in @('Terraria.Main', 'Terraria.Player')) {
        $type = $report.Types | Where-Object { $_.FullName -eq $typeName } | Select-Object -First 1
        if (-not $type) { continue }

        Write-Output ""
        Write-Output "--- ${typeName}: update entry points ---"

        $methods = $type.CandidateMethods | Where-Object {
            if ($typeName -eq 'Terraria.Main') {
                $_.Name -match '^(Update|DoUpdate|DoUpdateInWorld|UpdatePlayers|UpdateEntities|UpdateNPCs|UpdateProjectiles|UpdateTime|Update_NPC.*)

        foreach ($method in $methods) {
            Write-Output ("METHOD {0}({1})" -f $method.Name, ($method.Parameters -join ', '))

            $calls = @($method.Calls | Where-Object { $_ -match $callPattern } | Select-Object -First 120)
            foreach ($call in $calls) {
                Write-Output ("  CALL {0}" -f $call)
            }
        }

        if ($typeName -eq 'Terraria.Player') {
            Write-Output ""
            Write-Output "--- Terraria.Player: movement-related method names ---"
            $movementMethods = @($type.CandidateMethods |
                Where-Object { $_.Name -match 'movement|physics|tilecollision|collision|jump|fall|controls' })

            foreach ($movementMethod in $movementMethods) {
                Write-Output ("METHOD {0}({1})" -f $movementMethod.Name, ($movementMethod.Parameters -join ', '))
                $calls = @($movementMethod.Calls | Where-Object { $_ -match $callPattern } | Select-Object -First 45)
                foreach ($call in $calls) {
                    Write-Output ("  CALL {0}" -f $call)
                }
            }
        }
    }
}

Write-Output ""
Write-Output 'Interpretation note: this is a direct-call metadata trace, not proof that the methods execute at runtime.'

            }
            else {
                $_.Name -match '^(Update|Update_NPCCollision)

        foreach ($method in $methods) {
            Write-Output ("METHOD {0}({1})" -f $method.Name, ($method.Parameters -join ', '))

            $calls = @($method.Calls | Where-Object { $_ -match $callPattern } | Select-Object -First 80)
            foreach ($call in $calls) {
                Write-Output ("  CALL {0}" -f $call)
            }
        }

        if ($typeName -eq 'Terraria.Player') {
            Write-Output ""
            Write-Output "--- Terraria.Player: movement-related method names ---"
            $type.CandidateMethods |
                Where-Object { $_.Name -match 'movement|physics|tilecollision|collision|jump|fall|controls' } |
                ForEach-Object {
                    Write-Output ("  {0}({1})" -f $_.Name, ($_.Parameters -join ', '))
                }
        }
    }
}

Write-Output ""
Write-Output 'Interpretation note: this is a direct-call metadata trace, not proof that the methods execute at runtime.'

            }
        }

        foreach ($method in $methods) {
            Write-Output ("METHOD {0}({1})" -f $method.Name, ($method.Parameters -join ', '))

            $calls = @($method.Calls | Where-Object { $_ -match $callPattern } | Select-Object -First 80)
            foreach ($call in $calls) {
                Write-Output ("  CALL {0}" -f $call)
            }
        }

        if ($typeName -eq 'Terraria.Player') {
            Write-Output ""
            Write-Output "--- Terraria.Player: movement-related method names ---"
            $type.CandidateMethods |
                Where-Object { $_.Name -match 'movement|physics|tilecollision|collision|jump|fall|controls' } |
                ForEach-Object {
                    Write-Output ("  {0}({1})" -f $_.Name, ($_.Parameters -join ', '))
                }
        }
    }
}

Write-Output ""
Write-Output 'Interpretation note: this is a direct-call metadata trace, not proof that the methods execute at runtime.'

param(
    [string]$ReportDirectory = (Join-Path (Split-Path -Parent $PSScriptRoot) 'local\tests\engine-api')
)

$ErrorActionPreference = 'Stop'

$reports = @(
    (Join-Path $ReportDirectory 'Terraria-1.4.6.2.json'),
    (Join-Path $ReportDirectory 'OTAPI-1.4.6.2.json')
)

$callPattern = 'Player::.*(Update|Movement|Physics|Collision|Jump|Fall|Controls)|Collision::.*Collision|Main::.*(Update|DoUpdate|NPC|Projectile|World_Players|mfwh_)|NPC::(Update|AI)|Projectile::(Update|AI)|MessageBuffer::.*(GetData|Read)|NetMessage::.*SendData|RemoteClient::.*'

foreach ($reportPath in $reports) {
    if (-not (Test-Path -LiteralPath $reportPath -PathType Leaf)) {
        Write-Warning "Report not found: $reportPath"
        continue
    }

    $report = Get-Content -LiteralPath $reportPath -Raw | ConvertFrom-Json

    Write-Output ''
    Write-Output ("========== {0} ==========" -f $report.AssemblyName)
    Write-Output ''
    Write-Output '--- Reverse call sites for player/world tick methods ---'

    if ($null -ne $report.RelevantCallSites) {
        foreach ($site in $report.RelevantCallSites) {
            if ($site.TargetMethod -match 'Terraria.Player::Update|Terraria.Main::(DoUpdateInWorld|ShouldUpdateEntities|UpdatePlayers)') {
                Write-Output ("TARGET {0}" -f $site.TargetMethod)
                Write-Output ("  FROM {0}::{1}" -f $site.CallerType, $site.CallerMethod)
            }
        }
    }
    else {
        Write-Warning 'This report predates reverse call-site indexing. Rerun run-engine-api-probe.ps1.'
    }

    Write-Output ''
    Write-Output '--- Reverse call sites for incoming packet decoding ---'
    foreach ($site in @($report.RelevantCallSites | Where-Object {
        $_.TargetMethod -match 'Terraria.MessageBuffer::GetData'
    })) {
        Write-Output ("TARGET {0}" -f $site.TargetMethod)
        Write-Output ("  FROM {0}::{1}" -f $site.CallerType, $site.CallerMethod)
    }

    $bodies = @($report.ImportantMethodBodies)

    Write-Output ''
    Write-Output '--- Main player-update loop IL ---'

    $playerLoopBodies = @(
        $bodies |
            Where-Object { $_.Method -match 'Terraria.Main::(UpdateWorld_Players|mfwh_UpdateWorld_Players)\(' }
    )

    foreach ($body in $playerLoopBodies) {
        Write-Output ("IL {0} (code size: {1})" -f $body.Method, $body.CodeSize)
        foreach ($instruction in $body.Instructions) {
            Write-Output ("  {0}" -f $instruction)
        }
    }

    Write-Output ''
    Write-Output '--- Main world-tick dispatch IL ---'

    $worldTickBodies = @(
        $bodies |
            Where-Object { $_.Method -match 'Terraria.Main::(DoUpdateInWorld_Inner|mfwh_DoUpdateInWorld)\(' }
    )

    foreach ($body in $worldTickBodies) {
        Write-Output ("IL {0} (code size: {1})" -f $body.Method, $body.CodeSize)
        foreach ($instruction in $body.Instructions) {
            if ($instruction -match 'UpdateWorld_Players|Update_NPC|UpdateNPC|UpdateProject|mfwh_|InvokeDoUpdate|ldftn|brtrue|brfalse|beq|bne|switch') {
                Write-Output ("  {0}" -f $instruction)
            }
        }
    }

    Write-Output ''
    Write-Output '--- Player.Update movement gates (nearby IL instructions) ---'

    $playerUpdateBodies = @(
        $bodies |
            Where-Object { $_.Method -match 'Terraria.Player::Update\(' }
    )

    foreach ($body in $playerUpdateBodies) {
        Write-Output ("IL {0} (code size: {1})" -f $body.Method, $body.CodeSize)
        $instructions = @($body.Instructions)

        for ($index = 0; $index -lt $instructions.Length; $index++) {
            if ($instructions[$index] -match 'HorizontalMovement|JumpMovement|DryCollision|WetCollision|GrappleMovement|WingMovement|Update_NPCCollision|UpdateTouchingTiles|SlopingCollision') {
                $start = [Math]::Max(0, $index - 3)
                $end = [Math]::Min($instructions.Length - 1, $index + 3)

                for ($near = $start; $near -le $end; $near++) {
                    Write-Output ("  {0}" -f $instructions[$near])
                }

                Write-Output '  ...'
            }
        }
    }


    Write-Output ''
    Write-Output '--- Player.Update input-control field IL ---'
    foreach ($body in $playerUpdateBodies) {
        Write-Output ("IL {0}" -f $body.Method)
        $instructions = @($body.Instructions)
        $printedUntil = -1
        $windowCount = 0
        for ($index = 0; $index -lt $instructions.Length; $index++) {
            if ($instructions[$index] -match 'Player::(controlLeft|controlRight|controlUp|controlDown|controlJump|controlUseItem|controlUseTile|position|velocity|selectedItem|active)') {
                $start = [Math]::Max(0, $index - 7)
                $end = [Math]::Min($instructions.Length - 1, $index + 7)
                if ($start -le $printedUntil) { continue }
                for ($near = $start; $near -le $end; $near++) {
                    Write-Output ("  {0}" -f $instructions[$near])
                }
                $printedUntil = $end
                $windowCount++
                if ($windowCount -ge 45) {
                    Write-Output '  ... control-field window limit reached ...'
                    break
                }
                Write-Output '  ...'
            }
        }
    }

    Write-Output ''
    Write-Output '--- Terraria.ID.MessageID: relevant packet constants ---'
    $messageIdType = $report.Types |
        Where-Object { $_.FullName -eq 'Terraria.ID.MessageID' } |
        Select-Object -First 1
    if ($null -ne $messageIdType) {
        foreach ($field in @($messageIdType.InterestingFields | Where-Object {
            $_.Name -match 'Player|Control|Sync|Active|Life|Mana|Update'
        })) {
            Write-Output ("MESSAGE {0} = {1}" -f $field.Name, $field.ConstantValue)
        }
    }

    Write-Output ''
    Write-Output '--- MessageBuffer.GetData: player-control / transform writes ---'
    $packetBodies = @(
        $bodies | Where-Object { $_.Method -match 'Terraria.MessageBuffer::GetData\(' }
    )
    foreach ($body in $packetBodies) {
        Write-Output ("IL {0} (code size: {1})" -f $body.Method, $body.CodeSize)
        $instructions = @($body.Instructions)

        # GetData dispatches packets through a switch table. Its ordered targets
        # correspond to zero-based message IDs; show them so writes can be assigned
        # to the exact MessageID constant instead of guessing from nearby code.
        $switchIndex = -1
        $switchTargets = @()
        for ($index = 0; $index -lt $instructions.Length; $index++) {
            if ($instructions[$index] -match '\bswitch\s*\(') {
                $switchIndex = $index
                $switchTail = ($instructions[$index] -split '\bswitch\s*\(', 2)[1]
                $switchTargets = @([regex]::Matches($switchTail, 'IL_([0-9a-fA-F]+)') |
                    ForEach-Object { [Convert]::ToInt32($_.Groups[1].Value, 16) })
                if ($switchTargets.Count -gt 20) { break }
            }
        }

        if ($switchTargets.Count -gt 0) {
            Write-Output ("PACKET DISPATCH SWITCH: {0} targets" -f $switchTargets.Count)
            $switchStart = [Math]::Max(0, $switchIndex - 7)
            for ($near = $switchStart; $near -le $switchIndex; $near++) {
                Write-Output ("  {0}" -f $instructions[$near])
            }
            for ($case = 0; $case -lt $switchTargets.Count; $case++) {
                if ($case -le 32 -or $case -ge 240) {
                    Write-Output ("  MESSAGE_ID {0} -> IL_{1:x4}" -f $case, $switchTargets[$case])
                }
            }
        }
        else {
            Write-Warning 'No large packet switch table was found in MessageBuffer.GetData.'
        }

        $printedUntil = -1
        $windowCount = 0
        for ($index = 0; $index -lt $instructions.Length; $index++) {
            if ($instructions[$index] -match 'Player::(controlLeft|controlRight|controlUp|controlDown|controlJump|controlUseItem|controlUseTile|selectedItem)|Entity::(position|velocity)') {
                $line = $instructions[$index]
                $offsetMatch = [regex]::Match($line, 'IL_([0-9a-fA-F]+)')
                $caseLabel = 'unknown'
                if ($offsetMatch.Success -and $switchTargets.Count -gt 0) {
                    $offset = [Convert]::ToInt32($offsetMatch.Groups[1].Value, 16)
                    $bestOffset = -1
                    for ($case = 0; $case -lt $switchTargets.Count; $case++) {
                        if ($switchTargets[$case] -le $offset -and $switchTargets[$case] -gt $bestOffset) {
                            $bestOffset = $switchTargets[$case]
                            $caseLabel = [string]$case
                        }
                    }
                }

                $start = [Math]::Max(0, $index - 10)
                $end = [Math]::Min($instructions.Length - 1, $index + 10)
                if ($start -le $printedUntil) { continue }
                Write-Output ("  [nearest switch target / candidate message ID {0}]" -f $caseLabel)
                for ($near = $start; $near -le $end; $near++) {
                    Write-Output ("  {0}" -f $instructions[$near])
                }
                $printedUntil = $end
                $windowCount++
                if ($windowCount -ge 36) {
                    Write-Output '  ... transform/control field window limit reached ...'
                    break
                }
                Write-Output '  ...'
            }
        }

        Write-Output ''
        Write-Output '--- Packet switch entry points for PlayerControls message ---'
        $playerControlsField = $null
        if ($null -ne $messageIdType) {
            $playerControlsField = $messageIdType.InterestingFields |
                Where-Object { $_.Name -match '^PlayerControls?
            if ($candidateCase -lt $switchTargets.Count) {
                $targetOffset = $switchTargets[$candidateCase]
                $targetIndex = -1
                for ($index = 0; $index -lt $instructions.Length; $index++) {
                    if ($instructions[$index] -match ("^IL_{0:x4}:" -f $targetOffset)) {
                        $targetIndex = $index
                        break
                    }
                }
                if ($targetIndex -ge 0) {
                    Write-Output ("MESSAGE_ID {0} entry:" -f $candidateCase)
                    $end = [Math]::Min($instructions.Length - 1, $targetIndex + 90)
                    for ($near = $targetIndex; $near -le $end; $near++) {
                        Write-Output ("  {0}" -f $instructions[$near])
                    }
                    Write-Output '  ...'
                }
            }
        }
    }

    Write-Output ''
    Write-Output '--- MessageBuffer / RemoteClient / NetMessage packet methods ---'
    foreach ($typeName in @('Terraria.MessageBuffer', 'Terraria.RemoteClient', 'Terraria.NetMessage')) {
        $networkType = $report.Types |
            Where-Object { $_.FullName -eq $typeName } |
            Select-Object -First 1
        if ($null -eq $networkType) { continue }
        Write-Output ("TYPE {0}" -f $typeName)
        foreach ($method in @($networkType.CandidateMethods | Where-Object {
            $_.Name -match 'GetData|SendData|PlayerControls|Read|Write|Sync|Update'
        })) {
            Write-Output ("METHOD {0}({1})" -f $method.Name, ($method.Parameters -join ', '))
            foreach ($call in @($method.Calls | Where-Object {
                $_ -match 'Player::|Main::|MessageID|RemoteClient|MessageBuffer|NetMessage'
            } | Select-Object -First 80)) {
                Write-Output ("  CALL {0}" -f $call)
            }
            foreach ($field in @($method.FieldReferences | Where-Object {
                $_ -match 'control|position|velocity|selectedItem|netMode|player|whoAmI|active'
            } | Select-Object -First 80)) {
                Write-Output ("  FIELD {0}" -f $field)
            }
        }
    }

    $typeNames = @('Terraria.Main', 'Terraria.Player')

    foreach ($typeName in $typeNames) {
        $type = $report.Types |
            Where-Object { $_.FullName -eq $typeName } |
            Select-Object -First 1

        if ($null -eq $type) {
            continue
        }

        Write-Output ''
        Write-Output ("--- {0}: update entry points ---" -f $typeName)

        if ($typeName -eq 'Terraria.Main') {
            $methods = @(
                $type.CandidateMethods |
                    Where-Object {
                        $_.Name -match '^(Update|DoUpdate|DoUpdateInWorld|UpdatePlayers|UpdateEntities|UpdateNPCs|UpdateProjectiles|UpdateTime|Update_NPC.*)$'
                    }
            )
        }
        else {
            $methods = @(
                $type.CandidateMethods |
                    Where-Object { $_.Name -match '^(Update|Update_NPCCollision)$' }
            )
        }

        foreach ($method in $methods) {
            Write-Output ("METHOD {0}({1})" -f $method.Name, ($method.Parameters -join ', '))

            $calls = @(
                $method.Calls |
                    Where-Object { $_ -match $callPattern } |
                    Select-Object -First 120
            )

            foreach ($call in $calls) {
                Write-Output ("  CALL {0}" -f $call)
            }
        }

        if ($typeName -eq 'Terraria.Player') {
            Write-Output ''
            Write-Output '--- Terraria.Player: movement and collision methods ---'

            $movementMethods = @(
                $type.CandidateMethods |
                    Where-Object {
                        $_.Name -match 'movement|physics|tilecollision|collision|jump|fall|controls'
                    }
            )

            foreach ($movementMethod in $movementMethods) {
                Write-Output ("METHOD {0}({1})" -f $movementMethod.Name, ($movementMethod.Parameters -join ', '))

                $calls = @(
                    $movementMethod.Calls |
                        Where-Object { $_ -match $callPattern } |
                        Select-Object -First 45
                )

                foreach ($call in $calls) {
                    Write-Output ("  CALL {0}" -f $call)
                }
            }
        }
    }
}

Write-Output ''
Write-Output 'Interpretation note: this is a direct-call metadata trace, not proof that the methods execute at runtime.'
 } |
                Select-Object -First 1
        }
        if ($null -ne $playerControlsField -and $null -ne $playerControlsField.ConstantValue) {
            $playerControlsMessageId = [int]$playerControlsField.ConstantValue
            Write-Output ("PLAYER_CONTROLS_MESSAGE_ID = {0}" -f $playerControlsMessageId)
            $candidateCases = @($playerControlsMessageId, $playerControlsMessageId + 1)
        }
        else {
            Write-Warning 'MessageID.PlayerControls constant was not found; packet switch entry cannot be selected by name.'
            $candidateCases = @()
        }
        foreach ($candidateCase in $candidateCases) {
            if ($candidateCase -lt $switchTargets.Count) {
                $targetOffset = $switchTargets[$candidateCase]
                $targetIndex = -1
                for ($index = 0; $index -lt $instructions.Length; $index++) {
                    if ($instructions[$index] -match ("^IL_{0:x4}:" -f $targetOffset)) {
                        $targetIndex = $index
                        break
                    }
                }
                if ($targetIndex -ge 0) {
                    Write-Output ("MESSAGE_ID {0} entry:" -f $candidateCase)
                    $end = [Math]::Min($instructions.Length - 1, $targetIndex + 90)
                    for ($near = $targetIndex; $near -le $end; $near++) {
                        Write-Output ("  {0}" -f $instructions[$near])
                    }
                    Write-Output '  ...'
                }
            }
        }
    }

    Write-Output ''
    Write-Output '--- MessageBuffer / RemoteClient / NetMessage packet methods ---'
    foreach ($typeName in @('Terraria.MessageBuffer', 'Terraria.RemoteClient', 'Terraria.NetMessage')) {
        $networkType = $report.Types |
            Where-Object { $_.FullName -eq $typeName } |
            Select-Object -First 1
        if ($null -eq $networkType) { continue }
        Write-Output ("TYPE {0}" -f $typeName)
        foreach ($method in @($networkType.CandidateMethods | Where-Object {
            $_.Name -match 'GetData|SendData|PlayerControls|Read|Write|Sync|Update'
        })) {
            Write-Output ("METHOD {0}({1})" -f $method.Name, ($method.Parameters -join ', '))
            foreach ($call in @($method.Calls | Where-Object {
                $_ -match 'Player::|Main::|MessageID|RemoteClient|MessageBuffer|NetMessage'
            } | Select-Object -First 80)) {
                Write-Output ("  CALL {0}" -f $call)
            }
            foreach ($field in @($method.FieldReferences | Where-Object {
                $_ -match 'control|position|velocity|selectedItem|netMode|player|whoAmI|active'
            } | Select-Object -First 80)) {
                Write-Output ("  FIELD {0}" -f $field)
            }
        }
    }

    $typeNames = @('Terraria.Main', 'Terraria.Player')

    foreach ($typeName in $typeNames) {
        $type = $report.Types |
            Where-Object { $_.FullName -eq $typeName } |
            Select-Object -First 1

        if ($null -eq $type) {
            continue
        }

        Write-Output ''
        Write-Output ("--- {0}: update entry points ---" -f $typeName)

        if ($typeName -eq 'Terraria.Main') {
            $methods = @(
                $type.CandidateMethods |
                    Where-Object {
                        $_.Name -match '^(Update|DoUpdate|DoUpdateInWorld|UpdatePlayers|UpdateEntities|UpdateNPCs|UpdateProjectiles|UpdateTime|Update_NPC.*)$'
                    }
            )
        }
        else {
            $methods = @(
                $type.CandidateMethods |
                    Where-Object { $_.Name -match '^(Update|Update_NPCCollision)$' }
            )
        }

        foreach ($method in $methods) {
            Write-Output ("METHOD {0}({1})" -f $method.Name, ($method.Parameters -join ', '))

            $calls = @(
                $method.Calls |
                    Where-Object { $_ -match $callPattern } |
                    Select-Object -First 120
            )

            foreach ($call in $calls) {
                Write-Output ("  CALL {0}" -f $call)
            }
        }

        if ($typeName -eq 'Terraria.Player') {
            Write-Output ''
            Write-Output '--- Terraria.Player: movement and collision methods ---'

            $movementMethods = @(
                $type.CandidateMethods |
                    Where-Object {
                        $_.Name -match 'movement|physics|tilecollision|collision|jump|fall|controls'
                    }
            )

            foreach ($movementMethod in $movementMethods) {
                Write-Output ("METHOD {0}({1})" -f $movementMethod.Name, ($movementMethod.Parameters -join ', '))

                $calls = @(
                    $movementMethod.Calls |
                        Where-Object { $_ -match $callPattern } |
                        Select-Object -First 45
                )

                foreach ($call in $calls) {
                    Write-Output ("  CALL {0}" -f $call)
                }
            }
        }
    }
}

Write-Output ''
Write-Output 'Interpretation note: this is a direct-call metadata trace, not proof that the methods execute at runtime.'

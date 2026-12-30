param(
    [string]$ReportDirectory = (Join-Path (Split-Path -Parent $PSScriptRoot) 'local\tests\engine-api')
)

$ErrorActionPreference = 'Stop'

$reports = @(
    (Join-Path $ReportDirectory 'Terraria-1.4.6.2.json'),
    (Join-Path $ReportDirectory 'OTAPI-1.4.6.2.json')
)

$callPattern = 'Player::.*(Update|Movement|Physics|Collision|Jump|Fall|Controls)|PlayerInput::.*(Update|Input)|Triggers::.*|Collision::.*Collision|Main::.*(Update|DoUpdate|NPC|Projectile|World_Players|mfwh_)|NPC::(Update|AI)|Projectile::(Update|AI)|MessageBuffer::.*(GetData|Read)|NetMessage::.*(SendData|TrySendData)|MessageID::|RemoteClient::.*'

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

    Write-Output ''
    Write-Output '--- Client input update / outbound network send call sites ---'
    foreach ($site in @($report.RelevantCallSites | Where-Object {
        $_.TargetMethod -match 'Terraria.GameInput.PlayerInput::|Terraria.NetMessage::(SendData|TrySendData)'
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
    Write-Output '--- Exact client input pipeline / hook callback IL ---'

    $inputPipelineBodies = @(
        $bodies | Where-Object {
            $_.Method -match 'Terraria.Main::(DoUpdate_HandleInput|mfwh_DoUpdate_HandleInput)\('
        }
    )
    foreach ($body in $inputPipelineBodies) {
        Write-Output ("IL {0} (code size: {1})" -f $body.Method, $body.CodeSize)
        foreach ($instruction in $body.Instructions) {
            Write-Output ("  {0}" -f $instruction)
        }
    }

    $tickHookBodies = @(
        $bodies | Where-Object {
            $_.DeclaringType -eq 'Terraria.Main' -and
            (($_.Instructions -join "`n") -match 'OnTickForInternalCodeOnly|OnTickForThirdPartySoftwareOnly')
        }
    )
    foreach ($body in $tickHookBodies) {
        Write-Output ("HOOK IL {0}" -f $body.Method)
        $instructions = @($body.Instructions)
        for ($index = 0; $index -lt $instructions.Length; $index++) {
            if ($instructions[$index] -match 'OnTickForInternalCodeOnly|OnTickForThirdPartySoftwareOnly|Invoke|DoUpdate_HandleInput|UpdateInput|DoUpdateInWorld|UpdateWorld_Players') {
                $start = [Math]::Max(0, $index - 5)
                $end = [Math]::Min($instructions.Length - 1, $index + 5)
                for ($near = $start; $near -le $end; $near++) {
                    Write-Output ("  {0}" -f $instructions[$near])
                }
                Write-Output '  ...'
            }
        }
    }

    $triggerResetBodies = @(
        $bodies | Where-Object { $_.Method -match 'Terraria.GameInput.TriggersPack::Reset\(' }
    )
    foreach ($body in $triggerResetBodies) {
        Write-Output ("IL {0} (code size: {1})" -f $body.Method, $body.CodeSize)
        foreach ($instruction in $body.Instructions) {
            Write-Output ("  {0}" -f $instruction)
        }
    }

    Write-Output ''
    Write-Output '--- Static initialization / constructors: client engine dependency hints ---'
    $initializationBodies = @(
        $bodies | Where-Object {
            $_.Method -match 'Terraria\.(Main|Player|NPC|Projectile|Item|GameInput\.PlayerInput|GameInput\.TriggersPack)::(\.cctor|\.ctor)\('
        }
    )
    foreach ($body in $initializationBodies) {
        Write-Output ("INIT {0} (code size: {1})" -f $body.Method, $body.CodeSize)
        foreach ($instruction in $body.Instructions) {
            if ($instruction -match 'call |newobj|ldsfld|stsfld|ldc\.r[48]|ldc\.i4|Texture|Asset|Graphics|Content|Tile|WorldGen|Main::|Player::') {
                Write-Output ("  {0}" -f $instruction)
            }
        }
    }

    Write-Output ''
    Write-Output '--- Vanilla mobility engine methods / headless bootstrap IL ---'

    $mobilityBodies = @(
        $bodies | Where-Object {
            $_.Method -match 'Terraria\\.Main::(Initialize|Initialize_AlmostEverything|Initialize_Entities|Initialize_Items|Initialize_TileAndNPCData1|Initialize_TileAndNPCData2|PostContentLoadInitialize|SetTileValue)\\(' -or
            $_.Method -match 'Terraria\\.Player::(HorizontalMovement|JumpMovement|SlopeDownMovement|StepUp|ResetFloorFlags|Spawn)\\(' -or
            $_.Method -match 'Terraria\\.Tile::' -or
            $_.Method -match 'Terraria\\.WorldGen::(PlaceTile|KillTile|InWorld)\\(' -or
            $_.Method -match 'Terraria\\.Collision::(TileCollision|SolidCollision|IsWorldPointSolid)\\('
        }
    )

    foreach ($body in $mobilityBodies) {
        Write-Output ("MOBILITY IL {0} (code size: {1})" -f $body.Method, $body.CodeSize)
        $instructions = @($body.Instructions)
        $limit = if ($body.Method -match 'Terraria\\.Main::Initialize_AlmostEverything\\(') { 500 } else { 400 }
        $count = [Math]::Min($instructions.Length, $limit)
        for ($index = 0; $index -lt $count; $index++) {
            Write-Output ("  {0}" -f $instructions[$index])
        }
        if ($instructions.Length -gt $limit) {
            Write-Output ("  ... truncated after {0} of {1} IL instructions ..." -f $limit, $instructions.Length)
        }
    }

    Write-Output ''
    Write-Output '--- Trigger / Player.control* field access bridge ---'

    $fieldAccesses = @($report.RelevantFieldAccesses)
    foreach ($access in @($fieldAccesses | Where-Object {
        $_.Access -eq 'write' -and $_.Field -match 'Terraria.Player::control'
    })) {
        Write-Output ("PLAYER CONTROL WRITE {0}::{1} IL_{2:x4} {3}" -f $access.CallerType, $access.CallerMethod, $access.Offset, $access.Field)
    }

    foreach ($access in @($fieldAccesses | Where-Object {
        $_.Field -match 'Terraria.GameInput.Triggers'
    })) {
        Write-Output ("TRIGGER FIELD {0} {1}::{2} IL_{3:x4} {4}" -f $access.Access, $access.CallerType, $access.CallerMethod, $access.Offset, $access.Field)
    }

    foreach ($site in @($report.RelevantCallSites | Where-Object {
        $_.TargetMethod -match 'Terraria.GameInput.TriggersSet::CopyInto'
    })) {
        Write-Output ("COPY-INTO CALLSITE {0}::{1} -> {2}" -f $site.CallerType, $site.CallerMethod, $site.TargetMethod)
    }

    $bridgeBodies = @(
        $bodies | Where-Object {
            $_.Method -match 'Terraria\.(Main|Player|GameInput\.PlayerInput|GameInput\.TriggersPack|GameInput\.TriggersSet)::' -and
            ((($_.Instructions -join "`n") -match 'Terraria.Player::control|Terraria.GameInput.Triggers') -or
             ($_.Method -match 'Terraria\.GameInput\.PlayerInput::(get_CursorIsBusy|get_CurrentInputMode|get_InBuildingMode)\('))
        }
    )
    foreach ($body in $bridgeBodies) {
        Write-Output ("BRIDGE IL {0} (code size: {1})" -f $body.Method, $body.CodeSize)
        foreach ($instruction in $body.Instructions) {
            Write-Output ("  {0}" -f $instruction)
        }
    }

    $inputModeType = $report.Types |
        Where-Object { $_.FullName -eq 'Terraria.GameInput.InputMode' } |
        Select-Object -First 1
    if ($null -ne $inputModeType) {
        Write-Output ''
        Write-Output '--- InputMode enum constants used by CopyInto ---'
        foreach ($field in @($inputModeType.InterestingFields | Where-Object { $null -ne $_.ConstantValue })) {
            Write-Output ("INPUT MODE {0} = {1}" -f $field.Name, $field.ConstantValue)
        }
    }
    else {
        Write-Warning 'InputMode enum type is missing from this probe report; rerun the latest EngineApiProbe.'
    }

    Write-Output ''
    Write-Output '--- Main.DoUpdate and client input sampling IL ---'

    $mainDoUpdateBodies = @(
        $bodies | Where-Object { $_.Method -match 'Terraria.Main::DoUpdate\(' }
    )
    foreach ($body in $mainDoUpdateBodies) {
        Write-Output ("IL {0} (code size: {1})" -f $body.Method, $body.CodeSize)
        $instructions = @($body.Instructions)
        $printedUntil = -1
        $windowCount = 0
        for ($index = 0; $index -lt $instructions.Length; $index++) {
            if ($instructions[$index] -match 'PlayerInput|UpdateInput|SendData|TrySendData|UpdateWorld|DoUpdateInWorld|ShouldUpdateEntities') {
                $start = [Math]::Max(0, $index - 5)
                $end = [Math]::Min($instructions.Length - 1, $index + 5)
                if ($start -le $printedUntil) { continue }
                for ($near = $start; $near -le $end; $near++) {
                    Write-Output ("  {0}" -f $instructions[$near])
                }
                $printedUntil = $end
                $windowCount++
                if ($windowCount -ge 80) {
                    Write-Output '  ... Main.DoUpdate input/tick window limit reached ...'
                    break
                }
                Write-Output '  ...'
            }
        }
    }

    $playerInputBodies = @(
        $bodies | Where-Object { $_.Method -match 'Terraria.GameInput.PlayerInput::' }
    )
    foreach ($body in $playerInputBodies) {
        Write-Output ("IL {0} (code size: {1})" -f $body.Method, $body.CodeSize)
        $instructions = @($body.Instructions)
        if ($body.Method -match 'Terraria.GameInput.PlayerInput::UpdateInput\(') {
            foreach ($instruction in $instructions) {
                Write-Output ("  {0}" -f $instruction)
            }
            Write-Output '  ... end of complete PlayerInput.UpdateInput body ...'
            continue
        }
        $printedUntil = -1
        $windowCount = 0
        for ($index = 0; $index -lt $instructions.Length; $index++) {
            if ($instructions[$index] -match 'Triggers|KeyStatus|UpdateInput|Input|Mouse|Keyboard|GamePad|Main::|NetMessage|Player::control') {
                $start = [Math]::Max(0, $index - 6)
                $end = [Math]::Min($instructions.Length - 1, $index + 6)
                if ($start -le $printedUntil) { continue }
                for ($near = $start; $near -le $end; $near++) {
                    Write-Output ("  {0}" -f $instructions[$near])
                }
                $printedUntil = $end
                $windowCount++
                if ($windowCount -ge 100) {
                    Write-Output '  ... PlayerInput IL window limit reached ...'
                    break
                }
                Write-Output '  ...'
            }
        }
    }

    Write-Output ''
    Write-Output '--- NetMessage.SendData / TrySendData IL around PlayerControls and transform encoding ---'
    $sendBodies = @(
        $bodies | Where-Object { $_.Method -match 'Terraria.NetMessage::(SendData|TrySendData)\(' }
    )
    foreach ($body in $sendBodies) {
        Write-Output ("IL {0} (code size: {1})" -f $body.Method, $body.CodeSize)
        $instructions = @($body.Instructions)
        $printedUntil = -1
        $windowCount = 0
        for ($index = 0; $index -lt $instructions.Length; $index++) {
            if ($instructions[$index] -match 'PlayerControls|MessageID|BinaryWriter|WriteByte|WriteInt|WriteSingle|WriteVector|controlLeft|controlRight|controlJump|Entity::(position|velocity)|myPlayer|remoteClient|ignoreClient') {
                $start = [Math]::Max(0, $index - 8)
                $end = [Math]::Min($instructions.Length - 1, $index + 8)
                if ($start -le $printedUntil) { continue }
                for ($near = $start; $near -le $end; $near++) {
                    Write-Output ("  {0}" -f $instructions[$near])
                }
                $printedUntil = $end
                $windowCount++
                if ($windowCount -ge 100) {
                    Write-Output '  ... NetMessage send IL window limit reached ...'
                    break
                }
                Write-Output '  ...'
            }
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
        $switchCount = 0
        $switchCandidates = @()

        for ($index = 0; $index -lt $instructions.Length; $index++) {
            $instructionText = [string]$instructions[$index]
            if ($instructionText -match '\bswitch\b') {
                $switchCount++
                # Mono.Cecil formats switch operands as "switch IL_xxxx,..."
                # (without parentheses). Split after the opcode so the switch
                # instruction's own IL label is never mistaken for target slot 0.
                $switchParts = $instructionText -split '\bswitch\b\s*', 2
                $switchTail = if ($switchParts.Count -gt 1) { $switchParts[1] } else { '' }
                $candidateTargets = @([regex]::Matches($switchTail, 'IL_([0-9a-fA-F]+)') |
                    ForEach-Object { [Convert]::ToInt32($_.Groups[1].Value, 16) })

                $switchCandidates += [pscustomobject]@{
                    Index = $index
                    Count = $candidateTargets.Count
                    Targets = $candidateTargets
                    Text = $instructionText
                }

                # Keep the largest table. GetData may contain smaller switches
                # after its packet dispatch, so the last switch is not reliable.
                if ($candidateTargets.Count -gt $switchTargets.Count) {
                    $switchIndex = $index
                    $switchTargets = $candidateTargets
                }
            }
        }

        Write-Output ("SWITCH SCAN: {0} switch instruction(s) found" -f $switchCount)
        foreach ($candidate in @($switchCandidates | Sort-Object Count -Descending | Select-Object -First 8)) {
            Write-Output ("  SWITCH IL index {0}: {1} target(s): {2}" -f $candidate.Index, $candidate.Count, $candidate.Text)
        }

        if ($switchTargets.Count -gt 0) {
            Write-Output ("LARGEST SWITCH TABLE: {0} targets at instruction index {1}" -f $switchTargets.Count, $switchIndex)
            $switchStart = [Math]::Max(0, $switchIndex - 12)
            for ($near = $switchStart; $near -le $switchIndex; $near++) {
                Write-Output ("  {0}" -f $instructions[$near])
            }
            for ($case = 0; $case -lt $switchTargets.Count; $case++) {
                if ($case -le 32 -or $case -ge 240) {
                    Write-Output ("  SWITCH_SLOT {0} -> IL_{1:x4}" -f $case, $switchTargets[$case])
                }
            }
        }
        else {
            Write-Warning 'No switch instruction with parseable IL targets was found in MessageBuffer.GetData.'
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
                Write-Output ("  [nearest switch target / candidate case slot {0}]" -f $caseLabel)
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
                Where-Object { $_.Name -match '^PlayerControls?$' } |
                Select-Object -First 1
        }

        $switchIndexAdjustment = 0
        if ($switchIndex -ge 2 -and
            $instructions[$switchIndex - 1] -match ':\s*sub$' -and
            $instructions[$switchIndex - 2] -match ':\s*ldc\.i4\.1$') {
            $switchIndexAdjustment = -1
        }
        Write-Output ("SWITCH INDEX ADJUSTMENT: {0} (message ID + adjustment = switch slot)" -f $switchIndexAdjustment)

        if ($null -ne $playerControlsField -and $null -ne $playerControlsField.ConstantValue) {
            $playerControlsMessageId = [int]$playerControlsField.ConstantValue
            Write-Output ("PLAYER_CONTROLS_MESSAGE_ID = {0}" -f $playerControlsMessageId)
            $candidateMessageIds = @($playerControlsMessageId, $playerControlsMessageId + 1)
        }
        else {
            Write-Warning 'MessageID.PlayerControls constant was not found; packet switch entry cannot be selected by name.'
            $candidateMessageIds = @()
        }

        foreach ($candidateMessageId in $candidateMessageIds) {
            $candidateSlot = $candidateMessageId + $switchIndexAdjustment
            if ($candidateSlot -ge 0 -and $candidateSlot -lt $switchTargets.Count) {
                $targetOffset = $switchTargets[$candidateSlot]
                $targetIndex = -1
                for ($index = 0; $index -lt $instructions.Length; $index++) {
                    if ($instructions[$index] -match ("^IL_{0:x4}:" -f $targetOffset)) {
                        $targetIndex = $index
                        break
                    }
                }
                if ($targetIndex -ge 0) {
                    Write-Output ("MESSAGE_ID {0} (switch slot {1}) entry:" -f $candidateMessageId, $candidateSlot)

                    # The handler normally runs until the next distinct switch
                    # target in IL order. Dump the complete case range instead
                    # of a fixed 120-instruction excerpt.
                    $nextTargetOffsets = @(
                        $switchTargets |
                            Where-Object { $_ -gt $targetOffset } |
                            Sort-Object -Unique
                    )
                    $end = $instructions.Length - 1
                    if ($nextTargetOffsets.Count -gt 0) {
                        $nextTargetOffset = [int]$nextTargetOffsets[0]
                        for ($scan = $targetIndex + 1; $scan -lt $instructions.Length; $scan++) {
                            if ($instructions[$scan] -match ("^IL_{0:x4}:" -f $nextTargetOffset)) {
                                $end = $scan - 1
                                Write-Output ("  [handler range ends before next switch target IL_{0:x4}]" -f $nextTargetOffset)
                                break
                            }
                        }
                    }

                    for ($near = $targetIndex; $near -le $end; $near++) {
                        Write-Output ("  {0}" -f $instructions[$near])
                    }
                    if ($end -lt $instructions.Length - 1) {
                        Write-Output '  [end of selected switch case]'
                    }
                    else {
                        Write-Output '  [reached end of method; no later switch target found]'
                    }
                }
                else {
                    Write-Warning ("Could not find IL target IL_{0:x4} for message ID {1} / slot {2}." -f $targetOffset, $candidateMessageId, $candidateSlot)
                }
            }
            else {
                Write-Warning ("Message ID {0} resolves to out-of-range switch slot {1}." -f $candidateMessageId, $candidateSlot)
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

    $typeNames = @('Terraria.Main', 'Terraria.Player', 'Terraria.GameInput.PlayerInput', 'Terraria.GameInput.Triggers', 'Terraria.GameInput.TriggersPack', 'Terraria.GameInput.TriggersSet', 'Terraria.NetMessage')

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
                        $_.Name -match '^(Update|DoUpdate.*|mfwh_DoUpdate.*|DoUpdateInWorld|UpdatePlayers|UpdateEntities|UpdateNPCs|UpdateProjectiles|UpdateTime|Update_NPC.*)$'
                    }
            )
        }
        elseif ($typeName -eq 'Terraria.Player') {
            $methods = @(
                $type.CandidateMethods |
                    Where-Object { $_.Name -match '^(Update|Update_NPCCollision)$' }
            )
        }
        elseif ($typeName -eq 'Terraria.GameInput.PlayerInput') {
            $methods = @(
                $type.CandidateMethods |
                    Where-Object { $_.Name -match 'Update|Input|Mouse|Keyboard|GamePad|Trigger|CursorIsBusy|CurrentInputMode' } |
                    Select-Object -First 80
            )
        }
        elseif ($typeName -eq 'Terraria.GameInput.Triggers' -or $typeName -eq 'Terraria.GameInput.TriggersPack' -or $typeName -eq 'Terraria.GameInput.TriggersSet') {
            $methods = @(
                $type.CandidateMethods |
                    Where-Object { $_.Name -match 'Update|Reset|Trigger|Current|Set' } |
                    Select-Object -First 80
            )
        }
        else {
            $methods = @(
                $type.CandidateMethods |
                    Where-Object { $_.Name -match 'SendData|TrySendData' } |
                    Select-Object -First 80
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

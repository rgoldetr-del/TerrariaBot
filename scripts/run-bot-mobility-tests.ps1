[CmdletBinding()]
param(
    [string]$TShockRoot = $env:TSHOCK_ROOT,
    [string]$PluginConfigPath,
    [switch]$PreviewMobilityFixtures,
    [ValidateRange(1, 60)]
    [int]$MobilityTimeoutMinutes = 15
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path

function Write-Stage {
    param([Parameter(Mandatory = $true)][string]$Message)
    Write-Host ""
    Write-Host ("=== " + $Message + " ===") -ForegroundColor Cyan
}

function Read-PluginConfig {
    param([Parameter(Mandatory = $true)][string]$Path)

    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) {
        throw "Конфиг плагина не найден: $Path"
    }

    try {
        $json = Get-Content -LiteralPath $Path -Raw -Encoding UTF8
        $config = $json | ConvertFrom-Json
    }
    catch {
        throw "Не удалось прочитать JSON конфигурации '$Path': $($_.Exception.Message)"
    }

    $launcherProperty = $config.PSObject.Properties |
        Where-Object { $_.Name -ieq "GenuineClientLauncherPath" } |
        Select-Object -First 1
    if ($null -eq $launcherProperty -or [string]::IsNullOrWhiteSpace([string]$launcherProperty.Value)) {
        throw "В '$Path' не заполнен GenuineClientLauncherPath. Укажи путь к ClientLauncher.exe в конфиге плагина."
    }

    $launcher = [string]$launcherProperty.Value
    if (-not [IO.Path]::IsPathRooted($launcher)) {
        $launcher = Join-Path (Split-Path -Parent $Path) $launcher
    }
    $launcher = [IO.Path]::GetFullPath($launcher)

    if (-not (Test-Path -LiteralPath $launcher -PathType Leaf)) {
        throw "ClientLauncher.exe из GenuineClientLauncherPath не найден: $launcher"
    }
    if ([IO.Path]::GetFileName($launcher) -ine "ClientLauncher.exe") {
        throw "GenuineClientLauncherPath должен указывать на ClientLauncher.exe, сейчас: $launcher"
    }

    $gameDirectory = ''
    $gameDirectoryProperty = $config.PSObject.Properties |
        Where-Object { $_.Name -ieq "GenuineClientGameDirectory" } |
        Select-Object -First 1
    if ($null -ne $gameDirectoryProperty -and
        -not [string]::IsNullOrWhiteSpace([string]$gameDirectoryProperty.Value)) {
        $gameDirectory = [string]$gameDirectoryProperty.Value
        if (-not [IO.Path]::IsPathRooted($gameDirectory)) {
            $gameDirectory = Join-Path (Split-Path -Parent $Path) $gameDirectory
        }
        $gameDirectory = [IO.Path]::GetFullPath($gameDirectory)
    }

    return [pscustomobject]@{
        ConfigPath = (Resolve-Path -LiteralPath $Path).Path
        LauncherPath = $launcher
        RuntimeDirectory = (Split-Path -Parent $launcher)
        GameDirectory = $gameDirectory
    }
}

function Find-PluginConfig {
    param(
        [string]$ExplicitPath,
        [string]$Root
    )

    if (-not [string]::IsNullOrWhiteSpace($ExplicitPath)) {
        $candidate = $ExplicitPath
        if (-not [IO.Path]::IsPathRooted($candidate)) {
            $candidate = Join-Path $repoRoot $candidate
        }
        return Read-PluginConfig -Path ([IO.Path]::GetFullPath($candidate))
    }

    $expected = Join-Path $Root "tshock\TerrariaBot\peizhiwenjian.json"
    if (Test-Path -LiteralPath $expected -PathType Leaf) {
        return Read-PluginConfig -Path $expected
    }

    $found = @(Get-ChildItem -LiteralPath $Root -Filter "peizhiwenjian.json" -File -Recurse -ErrorAction SilentlyContinue)
    $valid = @()
    foreach ($file in $found) {
        try {
            $valid += Read-PluginConfig -Path $file.FullName
        }
        catch {
            # Ignore unrelated or incomplete configs. Use -PluginConfigPath if the
            # server keeps its save directory outside TShockRoot.
        }
    }

    if ($valid.Count -eq 1) {
        return $valid[0]
    }
    if ($valid.Count -gt 1) {
        $foundPaths = ($valid | ForEach-Object { "  $($_.ConfigPath) -> $($_.LauncherPath)" }) -join [Environment]::NewLine
        throw ("Найдено несколько конфигов TerrariaBot. Передай -PluginConfigPath:" + [Environment]::NewLine + $foundPaths)
    }

    throw @"
Не удалось найти конфиг плагина peizhiwenjian.json с заполненным GenuineClientLauncherPath.
Проверялся каталог: $Root
Ожидаемый путь: $expected

Запусти TShock с плагином хотя бы один раз и укажи абсолютный GenuineClientLauncherPath.
Если каталог сохранений находится отдельно, передай -PluginConfigPath с полным путём к peizhiwenjian.json.
"@
}



function Get-PanelManagedTShockProcess {
    param([Parameter(Mandatory = $true)][string]$ServerExecutable)

    $expectedPath = [System.IO.Path]::GetFullPath($ServerExecutable)
    $expectedDirectory = Split-Path -Parent $expectedPath
    $expectedServerDll = [System.IO.Path]::GetFullPath((Join-Path $expectedDirectory 'TShock.Server.dll'))
    $expectedWorldPath = [System.IO.Path]::GetFullPath((Join-Path $expectedDirectory 'worlds\TerrariaBotTest.wld'))

    # The Control Panel can run the app-host executable directly, or adopt a
    # dotnet.exe process that hosts this exact TShock.Server.dll.
    $candidates = @(Get-CimInstance -ClassName Win32_Process -Filter "Name='TShock.Server.exe' OR Name='dotnet.exe'" -ErrorAction Stop)
    foreach ($candidate in $candidates) {
        $candidateName = [string]$candidate.Name
        $candidatePath = [string]$candidate.ExecutablePath
        $commandLine = [string]$candidate.CommandLine
        $isExpectedAppHost = $candidateName -ieq 'TShock.Server.exe' -and
            -not [string]::IsNullOrWhiteSpace($candidatePath) -and
            [string]::Equals([System.IO.Path]::GetFullPath($candidatePath), $expectedPath, [StringComparison]::OrdinalIgnoreCase)
        $isExpectedDotnetHost = $candidateName -ieq 'dotnet.exe' -and
            -not [string]::IsNullOrWhiteSpace($commandLine) -and
            $commandLine.IndexOf($expectedServerDll, [StringComparison]::OrdinalIgnoreCase) -ge 0
        if (-not ($isExpectedAppHost -or $isExpectedDotnetHost)) {
            continue
        }

        $worldMatch = [regex]::Match(
            $commandLine,
            '(?i)(?:^|\s)"?-world"?\s+(?:"(?<quoted>[^"]+)"|(?<plain>[^\s]+))'
        )
        if (-not $worldMatch.Success) {
            continue
        }
        $worldArgument = if ($worldMatch.Groups['quoted'].Success) {
            $worldMatch.Groups['quoted'].Value
        } else {
            $worldMatch.Groups['plain'].Value
        }
        if ([System.IO.Path]::IsPathRooted($worldArgument)) {
            $candidateWorldPath = [System.IO.Path]::GetFullPath($worldArgument)
        } else {
            $candidateWorldPath = [System.IO.Path]::GetFullPath((Join-Path $expectedDirectory $worldArgument))
        }
        if (-not [string]::Equals($candidateWorldPath, $expectedWorldPath, [StringComparison]::OrdinalIgnoreCase)) {
            continue
        }

        if ($commandLine -notmatch '(?i)"?-port"?\s+"?7777"?' -or
            $commandLine -notmatch '(?i)"?-ip"?\s+"?127\.0\.0\.1"?') {
            continue
        }

        $tokenMatch = [regex]::Match(
            $commandLine,
            '(?i)"?(?:--rest-token|-rest-token)"?\s+(?:"(?<quoted>[^"]+)"|(?<plain>[^\s]+))'
        )
        if (-not $tokenMatch.Success) {
            throw "TShock запущен из панели, но REST-токен не найден в аргументах процесса PID=$($candidate.ProcessId). Перезапусти TShock через панель."
        }
        $token = if ($tokenMatch.Groups['quoted'].Success) {
            $tokenMatch.Groups['quoted'].Value
        } else {
            $tokenMatch.Groups['plain'].Value
        }

        $port = 7878
        $portMatch = [regex]::Match($commandLine, '(?i)"?(?:--rest-port|-rest-port)"?\s+"?(?<port>\d+)"?')
        if ($portMatch.Success) {
            $port = [int]$portMatch.Groups['port'].Value
        }

        try {
            $liveProcess = Get-Process -Id ([int]$candidate.ProcessId) -ErrorAction Stop
            if ($liveProcess.HasExited) { continue }
        }
        catch {
            continue
        }

        return [pscustomobject]@{
            ProcessId = [int]$candidate.ProcessId
            ProcessName = $candidateName
            ExecutablePath = $candidatePath
            Token = $token
            Port = $port
            CommandLine = $commandLine
        }
    }
    return $null
}


function Ensure-ControlPanelOpen {
    param([Parameter(Mandatory = $true)][string]$PanelScript)

    $panelPath = [System.IO.Path]::GetFullPath($PanelScript)
    $processes = @(Get-CimInstance -ClassName Win32_Process -Filter "Name='powershell.exe' OR Name='powershell_ise.exe' OR Name='pwsh.exe'" -ErrorAction SilentlyContinue)
    $existing = $processes | Where-Object {
        -not [string]::IsNullOrWhiteSpace([string]$_.CommandLine) -and
        $_.CommandLine.IndexOf($panelPath, [StringComparison]::OrdinalIgnoreCase) -ge 0
    } | Select-Object -First 1

    if ($null -ne $existing) {
        Write-Host "Панель управления уже открыта (PID=$($existing.ProcessId))." -ForegroundColor Green
        return
    }

    $windowsPowerShell = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
    if (-not (Test-Path -LiteralPath $windowsPowerShell -PathType Leaf)) {
        throw "Не найден Windows PowerShell 5.1 для запуска панели: $windowsPowerShell"
    }
    $arguments = '-NoProfile -ExecutionPolicy Bypass -File "' + $panelPath.Replace('"', '\"') + '"'
    Start-Process -FilePath $windowsPowerShell -ArgumentList $arguments
    Write-Host "Открыта панель управления TerrariaBot." -ForegroundColor Green
}


function Invoke-PanelRestCommand {
    param(
        [Parameter(Mandatory = $true)]$Server,
        [Parameter(Mandatory = $true)][string]$Command
    )

    $query = 'token=' + [Uri]::EscapeDataString([string]$Server.Token) +
        '&cmd=' + [Uri]::EscapeDataString($Command)
    $uri = "http://127.0.0.1:$([int]$Server.Port)/v3/server/rawcmd?$query"
    $request = [System.Net.HttpWebRequest]::Create($uri)
    $request.Method = 'GET'
    $request.Timeout = 10000
    $request.ReadWriteTimeout = 10000
    $request.KeepAlive = $false
    $request.Proxy = $null

    $response = $null
    $stream = $null
    $reader = $null
    $statusCode = 0
    $body = ''
    $errorMessage = $null
    try {
        $response = [System.Net.HttpWebResponse]$request.GetResponse()
        $statusCode = [int]$response.StatusCode
        $stream = $response.GetResponseStream()
        if ($stream) {
            $reader = New-Object System.IO.StreamReader($stream)
            $body = $reader.ReadToEnd()
        }
    }
    catch [System.Net.WebException] {
        $errorMessage = $_.Exception.Message
        if ($_.Exception.Response) {
            $response = [System.Net.HttpWebResponse]$_.Exception.Response
            $statusCode = [int]$response.StatusCode
            $stream = $response.GetResponseStream()
            if ($stream) {
                $reader = New-Object System.IO.StreamReader($stream)
                $body = $reader.ReadToEnd()
            }
        }
    }
    catch {
        $errorMessage = $_.Exception.Message
    }
    finally {
        if ($reader) { $reader.Dispose() }
        elseif ($stream) { $stream.Dispose() }
        if ($response) { $response.Close() }
    }

    $success = $statusCode -ge 200 -and $statusCode -lt 300
    if ($success -and -not [string]::IsNullOrWhiteSpace($body)) {
        try {
            $payload = ConvertFrom-Json -InputObject $body -ErrorAction Stop
            $errorProperty = $payload.PSObject.Properties['error']
            $statusProperty = $payload.PSObject.Properties['status']
            if (($null -ne $errorProperty -and [bool]$errorProperty.Value) -or
                ($null -ne $statusProperty -and
                    $null -ne $statusProperty.Value -and
                    [string]$statusProperty.Value -ne '200')) {
                $success = $false
            }
        }
        catch {
            if ($body -match '"error"\s*:') { $success = $false }
        }
    }

    return [pscustomobject]@{
        Success = $success
        StatusCode = $statusCode
        Body = $body
        Error = $errorMessage
    }
}


function Get-PanelTShockLogPath {
    param([Parameter(Mandatory = $true)][DateTime]$ProcessStartTime)

    $logDirectory = Join-Path $env:LOCALAPPDATA 'TerrariaBot\Logs'
    if (-not (Test-Path -LiteralPath $logDirectory -PathType Container)) { return $null }
    $notBefore = $ProcessStartTime.AddSeconds(-10)
    $candidate = Get-ChildItem -LiteralPath $logDirectory -Filter 'tshock-*.log' -File -ErrorAction SilentlyContinue |
        Where-Object { $_.CreationTime -ge $notBefore -or $_.LastWriteTime -ge $notBefore } |
        Sort-Object CreationTime -Descending |
        Select-Object -First 1
    if ($null -eq $candidate) { return $null }
    return $candidate.FullName
}

function Get-LogFileLength {
    param([Parameter(Mandatory = $true)][string]$Path)
    $stream = [System.IO.File]::Open($Path, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, [System.IO.FileShare]::ReadWrite)
    try { return [long]$stream.Length }
    finally { $stream.Dispose() }
}

function Read-LogTextFromOffset {
    param(
        [Parameter(Mandatory = $true)][string]$Path,
        [Parameter(Mandatory = $true)][long]$Offset
    )
    $stream = [System.IO.File]::Open($Path, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, [System.IO.FileShare]::ReadWrite)
    try {
        if ($Offset -gt $stream.Length) { $Offset = 0 }
        [void]$stream.Seek($Offset, [System.IO.SeekOrigin]::Begin)
        $reader = New-Object System.IO.StreamReader($stream, [System.Text.Encoding]::UTF8, $true, 4096, $true)
        try { return $reader.ReadToEnd() }
        finally { $reader.Dispose() }
    }
    finally { $stream.Dispose() }
}

function Invoke-VanillaMobilityTestsThroughPanel {
    param(
        [Parameter(Mandatory = $true)][string]$ServerRoot,
        [Parameter(Mandatory = $true)][string]$PluginConfigPath,
        [Parameter(Mandatory = $true)][int]$TimeoutMinutes
    )

    $expectedPanelRoot = [System.IO.Path]::GetFullPath(
        (Join-Path $repoRoot 'vendor\TShock-1.4.6\TShockLauncher\bin\Release\net9.0')
    )
    $resolvedServerRoot = [System.IO.Path]::GetFullPath($ServerRoot)
    if (-not [string]::Equals($expectedPanelRoot, $resolvedServerRoot, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Панель управления использует фиксированный TShockRoot '$expectedPanelRoot', а сборка найдена в '$resolvedServerRoot'. Live-тест через панель безопасно поддерживается только для стандартного vendor-пути."
    }

    $worldFile = Join-Path $ServerRoot 'worlds\TerrariaBotTest.wld'
    $serverExecutable = Join-Path $ServerRoot 'TShock.Server.exe'
    if (-not (Test-Path -LiteralPath $worldFile -PathType Leaf)) {
        throw "Отдельный тестовый мир не найден: $worldFile. Создай TerrariaBotTest.wld через панель управления и повтори запуск."
    }
    if (-not (Test-Path -LiteralPath $serverExecutable -PathType Leaf)) {
        throw "Не найден TShock.Server.exe: $serverExecutable"
    }

    $config = Get-Content -LiteralPath $PluginConfigPath -Raw -Encoding UTF8 | ConvertFrom-Json
    $autoStartProperty = $config.PSObject.Properties |
        Where-Object { $_.Name -ieq 'AutoStart' } |
        Select-Object -First 1
    if ($null -eq $autoStartProperty -or [bool]$autoStartProperty.Value) {
        throw "Для безопасного mobility-прогона в '$PluginConfigPath' явно установи AutoStart=false. Runner не должен параллельно создавать обычного игрового бота."
    }

    $panelScript = Join-Path $PSScriptRoot 'terrariabot-control-panel.ps1'
    if (-not (Test-Path -LiteralPath $panelScript -PathType Leaf)) {
        throw "Не найдена панель управления: $panelScript"
    }
    Ensure-ControlPanelOpen -PanelScript $panelScript

    Write-Host ''
    Write-Host 'В панели управления включи переключатель «TShock · 127.0.0.1:7777».' -ForegroundColor Yellow
    Write-Host 'Сервер будет запущен самой панелью на отдельном мире TerrariaBotTest.wld.'
    if ($PreviewMobilityFixtures) {
        Write-Host 'Витрина строится на пустом сервере; после подтверждения можно подключить игрока только для осмотра.' -ForegroundColor Yellow
    }
    else {
        Write-Host 'Не запускай обычного бота и не подключай игроков к тестовому серверу.' -ForegroundColor Yellow
    }

    $server = $null
    $startupDeadline = (Get-Date).AddMinutes(10)
    $lastNotice = [DateTime]::MinValue
    while ((Get-Date) -lt $startupDeadline) {
        $server = Get-PanelManagedTShockProcess -ServerExecutable $serverExecutable
        if ($null -ne $server) { break }

        if (((Get-Date) - $lastNotice).TotalSeconds -ge 15) {
            Write-Host 'Ожидаю запуска TShock из панели...' -ForegroundColor DarkYellow
            $lastNotice = Get-Date
        }
        Start-Sleep -Seconds 2
    }
    if ($null -eq $server) {
        throw 'TShock не был запущен из панели за 10 минут. Нажми переключатель TShock в панели и повтори.'
    }

    $serverProcess = Get-Process -Id $server.ProcessId -ErrorAction Stop
    Write-Host "Обнаружен TShock из панели: PID=$($server.ProcessId), REST=127.0.0.1:$($server.Port)." -ForegroundColor Green

    $panelServerLog = $null
    $readyDeadline = (Get-Date).AddMinutes(10)
    $serverReady = $false
    while ((Get-Date) -lt $readyDeadline) {
        if ($serverProcess.HasExited) {
            throw "TShock PID=$($server.ProcessId) завершился до загрузки плагина."
        }
        if ([string]::IsNullOrWhiteSpace($panelServerLog)) {
            $panelServerLog = Get-PanelTShockLogPath -ProcessStartTime $serverProcess.StartTime
        }
        if (-not [string]::IsNullOrWhiteSpace($panelServerLog) -and
            (Test-Path -LiteralPath $panelServerLog -PathType Leaf)) {
            try {
                $logText = [System.IO.File]::ReadAllText($panelServerLog)
                if ($logText -match '\[TerrariaBot\]\s*tick=1\b') {
                    $serverReady = $true
                    break
                }
            }
            catch { }
        }
        Start-Sleep -Seconds 2
    }
    if (-not $serverReady) {
        $logHint = if ($panelServerLog) { $panelServerLog } else { (Join-Path $env:LOCALAPPDATA 'TerrariaBot\Logs') }
        throw "Панель запустила TShock PID=$($server.ProcessId), но в актуальном логе панели не появился маркер готовности [TerrariaBot] tick=1. Проверь $logHint"
    }

    if ($PreviewMobilityFixtures) {
        $previewLogOffset = Get-LogFileLength -Path $panelServerLog
        $previewResponse = Invoke-PanelRestCommand -Server $server -Command '/bot mobility preview'
        if (-not $previewResponse.Success) {
            throw "REST-команда построения mobility preview отклонена (HTTP $($previewResponse.StatusCode)): $($previewResponse.Body) $($previewResponse.Error)"
        }

        $previewDeadline = (Get-Date).AddSeconds(45)
        $previewBuilt = $false
        $previewResult = $null
        while ((Get-Date) -lt $previewDeadline) {
            if ($serverProcess.HasExited) {
                throw "TShock PID=$($server.ProcessId) завершился при построении mobility preview."
            }
            if (Test-Path -LiteralPath $panelServerLog -PathType Leaf) {
                $logText = Read-LogTextFromOffset -Path $panelServerLog -Offset $previewLogOffset
                $previewMatch = [regex]::Match(
                    $logText,
                    "\[mobility-test\]\s+command='preview'\s+result='(?<result>[^']*)'"
                )
                if ($previewMatch.Success) {
                    $previewResult = $previewMatch.Groups['result'].Value
                    if ($previewResult -notmatch '^visual preview built in TerrariaBotTest') {
                        throw "Mobility preview refused: $previewResult"
                    }
                    $previewBuilt = $true
                    break
                }
            }
            Start-Sleep -Seconds 1
        }

        if (-not $previewBuilt) {
            throw "Команда /bot mobility preview отправлена, но подтверждение плагина не появилось в логе $panelServerLog."
        }

        Write-Host ''
        Write-Host 'Визуальная витрина M040/M041 построена; автоматическое движение не запускалось.' -ForegroundColor Green
        Write-Host $previewResult -ForegroundColor Cyan
        Write-Host 'Теперь можно подключиться к TerrariaBotTest и осмотреть обе трассы.' -ForegroundColor Green
        Write-Host 'Для очистки отключи всех игроков и выполни /bot mobility preview clear в TShock REST/консоли.' -ForegroundColor Yellow
        Write-Host 'TShock оставлен запущенным под управлением панели.' -ForegroundColor Green
        return
    }

    $startLogOffset = Get-LogFileLength -Path $panelServerLog
    $startResponse = Invoke-PanelRestCommand -Server $server -Command '/bot mobility start'
    if (-not $startResponse.Success) {
        throw "REST-команда запуска mobility-тестов отклонена (HTTP $($startResponse.StatusCode)): $($startResponse.Body) $($startResponse.Error)"
    }

    $startDeadline = (Get-Date).AddSeconds(45)
    $runnerStarted = $false
    $runId = $null
    while ((Get-Date) -lt $startDeadline) {
        if ($serverProcess.HasExited) {
            throw "TShock PID=$($server.ProcessId) завершился при запуске mobility-тестов."
        }
        if (Test-Path -LiteralPath $panelServerLog -PathType Leaf) {
            $logText = Read-LogTextFromOffset -Path $panelServerLog -Offset $startLogOffset
            $startMatch = [regex]::Match(
                $logText,
                "\[mobility-test\]\s+command='start'\s+result='(?<result>[^']*)'"
            )
            if ($startMatch.Success) {
                $startResult = $startMatch.Groups['result'].Value
                 $scenarioMatch = [regex]::Match($startResult, '^started (?<count>\d+) vanilla-engine scenarios')
                if (-not $scenarioMatch.Success -or [int]$scenarioMatch.Groups['count'].Value -le 0) {
                    throw "Mobility runner отказался запускаться или вернул неизвестное число сценариев: $startResult"
                }
                $scenarioCount = [int]$scenarioMatch.Groups['count'].Value
                $idMatch = [regex]::Match($startResult, 'run=(?<id>[0-9a-fA-F]+)')
                if (-not $idMatch.Success) {
                    throw "Runner сообщил о запуске, но не вернул RunId: $startResult"
                }
                $runId = $idMatch.Groups['id'].Value
                $runnerStarted = $true
                break
            }
        }
        Start-Sleep -Seconds 1
    }
    if (-not $runnerStarted) {
        throw "Команда /bot mobility start отправлена, но подтверждение плагина не появилось в логе $panelServerLog."
    }

    Write-Host "Запущен vanilla engine run=$runId ($scenarioCount сценариев). Не закрывай панель и не останавливай TShock." -ForegroundColor Green
    $runDeadline = (Get-Date).AddMinutes($TimeoutMinutes)
    $lastProgress = [DateTime]::MinValue
    $completedReport = $null
    $abortedReport = $null

    try {
        while ((Get-Date) -lt $runDeadline) {
            if ($serverProcess.HasExited) {
                throw "TShock PID=$($server.ProcessId) завершился до окончания тестов."
            }

            $completedName = "mobility-$runId-completed.json"
            $abortedName = "mobility-$runId-aborted.json"
            $completedReport = Get-ChildItem -LiteralPath $ServerRoot -Filter $completedName -File -Recurse -ErrorAction SilentlyContinue |
                Select-Object -First 1
            if ($completedReport) { break }

            $abortedReport = Get-ChildItem -LiteralPath $ServerRoot -Filter $abortedName -File -Recurse -ErrorAction SilentlyContinue |
                Select-Object -First 1
            if ($abortedReport) {
                $abortData = Get-Content -LiteralPath $abortedReport.FullName -Raw -Encoding UTF8 | ConvertFrom-Json
                throw "Mobility runner аварийно завершился. Report: $($abortedReport.FullName); completed=$($abortData.Scenarios.Count)."
            }

            if (((Get-Date) - $lastProgress).TotalSeconds -ge 15) {
                $passedCount = 0
                $failedCount = 0
                if (Test-Path -LiteralPath $panelServerLog -PathType Leaf) {
                    $logText = Read-LogTextFromOffset -Path $panelServerLog -Offset $startLogOffset
                    $passedCount = [regex]::Matches($logText, '\[mobility-test\]\s+PASS\s+M\d{3}-').Count
                    $failedCount = [regex]::Matches($logText, '\[mobility-test\]\s+FAIL\s+M\d{3}-').Count
                }
                Write-Host "Mobility run ${runId}: PASS=$passedCount FAIL=$failedCount / $scenarioCount" -ForegroundColor DarkCyan
                $lastProgress = Get-Date
            }
            Start-Sleep -Seconds 3
        }

        if ($null -eq $completedReport) {
            throw "Mobility-тесты превысили лимит $TimeoutMinutes мин. Скрипт отправит /bot mobility stop для восстановления тестовой арены."
        }

        $report = Get-Content -LiteralPath $completedReport.FullName -Raw -Encoding UTF8 | ConvertFrom-Json
        $results = @($report.Scenarios)
        $failed = @($results | Where-Object { -not [bool]$_.Passed })

        Write-Host ''
        Write-Host "Mobility report: $($completedReport.FullName)"
        Write-Host "Scenarios: $($results.Count), PASS: $($results.Count - $failed.Count), FAIL: $($failed.Count)"

        if ($results.Count -ne $scenarioCount) {
            throw "Плагин сообщил о $scenarioCount сценариях, но в отчёте найдено $($results.Count). Report: $($completedReport.FullName)"
        }
        if ($failed.Count -gt 0) {
            foreach ($item in $failed) {
                Write-Host ("FAIL {0}: {1} (ticks={2}, end=({3:0.0},{4:0.0}))" -f
                    $item.Id, $item.Reason, $item.Ticks, $item.EndX, $item.EndY) -ForegroundColor Red
            }
            throw "$($failed.Count) vanilla-engine mobility scenario(s) failed. Full report: $($completedReport.FullName)"
        }

        Write-Host "Все $scenarioCount сценариев прошли на оригинальном Terraria.Player.Update." -ForegroundColor Green
    }
    finally {
        # An aborted report means the plugin already executed Abort() and its
        # Restore() finally block. Re-query here to cover an abort racing this
        # script's last poll, and only send stop when no terminal report exists.
        if ($runnerStarted -and $null -eq $completedReport) {
            if ($null -eq $abortedReport) {
                $abortedName = "mobility-$runId-aborted.json"
                $abortedReport = Get-ChildItem -LiteralPath $ServerRoot -Filter $abortedName -File -Recurse -ErrorAction SilentlyContinue |
                    Select-Object -First 1
            }
            if ($null -eq $abortedReport) {
                try {
                    [void](Invoke-PanelRestCommand -Server $server -Command '/bot mobility stop')
                    Write-Warning 'Отправлен /bot mobility stop; runner должен сохранить отчёт и восстановить тестовую арену.'
                }
                catch {
                    Write-Warning "Не удалось отправить аварийную команду остановки mobility runner: $($_.Exception.Message)"
                }
            }
            else {
                Write-Host 'Runner уже создал aborted-отчёт; его аварийный обработчик выполнил восстановление арены, повторная stop-команда не отправляется.' -ForegroundColor DarkYellow
            }
        }
    }

    Write-Host 'TShock оставлен запущенным под управлением панели управления.' -ForegroundColor Green
}



Push-Location $repoRoot
try {
    Write-Stage "Запуск отдельных vanilla-engine mobility-тестов"

    if ([string]::IsNullOrWhiteSpace($TShockRoot)) {
        $TShockRoot = Join-Path $repoRoot "vendor\TShock-1.4.6\TShockLauncher\bin\Release\net9.0"
    }
    if (-not [IO.Path]::IsPathRooted($TShockRoot)) {
        $TShockRoot = Join-Path $repoRoot $TShockRoot
    }
    if (-not (Test-Path -LiteralPath $TShockRoot -PathType Container)) {
        throw "Каталог TShock не найден: $TShockRoot"
    }
    $TShockRoot = (Resolve-Path -LiteralPath $TShockRoot).Path

    $clientConfig = Find-PluginConfig -ExplicitPath $PluginConfigPath -Root $TShockRoot
    Write-Host "TShock root:   $TShockRoot"
    Write-Host "Plugin config: $($clientConfig.ConfigPath)"
    Write-Host "Режим тестирования не пересобирает и не заменяет DLL."

    Invoke-VanillaMobilityTestsThroughPanel -ServerRoot $TShockRoot -PluginConfigPath $clientConfig.ConfigPath -TimeoutMinutes $MobilityTimeoutMinutes
    Write-Host ""
    Write-Host "Mobility-тесты завершены." -ForegroundColor Green
}
finally {
    Pop-Location
}

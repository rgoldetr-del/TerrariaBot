[CmdletBinding()]
param(
    [string]$TShockRoot = $env:TSHOCK_ROOT,
    [string]$PluginConfigPath,
    [string]$TShockApiDll,
    [string]$TerrariaServerDll,
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Release",
    [switch]$SkipGitPull,
    [switch]$SkipBackup,
    [switch]$SkipMobilityTests,
    [switch]$MobilityOnly,
    [switch]$PreviewMobilityFixtures,
    [ValidateRange(1, 60)]
    [int]$MobilityTimeoutMinutes = 15
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

if ($PreviewMobilityFixtures -and ($SkipMobilityTests -or $MobilityOnly)) {
    throw "-PreviewMobilityFixtures cannot be combined with -SkipMobilityTests or -MobilityOnly."
}

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$git = Get-Command git -ErrorAction Stop
$dotnet = Get-Command dotnet -ErrorAction Stop
$timestamp = Get-Date -Format "yyyyMMdd-HHmmss"

function Write-Stage {
    param([Parameter(Mandatory = $true)][string]$Message)
    Write-Host ""
    Write-Host ("=== " + $Message + " ===") -ForegroundColor Cyan
}

function Invoke-GitChecked {
    param([Parameter(Mandatory = $true)][string[]]$Arguments)
    & $git.Source -C $repoRoot @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "git $($Arguments -join ' ') завершился с кодом $LASTEXITCODE."
    }
}

function Resolve-RequiredDll {
    param(
        [string]$ExplicitPath,
        [string]$Root,
        [string]$FileName,
        [string[]]$PreferredPaths
    )

    if (-not [string]::IsNullOrWhiteSpace($ExplicitPath)) {
        $candidate = $ExplicitPath
        if (-not [IO.Path]::IsPathRooted($candidate)) {
            $candidate = Join-Path $repoRoot $candidate
        }
        if (-not (Test-Path -LiteralPath $candidate -PathType Leaf)) {
            throw "$FileName не найден: $candidate"
        }
        $resolved = (Resolve-Path -LiteralPath $candidate).Path
        if ([IO.Path]::GetFileName($resolved) -ine $FileName) {
            throw "Ожидался файл $FileName, получен: $resolved"
        }
        return $resolved
    }

    foreach ($relativePath in $PreferredPaths) {
        $candidate = Join-Path $Root $relativePath
        if (Test-Path -LiteralPath $candidate -PathType Leaf) {
            return (Resolve-Path -LiteralPath $candidate).Path
        }
    }

    $matches = @(Get-ChildItem -LiteralPath $Root -Filter $FileName -File -Recurse -ErrorAction SilentlyContinue)
    if ($matches.Count -eq 1) {
        return $matches[0].FullName
    }
    if ($matches.Count -gt 1) {
        $found = ($matches | ForEach-Object { "  $($_.FullName)" }) -join [Environment]::NewLine
        throw ("Найдено несколько файлов " + $FileName + ". Передай точный путь параметром." + [Environment]::NewLine + $found)
    }

    throw "Не найден $FileName в '$Root'. Проверь TShockRoot или передай точный путь."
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

    $panelServerLog = Join-Path $env:TEMP 'TerrariaBot-control-server.log'
    $readyDeadline = (Get-Date).AddMinutes(10)
    $serverReady = $false
    while ((Get-Date) -lt $readyDeadline) {
        if ($serverProcess.HasExited) {
            throw "TShock PID=$($server.ProcessId) завершился до загрузки плагина."
        }
        if (Test-Path -LiteralPath $panelServerLog -PathType Leaf) {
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
        throw "Панель запустила TShock PID=$($server.ProcessId), но в логе не появился маркер готовности [TerrariaBot] tick=1. См. $panelServerLog"
    }

    if ($PreviewMobilityFixtures) {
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
                $logText = [System.IO.File]::ReadAllText($panelServerLog)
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
            $logText = [System.IO.File]::ReadAllText($panelServerLog)
            $startMatch = [regex]::Match(
                $logText,
                "\[mobility-test\]\s+command='start'\s+result='(?<result>[^']*)'"
            )
            if ($startMatch.Success) {
                $startResult = $startMatch.Groups['result'].Value
                if ($startResult -notmatch '^started 66 vanilla-engine scenarios') {
                    throw "Mobility runner отказался запускаться: $startResult"
                }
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

    Write-Host "Запущен vanilla engine run=$runId (66 сценариев). Не закрывай панель и не останавливай TShock." -ForegroundColor Green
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
                    $logText = [System.IO.File]::ReadAllText($panelServerLog)
                    $passedCount = [regex]::Matches($logText, '\[mobility-test\]\s+PASS\s+M\d{3}-').Count
                    $failedCount = [regex]::Matches($logText, '\[mobility-test\]\s+FAIL\s+M\d{3}-').Count
                }
                Write-Host "Mobility run ${runId}: PASS=$passedCount FAIL=$failedCount / 66" -ForegroundColor DarkCyan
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

        if ($results.Count -ne 66) {
            throw "Ожидалось 66 сценариев в отчёте, найдено $($results.Count). Report: $($completedReport.FullName)"
        }
        if ($failed.Count -gt 0) {
            foreach ($item in $failed) {
                Write-Host ("FAIL {0}: {1} (ticks={2}, end=({3:0.0},{4:0.0}))" -f
                    $item.Id, $item.Reason, $item.Ticks, $item.EndX, $item.EndY) -ForegroundColor Red
            }
            throw "$($failed.Count) vanilla-engine mobility scenario(s) failed. Full report: $($completedReport.FullName)"
        }

        Write-Host 'Все 66 сценариев прошли на оригинальном Terraria.Player.Update.' -ForegroundColor Green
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

if ($MobilityOnly) {
    Push-Location $repoRoot
    try {
        Write-Stage "Mobility-only: запуск тестов на уже работающем TShock"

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
        Write-Host "Режим MobilityOnly не пересобирает и не заменяет DLL; работающий сервер не останавливается."

        Invoke-VanillaMobilityTestsThroughPanel -ServerRoot $TShockRoot -PluginConfigPath $clientConfig.ConfigPath -TimeoutMinutes $MobilityTimeoutMinutes
        Write-Host ""
        Write-Host "Mobility-тесты завершены." -ForegroundColor Green
    }
    finally {
        Pop-Location
    }
    return
}

Push-Location $repoRoot
try {
    Write-Stage "1/7: обновление main"

    if (-not $SkipGitPull) {
        # Do not compare --show-toplevel with a PowerShell string: Windows PowerShell 5.1
        # can decode Git's UTF-8 path output using the active legacy code page.
        # --show-prefix is empty exactly when -C points at the repository root,
        # so this check is independent of the path's characters and encoding.
        $gitPrefix = @(& $git.Source -C $repoRoot rev-parse --show-prefix)
        if ($LASTEXITCODE -ne 0) {
            throw "Каталог проекта не является частью Git-репозитория: $repoRoot"
        }
        if (-not [string]::IsNullOrWhiteSpace(($gitPrefix -join ""))) {
            throw "Каталог проекта не является корнем Git-репозитория: $repoRoot"
        }

        $dirty = @(& $git.Source -C $repoRoot status --porcelain --untracked-files=no)
        if ($LASTEXITCODE -ne 0) {
            throw "Не удалось проверить состояние Git."
        }
        if ($dirty.Count -gt 0) {
            throw ("Есть изменённые отслеживаемые файлы. Сохрани или закоммить их перед обновлением:" + [Environment]::NewLine + ($dirty -join [Environment]::NewLine))
        }

        $branch = (& $git.Source -C $repoRoot branch --show-current)
        if ($LASTEXITCODE -ne 0) {
            throw "Не удалось определить текущую Git-ветку."
        }
        if ($branch.Trim() -ne "main") {
            Invoke-GitChecked -Arguments @("switch", "main")
        }

        Invoke-GitChecked -Arguments @("pull", "--ff-only", "origin", "main")
    }
    else {
        Write-Warning "Git pull пропущен по параметру -SkipGitPull."
    }

    $commit = (& $git.Source -C $repoRoot rev-parse --short HEAD).Trim()
    if ($LASTEXITCODE -ne 0) {
        throw "Не удалось прочитать текущий Git commit."
    }
    Write-Host "Исходники: main @ $commit"

    Write-Stage "2/7: поиск локальной сборки TShock"

    if ([string]::IsNullOrWhiteSpace($TShockRoot)) {
        $TShockRoot = Join-Path $repoRoot "vendor\TShock-1.4.6\TShockLauncher\bin\Release\net9.0"
    }
    if (-not [IO.Path]::IsPathRooted($TShockRoot)) {
        $TShockRoot = Join-Path $repoRoot $TShockRoot
    }
    if (-not (Test-Path -LiteralPath $TShockRoot -PathType Container)) {
        throw "Каталог TShock не найден: $TShockRoot. Передай -TShockRoot или задай TSHOCK_ROOT."
    }
    $TShockRoot = (Resolve-Path -LiteralPath $TShockRoot).Path

    $apiPath = Resolve-RequiredDll -ExplicitPath $TShockApiDll -Root $TShockRoot -FileName "TShockAPI.dll" -PreferredPaths @("ServerPlugins\TShockAPI.dll", "TShockAPI.dll")
    $terrariaPath = Resolve-RequiredDll -ExplicitPath $TerrariaServerDll -Root $TShockRoot -FileName "TerrariaServer.dll" -PreferredPaths @("bin\TerrariaServer.dll", "TerrariaServer.dll")

    Write-Host "TShock root:    $TShockRoot"
    Write-Host "TShockAPI:      $apiPath"
    Write-Host "TerrariaServer: $terrariaPath"

    Write-Stage "3/7: определение каталога настоящего клиента"

    $clientConfig = Find-PluginConfig -ExplicitPath $PluginConfigPath -Root $TShockRoot
    $runtimeDirectory = $clientConfig.RuntimeDirectory
    Write-Host "Plugin config:  $($clientConfig.ConfigPath)"
    Write-Host "ClientLauncher: $($clientConfig.LauncherPath)"
    Write-Host "Runtime dir:    $runtimeDirectory"
    if (-not [string]::IsNullOrWhiteSpace($clientConfig.GameDirectory)) {
        Write-Host "Game dir:       $($clientConfig.GameDirectory)"
    }

    $serverProcesses = @(Get-Process -Name "TShock.Server" -ErrorAction SilentlyContinue)
    if ($serverProcesses.Count -gt 0) {
        $panelScript = Join-Path $PSScriptRoot 'terrariabot-control-panel.ps1'
        Ensure-ControlPanelOpen -PanelScript $panelScript
        $ids = ($serverProcesses | ForEach-Object { $_.Id }) -join ", "
        Write-Host "TShock ещё работает (PID: $ids)." -ForegroundColor Yellow
        Write-Host 'Выключи переключатель TShock в панели управления. Скрипт дождётся штатного завершения и продолжит сам.' -ForegroundColor Yellow

        $shutdownDeadline = (Get-Date).AddMinutes(10)
        $lastShutdownNotice = [DateTime]::MinValue
        while ((Get-Date) -lt $shutdownDeadline) {
            $serverProcesses = @(Get-Process -Name "TShock.Server" -ErrorAction SilentlyContinue)
            if ($serverProcesses.Count -eq 0) { break }

            if (((Get-Date) - $lastShutdownNotice).TotalSeconds -ge 15) {
                $activeIds = ($serverProcesses | ForEach-Object { $_.Id }) -join ', '
                Write-Host "Ожидаю штатную остановку TShock (PID: $activeIds)..." -ForegroundColor DarkYellow
                $lastShutdownNotice = Get-Date
            }
            Start-Sleep -Seconds 2
        }

        $serverProcesses = @(Get-Process -Name "TShock.Server" -ErrorAction SilentlyContinue)
        if ($serverProcesses.Count -gt 0) {
            $activeIds = ($serverProcesses | ForEach-Object { $_.Id }) -join ', '
            throw "TShock не завершился за 10 минут (PID: $activeIds). DLL не заменялись. Останови сервер через панель и повтори скрипт."
        }
        Write-Host 'TShock штатно остановлен через панель. Продолжаю сборку.' -ForegroundColor Green
    }

    Write-Stage "4/7: сборка плагина против DLL установленного TShock"

    $pluginBuildScript = Join-Path $repoRoot "scripts\build-plugin.ps1"
    if (-not (Test-Path -LiteralPath $pluginBuildScript -PathType Leaf)) {
        throw "Не найден скрипт сборки плагина: $pluginBuildScript"
    }

    & $pluginBuildScript -TShockApiDll $apiPath -TerrariaServerDll $terrariaPath -Configuration $Configuration
    if ($LASTEXITCODE -ne 0) {
        throw "Сборка TerrariaBot завершилась с кодом $LASTEXITCODE."
    }

    Write-Stage "5/7: тесты ClientAdapter, steering и анализ vanilla API"

    $clientAdapterTestScript = Join-Path $repoRoot "scripts\test-client-adapter.ps1"
    if (-not (Test-Path -LiteralPath $clientAdapterTestScript -PathType Leaf)) {
        throw "Не найден скрипт тестов ClientAdapter: $clientAdapterTestScript"
    }
    & $clientAdapterTestScript -Configuration $Configuration
    if ($LASTEXITCODE -ne 0) {
        throw "Тесты ClientAdapter завершились с кодом $LASTEXITCODE."
    }


    $otapiPath = Join-Path $TShockRoot "bin\OTAPI.dll"
    if (-not (Test-Path -LiteralPath $otapiPath -PathType Leaf)) {
        throw "Не найден OTAPI.dll в каталоге настоящего движка: $otapiPath"
    }

    $engineApiOutput = Join-Path $repoRoot "local\tests\engine-api"
    $engineProbeScript = Join-Path $repoRoot "tests\run-engine-api-probe.ps1"
    $engineProbeArguments = @{
        ServerAssemblyPath = $otapiPath
        AdditionalSearchDirectories = @(
            (Join-Path $TShockRoot "bin"),
            (Join-Path $TShockRoot "ServerPlugins"),
            $TShockRoot
        )
    }
    $configuredClientExe = ''
    if (-not [string]::IsNullOrWhiteSpace($clientConfig.GameDirectory)) {
        $candidateClientExe = Join-Path $clientConfig.GameDirectory 'Terraria.exe'
        if (Test-Path -LiteralPath $candidateClientExe -PathType Leaf) {
            $configuredClientExe = (Resolve-Path -LiteralPath $candidateClientExe).Path
        }
    }
    if (-not [string]::IsNullOrWhiteSpace($configuredClientExe)) {
        $engineProbeArguments.ClientAssemblyPath = $configuredClientExe
    }

    & $engineProbeScript @engineProbeArguments
    if ($LASTEXITCODE -ne 0) {
        throw "Анализ API vanilla Terraria/OTAPI завершился с кодом $LASTEXITCODE."
    }

    $inspectEngineScript = Join-Path $repoRoot "tests\inspect-engine-api.ps1"
    $inspectionOutput = Join-Path $engineApiOutput "inspection.txt"
    & $inspectEngineScript -ReportDirectory $engineApiOutput *> $inspectionOutput
    if ($LASTEXITCODE -ne 0) {
        throw "Подробный IL-анализ движка завершился с кодом $LASTEXITCODE."
    }

    $clientProbeReport = Join-Path $engineApiOutput 'Terraria-1.4.6.2.json'
    if (Test-Path -LiteralPath $clientProbeReport -PathType Leaf) {
        $extractClientInputScript = Join-Path $repoRoot "tests\extract-client-input-lifecycle.ps1"
        & $extractClientInputScript
        if ($LASTEXITCODE -ne 0) {
            throw "Извлечение client-input lifecycle завершилось с кодом $LASTEXITCODE."
        }
    }
    else {
        Write-Warning "Клиентская Terraria.exe не найдена в GenuineClientGameDirectory или стандартном Steam-каталоге; пропускаю только клиентский IL-отчёт. Серверный OTAPI-анализ остаётся обязательным."
    }

    $extractMobilityScript = Join-Path $repoRoot "tests\extract-mobility-engine-context.ps1"
    & $extractMobilityScript
    if ($LASTEXITCODE -ne 0) {
        throw "Извлечение контекста движения/Tile завершилось с кодом $LASTEXITCODE."
    }

    $pluginOutput = Join-Path $repoRoot "plugin\TerrariaBot\bin\$Configuration\net9.0\TerrariaBot.dll"
    $adapterOutput = Join-Path $repoRoot "client\ClientAdapter\bin\$Configuration\net48\ClientAdapter.dll"
    foreach ($file in @($pluginOutput, $adapterOutput)) {
        if (-not (Test-Path -LiteralPath $file -PathType Leaf)) {
            throw "После сборки не найден выходной файл: $file"
        }
    }

    $serverPluginsDirectory = Join-Path $TShockRoot "ServerPlugins"
    if (Test-Path -LiteralPath $serverPluginsDirectory -PathType Container) {
        $pluginDestination = Join-Path $serverPluginsDirectory "TerrariaBot.dll"
    }
    elseif ((Split-Path -Leaf (Split-Path -Parent $apiPath)) -ieq "ServerPlugins") {
        $pluginDestination = Join-Path (Split-Path -Parent $apiPath) "TerrariaBot.dll"
    }
    else {
        throw "Не найден каталог ServerPlugins рядом с TShock: $serverPluginsDirectory"
    }

    $adapterDestination = Join-Path $runtimeDirectory "ClientAdapter.dll"

    Write-Stage "6/7: резервная копия и установка DLL"

    $samePlugin = [IO.Path]::GetFullPath($pluginOutput) -ieq [IO.Path]::GetFullPath($pluginDestination)
    $sameAdapter = [IO.Path]::GetFullPath($adapterOutput) -ieq [IO.Path]::GetFullPath($adapterDestination)

    $backupDirectory = Join-Path $repoRoot "local\deploy-backups\$timestamp"
    $filesToBackup = @()
    if (-not $SkipBackup) {
        if ((Test-Path -LiteralPath $pluginDestination -PathType Leaf) -and -not $samePlugin) {
            $filesToBackup += $pluginDestination
        }
        if ((Test-Path -LiteralPath $adapterDestination -PathType Leaf) -and -not $sameAdapter) {
            $filesToBackup += $adapterDestination
        }

        if ($filesToBackup.Count -gt 0) {
            New-Item -ItemType Directory -Path $backupDirectory -Force | Out-Null
            foreach ($oldFile in $filesToBackup) {
                Copy-Item -LiteralPath $oldFile -Destination (Join-Path $backupDirectory ([IO.Path]::GetFileName($oldFile))) -Force
            }
            Write-Host "Резервные копии: $backupDirectory"
        }
    }
    else {
        Write-Warning "Резервное копирование пропущено по параметру -SkipBackup."
    }

    if ($samePlugin) {
        Write-Host "TerrariaBot.dll уже находится в каталоге назначения; копирование не требуется."
    }
    else {
        Copy-Item -LiteralPath $pluginOutput -Destination $pluginDestination -Force
    }

    if ($sameAdapter) {
        Write-Host "ClientAdapter.dll уже находится в каталоге назначения; копирование не требуется."
    }
    else {
        Copy-Item -LiteralPath $adapterOutput -Destination $adapterDestination -Force
    }

    foreach ($file in @($pluginDestination, $adapterDestination)) {
        if (-not (Test-Path -LiteralPath $file -PathType Leaf)) {
            throw "Установка не завершена: файл назначения отсутствует: $file"
        }
    }

    Write-Stage "7/7: vanilla engine mobility tests"

    Write-Host "Git:           main @ $commit"
    Write-Host "Plugin DLL:    $pluginDestination"
    Write-Host "Adapter DLL:   $adapterDestination"
    if (-not $SkipBackup -and $filesToBackup.Count -gt 0) {
        Write-Host "Backup:        $backupDirectory"
    }

    if ($SkipMobilityTests) {
        Write-Warning "Живые 66 engine-сценариев пропущены по -SkipMobilityTests. Остальные локальные проверки завершены."
    }
    else {
        Invoke-VanillaMobilityTestsThroughPanel -ServerRoot $TShockRoot -PluginConfigPath $clientConfig.ConfigPath -TimeoutMinutes $MobilityTimeoutMinutes
    }

    Write-Host ""
    Write-Host "Все включённые этапы update/build/test/deploy завершены." -ForegroundColor Green
}
finally {
    Pop-Location
}

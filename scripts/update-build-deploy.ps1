[CmdletBinding()]
param(
    [string]$TShockRoot = $env:TSHOCK_ROOT,
    [string]$PluginConfigPath,
    [string]$TShockApiDll,
    [string]$TerrariaServerDll,
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Release",
    [switch]$SkipGitPull,
    [switch]$SkipBackup
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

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

function Get-ControlPanelProcesses {
    param([Parameter(Mandatory = $true)][string]$PanelScript)

    $panelPath = [System.IO.Path]::GetFullPath($PanelScript)
    $processes = @(Get-CimInstance -ClassName Win32_Process -Filter "Name='powershell.exe' OR Name='powershell_ise.exe' OR Name='pwsh.exe'" -ErrorAction SilentlyContinue)
    foreach ($candidate in $processes) {
        if ([string]::IsNullOrWhiteSpace([string]$candidate.CommandLine) -or
            $candidate.CommandLine.IndexOf($panelPath, [StringComparison]::OrdinalIgnoreCase) -lt 0) {
            continue
        }
        try {
            $process = Get-Process -Id ([int]$candidate.ProcessId) -ErrorAction Stop
            if (-not $process.HasExited) { $process }
        }
        catch { }
    }
}

function Close-ControlPanelForUpdate {
    param([Parameter(Mandatory = $true)][string]$PanelScript)

    $existing = @(Get-ControlPanelProcesses -PanelScript $PanelScript)
    if ($existing.Count -eq 0) { return }

    Write-Host "Найдена старая панель управления (PID: $(($existing | ForEach-Object Id) -join ', '))." -ForegroundColor Yellow
    Write-Host "После подтверждения закрытия старая панель завершится. TShock уже должен быть остановлен; сервер и мир не прерываются этим шагом." -ForegroundColor Yellow
    foreach ($process in $existing) {
        try {
            if (-not $process.CloseMainWindow()) {
                throw "Не удалось отправить запрос закрытия панели PID=$($process.Id)."
            }
        }
        catch {
            throw "Не удалось штатно закрыть старую панель PID=$($process.Id): $($_.Exception.Message)"
        }
    }

    $deadline = (Get-Date).AddMinutes(2)
    do {
        Start-Sleep -Milliseconds 500
        $remaining = @(Get-ControlPanelProcesses -PanelScript $PanelScript)
    } while ($remaining.Count -gt 0 -and (Get-Date) -lt $deadline)

    if ($remaining.Count -gt 0) {
        $ids = ($remaining | ForEach-Object Id) -join ', '
        throw "Старая панель не закрылась (PID: $ids). Подтверди её закрытие в окне TerrariaBot; DLL не заменялись."
    }
    Write-Host "Старая панель закрыта. После установки будет запущена актуальная версия интерфейса." -ForegroundColor Green
}

function Start-ControlPanelAfterUpdate {
    param([Parameter(Mandatory = $true)][string]$PanelScript)

    $existing = @(Get-ControlPanelProcesses -PanelScript $PanelScript)
    if ($existing.Count -gt 0) {
        Write-Host "Актуальная панель уже запущена (PID=$($existing[0].Id))." -ForegroundColor Green
        return
    }

    $panelPath = [System.IO.Path]::GetFullPath($PanelScript)
    $windowsPowerShell = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
    if (-not (Test-Path -LiteralPath $windowsPowerShell -PathType Leaf)) {
        throw "Не найден Windows PowerShell 5.1 для запуска панели: $windowsPowerShell"
    }
    $arguments = '-NoLogo -NoProfile -STA -ExecutionPolicy Bypass -WindowStyle Hidden -File "' + $panelPath.Replace('"', '\"') + '"'
    Start-Process -FilePath $windowsPowerShell -ArgumentList $arguments
    Write-Host "Запущена новая панель управления из обновлённого скрипта." -ForegroundColor Green
}

Push-Location $repoRoot
try {
    Write-Stage "1/6: обновление main"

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

    Write-Stage "2/6: поиск локальной сборки TShock"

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

    Write-Stage "3/6: определение каталога настоящего клиента"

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

    # A WinForms panel keeps its PowerShell script loaded in memory. Replacing the
    # script on disk cannot update that running UI, so close it after TShock has
    # stopped and relaunch it from the freshly updated script after deployment.
    $panelScript = Join-Path $PSScriptRoot 'terrariabot-control-panel.ps1'
    Close-ControlPanelForUpdate -PanelScript $panelScript

    Write-Stage "4/6: сборка плагина против DLL установленного TShock"

    $pluginBuildScript = Join-Path $repoRoot "scripts\build-plugin.ps1"
    if (-not (Test-Path -LiteralPath $pluginBuildScript -PathType Leaf)) {
        throw "Не найден скрипт сборки плагина: $pluginBuildScript"
    }

    & $pluginBuildScript -TShockApiDll $apiPath -TerrariaServerDll $terrariaPath -Configuration $Configuration
    if ($LASTEXITCODE -ne 0) {
        throw "Сборка TerrariaBot завершилась с кодом $LASTEXITCODE."
    }

    Write-Stage "5/6: сборка ClientAdapter"

    $clientAdapterProject = Join-Path $repoRoot "client\ClientAdapter\ClientAdapter.csproj"
    if (-not (Test-Path -LiteralPath $clientAdapterProject -PathType Leaf)) {
        throw "Не найден проект ClientAdapter: $clientAdapterProject"
    }

    & $dotnet.Source build $clientAdapterProject --configuration $Configuration
    if ($LASTEXITCODE -ne 0) {
        throw "Сборка ClientAdapter завершилась с кодом $LASTEXITCODE."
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

    Write-Stage "6/6: резервная копия и установка DLL"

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

    Write-Host ""
    Write-Host "Git:           main @ $commit"
    Write-Host "Plugin DLL:    $pluginDestination"
    Write-Host "Adapter DLL:   $adapterDestination"
    if (-not $SkipBackup -and $filesToBackup.Count -gt 0) {
        Write-Host "Backup:        $backupDirectory"
    }

    Write-Host ""
    Write-Host "Обновление, сборка и установка завершены." -ForegroundColor Green
    Write-Host "Игровые тесты не запускались. Для них используй scripts\run-bot-mobility-tests.ps1." -ForegroundColor DarkCyan
    Start-ControlPanelAfterUpdate -PanelScript $panelScript
}
finally {
    Pop-Location
}

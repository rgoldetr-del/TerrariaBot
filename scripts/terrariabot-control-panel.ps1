#requires -Version 5.1
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing

$script:ProjectRoot = Split-Path -Parent $PSScriptRoot
$script:ServerRoot = Join-Path $script:ProjectRoot 'vendor\TShock-1.4.6\TShockLauncher\bin\Release\net9.0'
$script:ServerExe = Join-Path $script:ServerRoot 'TShock.Server.exe'
$script:WorldFile = Join-Path $script:ServerRoot 'worlds\TerrariaBotTest.wld'
$script:PluginDll = Join-Path $script:ServerRoot 'ServerPlugins\TerrariaBot.dll'
$script:BotClientDll = Join-Path $script:ProjectRoot 'client\BotClient\bin\Release\net9.0\BotClient.dll'
$script:GameCopy = Join-Path $script:ProjectRoot 'local\Terraria1462Bot'
$script:AdapterConfig = Join-Path $script:ProjectRoot 'local\adapter-bot.json'
$script:ClientLauncher = Join-Path $script:ProjectRoot 'client\ClientLauncher\bin\Release\net48\ClientLauncher.exe'
$script:LlamaExe = Join-Path $script:ProjectRoot 'vendor\llama.cpp\cuda\llama-server.exe'
$script:LlamaModel = Join-Path $script:ProjectRoot 'models\qwen2.5-3b-instruct-q4_k_m.gguf'
$script:ServerLogPath = Join-Path $env:TEMP 'TerrariaBot-control-server.log'
$script:LlmLogPath = Join-Path $env:TEMP 'TerrariaBot-control-llm.log'
$script:PanelLogPath = Join-Path $env:TEMP 'TerrariaBot-control-panel.log'
$script:PanelSessionId = [guid]::NewGuid().ToString('N')
$script:ProcessLogSinkAvailable = $false

$script:ServerProcess = $null
$script:ExternalServerProcess = $null
$script:ExternalServerVerified = $false
$script:LlmProcess = $null
$script:ClientProcess = $null
$script:GameProcess = $null
$script:LauncherLogPosition = [long]0
$script:BotName = $null
$script:BotPending = $false
$script:BotPendingAt = [DateTime]::MinValue
$script:StopBotWhenStarted = $false
$script:ServerReady = $false
$script:Closing = $false
$script:MuteToggleEvents = $false
$script:ExternalLlm = $false
$script:ServerLogPosition = [long]0
$script:LlmLogPosition = [long]0
$script:Utf8NoBom = New-Object System.Text.UTF8Encoding($false)

function Write-PanelDiagnostic {
    param([string]$Message)
    try {
        $stamp = Get-Date -Format 'yyyy-MM-ddTHH:mm:ss.fff'
        [System.IO.File]::AppendAllText($script:PanelLogPath, "[$stamp][$($script:PanelSessionId)] $Message" + [Environment]::NewLine, $script:Utf8NoBom)
    } catch { }
}

$processLogSinkPath = Join-Path $PSScriptRoot 'TerrariaBotProcessLogSink.cs'
try {
    if (-not ('TerrariaBotProcessLogSink' -as [type])) {
        Add-Type -Path $processLogSinkPath -ErrorAction Stop
    }
    $script:ProcessLogSinkAvailable = $true
}
catch {
    Write-PanelDiagnostic ("PROCESS LOG SINK COMPILE ERROR: " + $_.Exception.ToString())
}

function Invoke-PanelSafely {
    param([string]$Operation, [scriptblock]$Action)
    try { & $Action }
    catch {
        Write-PanelDiagnostic ("EVENT ERROR [" + $Operation + "]: " + $_.Exception.ToString())
        try { Add-PanelLog ("Ошибка обработчика " + $Operation + ": " + $_.Exception.Message) } catch { }
        try {
            [System.Windows.Forms.MessageBox]::Show(
                $script:Form,
                "Ошибка в панели (" + $Operation + "). Подробности: " + $script:PanelLogPath,
                'Ошибка TerrariaBot',
                [System.Windows.Forms.MessageBoxButtons]::OK,
                [System.Windows.Forms.MessageBoxIcon]::Error
            ) | Out-Null
        } catch { }
    }
}

function Add-PanelLog {
    param([string]$Message)
    if ([string]::IsNullOrWhiteSpace($Message)) { return }
    $stamp = Get-Date -Format 'HH:mm:ss'
    $line = "[$stamp] $Message"
    Write-PanelDiagnostic $Message
    try {
        if ($script:LogBox -and -not $script:LogBox.IsDisposed) {
            $script:LogBox.AppendText($line + [Environment]::NewLine)
            $script:LogBox.SelectionStart = $script:LogBox.TextLength
            $script:LogBox.ScrollToCaret()
            $lines = $script:LogBox.Lines
            if ($lines.Length -gt 1200) {
                $script:LogBox.Lines = $lines[($lines.Length - 900)..($lines.Length - 1)]
            }
        }
    }
    catch {
        Write-PanelDiagnostic ("LOG UI ERROR: " + $_.Exception.ToString())
    }
}

function Set-CheckState {
    param($Control, [bool]$Value)
    $script:MuteToggleEvents = $true
    try { $Control.Checked = $Value }
    finally { $script:MuteToggleEvents = $false }
}

function Set-ToggleVisual {
    param($Control, [string]$Caption, [ValidateSet('Off', 'Starting', 'On')][string]$State)
    switch ($State) {
        'On' {
            Set-CheckState $Control $true
            $Control.Text = "$Caption`r`nЗАПУЩЕНО"
            $Control.BackColor = [System.Drawing.Color]::PaleGreen
            $Control.ForeColor = [System.Drawing.Color]::DarkGreen
        }
        'Starting' {
            Set-CheckState $Control $true
            $Control.Text = "$Caption`r`nЗАПУСК..."
            $Control.BackColor = [System.Drawing.Color]::LightGoldenrodYellow
            $Control.ForeColor = [System.Drawing.Color]::DarkGoldenrod
        }
        default {
            Set-CheckState $Control $false
            $Control.Text = "$Caption`r`nОСТАНОВЛЕНО"
            $Control.BackColor = [System.Drawing.Color]::Gainsboro
            $Control.ForeColor = [System.Drawing.Color]::DimGray
        }
    }
    $Control.FlatAppearance.BorderColor = [System.Drawing.Color]::Gray
}

function Test-ProcessRunning {
    param($Process)
    if ($null -eq $Process) { return $false }
    try { return -not $Process.HasExited } catch { return $false }
}

function Attach-GameProcess {
    param([int]$ProcessId)
    if ($ProcessId -le 0) { return $false }
    try {
        $candidate = [System.Diagnostics.Process]::GetProcessById($ProcessId)
        $expectedPath = [System.IO.Path]::GetFullPath((Join-Path $script:GameCopy 'ClientLauncher.exe'))
        $actualPath = [System.IO.Path]::GetFullPath($candidate.MainModule.FileName)
        if (-not [string]::Equals($actualPath, $expectedPath, [StringComparison]::OrdinalIgnoreCase)) {
            $candidate.Dispose()
            return $false
        }
        if ($script:GameProcess) { $script:GameProcess.Dispose() }
        $script:GameProcess = $candidate
        Add-PanelLog "Game window process detected, PID=$ProcessId."
        return $true
    }
    catch { return $false }
}

function Update-GameProcessFromPidFile {
    if (Test-ProcessRunning $script:GameProcess) { return }
    $pidPath = $script:AdapterConfig + '.game.pid'
    if (-not (Test-Path -LiteralPath $pidPath -PathType Leaf)) { return }
    try {
        $pidText = (Get-Content -LiteralPath $pidPath -Raw -ErrorAction Stop).Trim()
        $processId = 0
        if ([int]::TryParse($pidText, [ref]$processId)) {
            [void](Attach-GameProcess $processId)
        }
    }
    catch { }
}

function Quote-ProcessArgument {
    param([string]$Value)
    return '"' + $Value.Replace('"', '\"') + '"'
}

function Start-CapturedProcess {
    param(
        [string]$FilePath,
        [string]$Arguments,
        [string]$WorkingDirectory,
        [string]$LogPath,
        [switch]$RedirectInput
    )
    if (Test-Path -LiteralPath $LogPath) { Remove-Item -LiteralPath $LogPath -Force }
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $FilePath
    $psi.Arguments = $Arguments
    $psi.WorkingDirectory = $WorkingDirectory
    $psi.UseShellExecute = $false
    $psi.CreateNoWindow = $true
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.RedirectStandardInput = [bool]$RedirectInput

    $process = New-Object System.Diagnostics.Process
    $process.StartInfo = $psi
    if ($script:ProcessLogSinkAvailable) {
        $process.add_OutputDataReceived([TerrariaBotProcessLogSink]::CreateHandler($LogPath, ''))
        $process.add_ErrorDataReceived([TerrariaBotProcessLogSink]::CreateHandler($LogPath, '[stderr] '))
    }
    else {
        $logPathForOutput = $LogPath
        $encodingForOutput = New-Object System.Text.UTF8Encoding($false)
        $outHandler = {
            param($sender, $eventArgs)
            if (-not [string]::IsNullOrEmpty($eventArgs.Data)) {
                try { [System.IO.File]::AppendAllText($logPathForOutput, $eventArgs.Data + [Environment]::NewLine, $encodingForOutput) } catch { }
            }
        }.GetNewClosure()
        $errHandler = {
            param($sender, $eventArgs)
            if (-not [string]::IsNullOrEmpty($eventArgs.Data)) {
                try { [System.IO.File]::AppendAllText($logPathForOutput, '[stderr] ' + $eventArgs.Data + [Environment]::NewLine, $encodingForOutput) } catch { }
            }
        }.GetNewClosure()
        $process.add_OutputDataReceived($outHandler)
        $process.add_ErrorDataReceived($errHandler)
    }
    if (-not $process.Start()) { throw "Failed to start process: $FilePath" }
    Write-PanelDiagnostic "PROCESS STARTED: $([System.IO.Path]::GetFileName($FilePath)) PID=$($process.Id)"
    try { $process.BeginOutputReadLine() } catch { Write-PanelDiagnostic ("STDOUT READ START ERROR: " + $_.Exception.ToString()) }
    try { $process.BeginErrorReadLine() } catch { Write-PanelDiagnostic ("STDERR READ START ERROR: " + $_.Exception.ToString()) }
    return ,$process
}

function Read-NewLogLines {
    param([string]$Path, [ref]$Position, [string]$Prefix)
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { return }
    $stream = $null
    $reader = $null
    try {
        $stream = [System.IO.File]::Open($Path, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, [System.IO.FileShare]::ReadWrite)
        if ($Position.Value -gt $stream.Length) { $Position.Value = 0 }
        [void]$stream.Seek($Position.Value, [System.IO.SeekOrigin]::Begin)
        $reader = [System.IO.StreamReader]::new($stream, [System.Text.Encoding]::UTF8, $true)
        while ($null -ne ($line = $reader.ReadLine())) {
            if ($line.Length -eq 0) { continue }
            Add-PanelLog "$Prefix $line"
            if ($Prefix -eq '[ClientLauncher]') {
                $childMatch = [regex]::Match($line, 'game_directory_launcher_started pid=(\d+)')
                if ($childMatch.Success) {
                    $childPid = [int]$childMatch.Groups[1].Value
                    if (-not (Attach-GameProcess $childPid)) {
                        Add-PanelLog "Could not attach to game process PID=$childPid."
                    }
                }
            }
            if ($Prefix -eq '[TShock]') {
                if ($line -match '\[TerrariaBot\]\s*tick=1\b') {
                    $script:ServerReady = $true
                }
                $nameMatch = [regex]::Match($line, "\[bot\]\s+process started name='([^']+)'")
                if ($nameMatch.Success) {
                    $script:BotName = $nameMatch.Groups[1].Value
                    $script:BotPending = $false
                    Add-PanelLog "BotClient process started for $($script:BotName)"
                    if ($script:StopBotWhenStarted) {
                        [void](Send-ServerCommand ("bot remove " + $script:BotName))
                        $script:StopBotWhenStarted = $false
                        $script:BotName = $null
                        Add-PanelLog 'Bot stop was queued while bot creation was in progress.'
                    }
                }
                if ($line -match '\[bot\]\s+process start failed') {
                    $script:BotPending = $false
                    $script:StopBotWhenStarted = $false
                    Set-CheckState $script:BotCheck $false
                }
                $bodyExit = [regex]::Match($line, "\[body\]\s+BotClient process for '([^']+)' exited")
                if ($bodyExit.Success -and $script:BotName -and
                    [string]::Equals($bodyExit.Groups[1].Value, $script:BotName, [StringComparison]::OrdinalIgnoreCase)) {
                    Add-PanelLog "BotClient process exited for $($script:BotName)."
                    $script:BotName = $null
                    Set-CheckState $script:BotCheck $false
                }
            }
        }
        $Position.Value = $stream.Position
    }
    catch {
        # The writer may briefly hold the file while flushing a line.
    }
    finally {
        if ($reader) { $reader.Dispose() }
        elseif ($stream) { $stream.Dispose() }
    }
}

function Send-ServerCommand {
    param([string]$Command)
    if (-not (Test-ProcessRunning $script:ServerProcess)) {
        Add-PanelLog 'Команда не отправлена: TShock не запущен этой панелью.'
        return $false
    }
    try {
        $script:ServerProcess.StandardInput.WriteLine($Command)
        $script:ServerProcess.StandardInput.Flush()
        Add-PanelLog "> $Command"
        return $true
    }
    catch {
        Add-PanelLog "Не удалось отправить команду серверу: $($_.Exception.Message)"
        return $false
    }
}

function Get-ExternalTShockProcess {
    if (Test-ProcessRunning $script:ServerProcess) { return $null }
    if (Test-ProcessRunning $script:ExternalServerProcess) { return $script:ExternalServerProcess }
    $script:ExternalServerProcess = $null
    $script:ExternalServerVerified = $false

    try {
        $expectedPath = [System.IO.Path]::GetFullPath($script:ServerExe)
        $candidates = Get-CimInstance -ClassName Win32_Process -Filter "Name='TShock.Server.exe'" -ErrorAction Stop
        foreach ($candidate in $candidates) {
            $candidatePath = [string]$candidate.ExecutablePath
            $commandLine = [string]$candidate.CommandLine
            $pathMatches = $candidatePath -and [string]::Equals(
                [System.IO.Path]::GetFullPath($candidatePath),
                $expectedPath,
                [StringComparison]::OrdinalIgnoreCase)
            $argsMatch = $commandLine -match '-port\s+7777' -and $commandLine -match 'TerrariaBotTest\.wld'
            if ($pathMatches -and $argsMatch) {
                $script:ExternalServerProcess = [System.Diagnostics.Process]::GetProcessById([int]$candidate.ProcessId)
                $script:ExternalServerVerified = $true
                Add-PanelLog "Найден TShock этого проекта из предыдущего запуска панели, PID=$($candidate.ProcessId). Управление остановкой восстановлено."
                return $script:ExternalServerProcess
            }
        }
    } catch {
        Add-PanelLog "Не удалось проверить процесс TShock через CIM: $($_.Exception.Message)"
    }

    try {
        $found = Get-Process -Name 'TShock.Server' -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($found) {
            $script:ExternalServerProcess = $found
            $script:ExternalServerVerified = $false
            Add-PanelLog "Найден TShock PID=$($found.Id), но путь и параметры процесса не подтверждены. Его остановка заблокирована."
            return $found
        }
    } catch { }
    return $null
}

function Start-TShock {
    if (Test-ProcessRunning $script:ServerProcess) { return }
    $external = Get-ExternalTShockProcess
    if ($external) {
        $caption = if ($script:ExternalServerVerified) { 'TShock · ПОДХВАЧЕН' } else { 'TShock · НЕ ПРОВЕРЕН' }
        Set-ToggleVisual $script:TShockCheck $caption 'On'
        return
    }
    $missing = @()
    foreach ($item in @(
        @{ Path = $script:ServerExe; Name = 'TShock.Server.exe' },
        @{ Path = $script:WorldFile; Name = 'TerrariaBotTest.wld' },
        @{ Path = $script:PluginDll; Name = 'ServerPlugins\TerrariaBot.dll' },
        @{ Path = $script:BotClientDll; Name = 'client\BotClient\bin\Release\net9.0\BotClient.dll' }
    )) {
        if (-not (Test-Path -LiteralPath $item.Path -PathType Leaf)) { $missing += $item.Name }
    }
    if ($missing.Count -gt 0) {
        Add-PanelLog ('Не найдены файлы: ' + ($missing -join ', '))
        Add-PanelLog 'Сначала собери/разверни плагин и BotClient согласно docs\RUNBOOK.md.'
        Set-CheckState $script:TShockCheck $false
        return
    }
    try {
        $script:ServerLogPosition = 0
        $script:ServerReady = $false
        $script:BotName = $null
        $script:ServerProcess = Start-CapturedProcess -FilePath $script:ServerExe -Arguments '-world worlds\TerrariaBotTest.wld -port 7777 -maxplayers 8 -forceupdate' -WorkingDirectory $script:ServerRoot -LogPath $script:ServerLogPath -RedirectInput
        Add-PanelLog "TShock запущен, PID=$($script:ServerProcess.Id). Ожидаю загрузку мира и TerrariaBot."
    }
    catch {
        Add-PanelLog "Ошибка запуска TShock: $($_.Exception.Message)"
        Set-CheckState $script:TShockCheck $false
    }
}

function Stop-Bot {
    if (-not (Test-ProcessRunning $script:ServerProcess)) {
        $script:BotPending = $false
        $script:BotName = $null
        $script:StopBotWhenStarted = $false
        return
    }
    if ($script:BotName) {
        [void](Send-ServerCommand ("bot remove " + $script:BotName))
        $script:BotName = $null
        $script:BotPending = $false
        $script:StopBotWhenStarted = $false
    }
    elseif ($script:BotPending) {
        $script:StopBotWhenStarted = $true
        Add-PanelLog 'Запрос остановки сохранён: после создания бот будет удалён.'
    }
    else {
        Add-PanelLog 'Нет активного бота для остановки.'
    }
}

function Start-Bot {
    if (-not (Test-ProcessRunning $script:ServerProcess)) {
        Add-PanelLog 'Сначала включи TShock.'
        Set-CheckState $script:BotCheck $false
        return
    }
    if (-not $script:ServerReady) {
        Add-PanelLog 'TShock ещё загружает мир или плагин. Дождись статуса «готов» и включи бота.'
        Set-CheckState $script:BotCheck $false
        return
    }
    if ($script:BotPending -or $script:BotName) { return }
    $script:BotPending = $true
    $script:BotPendingAt = Get-Date
    $script:StopBotWhenStarted = $false
    [void](Send-ServerCommand 'bot add')
    Add-PanelLog 'Запрошено создание одного бота. Жду подтверждение от BotClient.'
}

function Stop-TShock {
    if (Test-ProcessRunning $script:ExternalServerProcess) {
        if (-not $script:ExternalServerVerified) {
            Add-PanelLog 'Не останавливаю TShock: процесс не совпал одновременно с путём и параметрами этого проекта.'
            return $false
        }

        $choice = [System.Windows.Forms.MessageBox]::Show(
            $script:Form,
            "TShock PID $($script:ExternalServerProcess.Id) запущен предыдущей сессией панели, но канал консоли уже потерян.`r`n`r`nНельзя отправить штатную команду exit. Принудительная остановка может потерять изменения мира после последнего автосохранения.`r`n`r`nОстановить именно этот проверенный процесс?",
            'Подтвердить остановку TShock',
            [System.Windows.Forms.MessageBoxButtons]::YesNo,
            [System.Windows.Forms.MessageBoxIcon]::Warning
        )
        if ($choice -ne [System.Windows.Forms.DialogResult]::Yes) {
            Add-PanelLog 'Остановка TShock отменена; процесс продолжает работать.'
            return $false
        }

        try {
            $processId = $script:ExternalServerProcess.Id
            $script:ExternalServerProcess.Kill()
            if (-not $script:ExternalServerProcess.WaitForExit(10000)) {
                Add-PanelLog "TShock PID=$processId не завершился после запроса остановки."
                return $false
            }
            Add-PanelLog "TShock PID=$processId остановлен. Последние изменения после автосохранения могли не сохраниться."
            try { $script:ExternalServerProcess.Dispose() } catch { }
            $script:ExternalServerProcess = $null
            $script:ExternalServerVerified = $false
            $script:ServerReady = $false
            $script:BotName = $null
            $script:BotPending = $false
            $script:StopBotWhenStarted = $false
            return $true
        }
        catch {
            Add-PanelLog "Не удалось остановить подхваченный TShock: $($_.Exception.Message)"
            return $false
        }
    }
    if (-not (Test-ProcessRunning $script:ServerProcess)) {
        $script:ServerProcess = $null
        $script:ServerReady = $false
        return $true
    }
    try {
        Add-PanelLog 'Отправляю exit для штатного сохранения мира...'
        $script:ServerProcess.StandardInput.WriteLine('exit')
        $script:ServerProcess.StandardInput.Flush()
        if (-not $script:ServerProcess.WaitForExit(15000)) {
            Add-PanelLog 'TShock пока не завершился. Не завершаю процесс принудительно, чтобы не повредить мир.'
            return $false
        }
        Add-PanelLog 'TShock штатно завершился.'
        $script:ServerProcess.Dispose()
        $script:ServerProcess = $null
        $script:ServerReady = $false
        return $true
    }
    catch {
        Add-PanelLog "Ошибка остановки TShock: $($_.Exception.Message)"
        return $false
    }
}

function Test-LlmHealth {
    $request = $null
    $response = $null
    try {
        $request = [System.Net.HttpWebRequest]::Create('http://127.0.0.1:8080/health')
        $request.Method = 'GET'
        $request.Timeout = 350
        $request.ReadWriteTimeout = 350
        $response = $request.GetResponse()
        return ([int]$response.StatusCode -ge 200 -and [int]$response.StatusCode -lt 300)
    }
    catch { return $false }
    finally { if ($response) { $response.Close() } }
}

function Find-ProjectLlmProcess {
    try {
        $expectedPath = [System.IO.Path]::GetFullPath($script:LlamaExe)
        $candidates = Get-CimInstance -ClassName Win32_Process -Filter "Name='llama-server.exe'" -ErrorAction Stop
        foreach ($candidate in $candidates) {
            $candidatePath = [string]$candidate.ExecutablePath
            $commandLine = [string]$candidate.CommandLine
            if (-not $candidatePath -or -not $commandLine) { continue }
            if (-not [string]::Equals(
                [System.IO.Path]::GetFullPath($candidatePath),
                $expectedPath,
                [StringComparison]::OrdinalIgnoreCase)) { continue }
            if ($commandLine -notmatch '--port\s+"?8080"?(\s|$)' -or
                $commandLine.IndexOf([System.IO.Path]::GetFileName($script:LlamaModel), [StringComparison]::OrdinalIgnoreCase) -lt 0) { continue }
            return [System.Diagnostics.Process]::GetProcessById([int]$candidate.ProcessId)
        }
    } catch {
        Add-PanelLog "Не удалось определить PID llama-server: $($_.Exception.Message)"
    }
    return $null
}

function Start-Llm {
    if (Test-ProcessRunning $script:LlmProcess) { return }
    if (Test-LlmHealth) {
        $adopted = Find-ProjectLlmProcess
        if ($adopted) {
            $script:LlmProcess = $adopted
            $script:ExternalLlm = $false
            Add-PanelLog "Подхватил LLM этого проекта из предыдущего запуска панели, PID=$($adopted.Id)."
        }
        else {
            $script:ExternalLlm = $true
            Add-PanelLog 'На 127.0.0.1:8080 отвечает LLM, но процесс не совпадает с exe и моделью этого проекта. Не буду останавливать неизвестный процесс.'
        }
        return
    }
    $script:ExternalLlm = $false
    if (-not (Test-Path -LiteralPath $script:LlamaExe -PathType Leaf)) {
        Add-PanelLog "Не найден llama-server.exe: $($script:LlamaExe)"
        Set-CheckState $script:LlmCheck $false
        return
    }
    if (-not (Test-Path -LiteralPath $script:LlamaModel -PathType Leaf)) {
        Add-PanelLog "Не найдена модель Qwen: $($script:LlamaModel)"
        Set-CheckState $script:LlmCheck $false
        return
    }
    try {
        $argsList = @('-m', $script:LlamaModel, '--host', '127.0.0.1', '--port', '8080', '-c', '4096')
        $gpuFree = 0
        $nvidia = Get-Command 'nvidia-smi' -ErrorAction SilentlyContinue
        if ($nvidia) {
            $raw = & $nvidia.Source '--query-gpu=memory.free' '--format=csv,noheader,nounits' 2>$null | Select-Object -First 1
            [void][int]::TryParse(([string]$raw).Trim(), [ref]$gpuFree)
        }
        if ($gpuFree -ge 2500) {
            $argsList += @('-ngl', '99', '--cache-type-k', 'q8_0', '--cache-type-v', 'q8_0', '-fa', 'on')
            Add-PanelLog "Свободно VRAM: $gpuFree MiB. Запускаю LLM с CUDA offload."
        }
        else {
            $argsList += @('-ngl', '0')
            Add-PanelLog "Свободно VRAM: $gpuFree MiB (или nvidia-smi недоступен). Запускаю LLM на CPU, чтобы не перегружать видеопамять."
        }
        $arguments = ($argsList | ForEach-Object { Quote-ProcessArgument ([string]$_) }) -join ' '
        $script:LlmLogPosition = 0
        $script:LlmProcess = Start-CapturedProcess -FilePath $script:LlamaExe -Arguments $arguments -WorkingDirectory $script:ProjectRoot -LogPath $script:LlmLogPath
        Add-PanelLog "LLM запускается, PID=$($script:LlmProcess.Id). Готовность проверяется по /health."
    }
    catch {
        Add-PanelLog "Ошибка запуска LLM: $($_.Exception.Message)"
        Set-CheckState $script:LlmCheck $false
    }
}

function Stop-Llm {
    if (-not (Test-ProcessRunning $script:LlmProcess)) {
        $adopted = Find-ProjectLlmProcess
        if ($adopted) {
            $script:LlmProcess = $adopted
            $script:ExternalLlm = $false
            Add-PanelLog "Подхватил LLM этого проекта для остановки, PID=$($adopted.Id)."
        }
        elseif (Test-LlmHealth) {
            $script:ExternalLlm = $true
            Add-PanelLog 'LLM отвечает на порту 8080, но exe/модель не совпали с настройками проекта. Не останавливаю неизвестный процесс.'
            return $false
        }
    }

    if (Test-ProcessRunning $script:LlmProcess) {
        try {
            $processId = $script:LlmProcess.Id
            $script:LlmProcess.Kill()
            if (-not $script:LlmProcess.WaitForExit(7000)) {
                Add-PanelLog "LLM PID=$processId не завершилась после запроса остановки."
                return $false
            }
            Add-PanelLog "LLM остановлена (PID=$processId)."
        } catch {
            Add-PanelLog "Не удалось остановить LLM: $($_.Exception.Message)"
            return $false
        }
        try { $script:LlmProcess.Dispose() } catch { }
    }
    $script:LlmProcess = $null
    $script:ExternalLlm = $false
    return $true
}

function Start-GameClient {
    if (Test-ProcessRunning $script:ClientProcess) { return }
    foreach ($item in @(
        @{ Path = (Join-Path $script:GameCopy 'Terraria.exe'); Name = 'local\Terraria1462Bot\Terraria.exe' },
        @{ Path = $script:AdapterConfig; Name = 'local\adapter-bot.json' },
        @{ Path = $script:ClientLauncher; Name = 'ClientLauncher.exe (сборка)' }
    )) {
        if (-not (Test-Path -LiteralPath $item.Path -PathType Leaf)) {
            Add-PanelLog "Не найден файл $($item.Name): $($item.Path)"
            Set-CheckState $script:ClientCheck $false
            return
        }
    }
    $width = [int]$script:WidthInput.Value
    $height = [int]$script:HeightInput.Value
    $script:GameProcess = $null
    $script:LauncherLogPosition = 0
    $pidFile = $script:AdapterConfig + '.game.pid'
    if (Test-Path -LiteralPath $pidFile) { Remove-Item -LiteralPath $pidFile -Force -ErrorAction SilentlyContinue }
    $launcherLog = $script:AdapterConfig + '.launcher.log'
    if (Test-Path -LiteralPath $launcherLog) {
        Remove-Item -LiteralPath $launcherLog -Force -ErrorAction SilentlyContinue
    }
    $argsList = @('--game', $script:GameCopy, '--config', $script:AdapterConfig, '--windowed', '--window-width', "$width", '--window-height', "$height")
    $arguments = ($argsList | ForEach-Object { Quote-ProcessArgument ([string]$_) }) -join ' '
    try {
        $psi = New-Object System.Diagnostics.ProcessStartInfo
        $psi.FileName = $script:ClientLauncher
        $psi.Arguments = $arguments
        $psi.WorkingDirectory = $script:ProjectRoot
        $psi.UseShellExecute = $false
        $psi.CreateNoWindow = $true
        $script:ClientProcess = New-Object System.Diagnostics.Process
        $script:ClientProcess.StartInfo = $psi
        [void]$script:ClientProcess.Start()
        Add-PanelLog "Открываю Terraria в оконном режиме $width x $height, PID=$($script:ClientProcess.Id)."
        Add-PanelLog 'Настройки Fullscreen/WindowMaximized временно меняются только на время работы клиента.'
    }
    catch {
        Add-PanelLog "Ошибка запуска клиента: $($_.Exception.Message)"
        Set-CheckState $script:ClientCheck $false
    }
}

function Stop-GameClient {
    # The launcher stays alive while its staged child hosts the real Terraria game.
    # Read the PID once here as well, in case the user disables the toggle before
    # the next one-second UI timer tick.
    if (-not (Test-ProcessRunning $script:GameProcess)) {
        for ($attempt = 0; $attempt -lt 12 -and (Test-ProcessRunning $script:ClientProcess); $attempt++) {
            Update-GameProcessFromPidFile
            if (Test-ProcessRunning $script:GameProcess) { break }
            Start-Sleep -Milliseconds 250
        }
    }

    if (Test-ProcessRunning $script:GameProcess) {
        try {
            [void]$script:GameProcess.CloseMainWindow()
            if (-not $script:GameProcess.WaitForExit(7000)) {
                Add-PanelLog 'Окно Terraria не закрылось штатно; завершаю только игровой процесс.'
                $script:GameProcess.Kill()
                [void]$script:GameProcess.WaitForExit(3000)
            }
            Add-PanelLog 'Игровой процесс Terraria закрыт.'
        }
        catch { Add-PanelLog "Ошибка закрытия игрового процесса: $($_.Exception.Message)" }
        try { $script:GameProcess.Dispose() } catch { }
    }
    $script:GameProcess = $null

    if (Test-ProcessRunning $script:ClientProcess) {
        try {
            if (-not $script:ClientProcess.WaitForExit(5000)) {
                [void]$script:ClientProcess.CloseMainWindow()
                if (-not $script:ClientProcess.WaitForExit(2000)) {
                    Add-PanelLog 'Завершаю оставшийся процесс ClientLauncher.'
                    $script:ClientProcess.Kill()
                    [void]$script:ClientProcess.WaitForExit(3000)
                }
            }
        }
        catch { Add-PanelLog "Ошибка закрытия ClientLauncher: $($_.Exception.Message)" }
    }
    if ($script:ClientProcess) {
        try { $script:ClientProcess.Dispose() } catch { }
    }
    $script:ClientProcess = $null
    Add-PanelLog 'Окно клиента Terraria остановлено.'
}

function Stop-AllComponents {
    if ($script:BotCheck.Checked -or $script:BotPending -or $script:BotName) { Stop-Bot }
    Stop-GameClient
    if (-not (Stop-Llm)) { return $false }
    if (-not (Stop-TShock)) { return $false }
    Set-CheckState $script:BotCheck $false
    Set-CheckState $script:ClientCheck $false
    Set-CheckState $script:LlmCheck $false
    if (-not (Test-ProcessRunning $script:ExternalServerProcess)) {
        Set-CheckState $script:TShockCheck $false
    }
    return $true
}

$script:Form = New-Object System.Windows.Forms.Form
$script:Form.Text = 'TerrariaBot - панель управления'
$script:Form.StartPosition = 'CenterScreen'
$script:Form.Size = New-Object System.Drawing.Size(900, 760)
$script:Form.MinimumSize = New-Object System.Drawing.Size(820, 680)
$script:Form.Font = New-Object System.Drawing.Font('Segoe UI', 9)
$script:Form.MaximizeBox = $true

$title = New-Object System.Windows.Forms.Label
$title.Text = 'TerrariaBot'
$title.Font = New-Object System.Drawing.Font('Segoe UI Semibold', 18)
$title.Location = New-Object System.Drawing.Point(24, 16)
$title.Size = New-Object System.Drawing.Size(260, 34)
$script:Form.Controls.Add($title)

$subtitle = New-Object System.Windows.Forms.Label
$subtitle.Text = 'Управление сервером, игровым ботом, LLM и окном Terraria'
$subtitle.Location = New-Object System.Drawing.Point(26, 52)
$subtitle.Size = New-Object System.Drawing.Size(820, 22)
$script:Form.Controls.Add($subtitle)

$group = New-Object System.Windows.Forms.GroupBox
$group.Text = 'Компоненты - переключатели запуска / остановки'
$group.Location = New-Object System.Drawing.Point(22, 84)
$group.Size = New-Object System.Drawing.Size(840, 126)
$script:Form.Controls.Add($group)

$script:TShockCheck = New-Object System.Windows.Forms.CheckBox
$script:TShockCheck.Text = 'TShock сервер'
$script:TShockCheck.Appearance = [System.Windows.Forms.Appearance]::Button
$script:TShockCheck.FlatStyle = [System.Windows.Forms.FlatStyle]::Flat
$script:TShockCheck.UseVisualStyleBackColor = $false
$script:TShockCheck.AutoSize = $false
$script:TShockCheck.TextAlign = [System.Drawing.ContentAlignment]::MiddleCenter
$script:TShockCheck.Font = New-Object System.Drawing.Font('Segoe UI Semibold', 9)
$script:TShockCheck.Size = New-Object System.Drawing.Size(360, 38)
$script:TShockCheck.Location = New-Object System.Drawing.Point(18, 26)
Set-ToggleVisual $script:TShockCheck 'TShock · 127.0.0.1:7777' 'Off'
$group.Controls.Add($script:TShockCheck)

$script:BotCheck = New-Object System.Windows.Forms.CheckBox
$script:BotCheck.Text = 'Игровой бот'
$script:BotCheck.Appearance = [System.Windows.Forms.Appearance]::Button
$script:BotCheck.FlatStyle = [System.Windows.Forms.FlatStyle]::Flat
$script:BotCheck.UseVisualStyleBackColor = $false
$script:BotCheck.AutoSize = $false
$script:BotCheck.TextAlign = [System.Drawing.ContentAlignment]::MiddleCenter
$script:BotCheck.Font = New-Object System.Drawing.Font('Segoe UI Semibold', 9)
$script:BotCheck.Size = New-Object System.Drawing.Size(360, 38)
$script:BotCheck.Enabled = $false
$script:BotCheck.Location = New-Object System.Drawing.Point(18, 70)
Set-ToggleVisual $script:BotCheck 'Игровой бот · /bot add' 'Off'
$group.Controls.Add($script:BotCheck)

$script:LlmCheck = New-Object System.Windows.Forms.CheckBox
$script:LlmCheck.Text = 'Локальная LLM'
$script:LlmCheck.Appearance = [System.Windows.Forms.Appearance]::Button
$script:LlmCheck.FlatStyle = [System.Windows.Forms.FlatStyle]::Flat
$script:LlmCheck.UseVisualStyleBackColor = $false
$script:LlmCheck.AutoSize = $false
$script:LlmCheck.TextAlign = [System.Drawing.ContentAlignment]::MiddleCenter
$script:LlmCheck.Font = New-Object System.Drawing.Font('Segoe UI Semibold', 9)
$script:LlmCheck.Size = New-Object System.Drawing.Size(360, 38)
$script:LlmCheck.Location = New-Object System.Drawing.Point(430, 26)
Set-ToggleVisual $script:LlmCheck 'LLM · Qwen 3B · :8080' 'Off'
$group.Controls.Add($script:LlmCheck)

$script:ClientCheck = New-Object System.Windows.Forms.CheckBox
$script:ClientCheck.Text = 'Окно клиента Terraria'
$script:ClientCheck.Appearance = [System.Windows.Forms.Appearance]::Button
$script:ClientCheck.FlatStyle = [System.Windows.Forms.FlatStyle]::Flat
$script:ClientCheck.UseVisualStyleBackColor = $false
$script:ClientCheck.AutoSize = $false
$script:ClientCheck.TextAlign = [System.Drawing.ContentAlignment]::MiddleCenter
$script:ClientCheck.Font = New-Object System.Drawing.Font('Segoe UI Semibold', 9)
$script:ClientCheck.Size = New-Object System.Drawing.Size(360, 38)
$script:ClientCheck.Location = New-Object System.Drawing.Point(430, 70)
Set-ToggleVisual $script:ClientCheck 'Клиент Terraria' 'Off'
$group.Controls.Add($script:ClientCheck)

$settings = New-Object System.Windows.Forms.GroupBox
$settings.Text = 'Размер окна клиента'
$settings.Location = New-Object System.Drawing.Point(22, 220)
$settings.Size = New-Object System.Drawing.Size(420, 82)
$script:Form.Controls.Add($settings)

$widthLabel = New-Object System.Windows.Forms.Label
$widthLabel.Text = 'Ширина'
$widthLabel.Location = New-Object System.Drawing.Point(18, 32)
$widthLabel.Size = New-Object System.Drawing.Size(58, 22)
$settings.Controls.Add($widthLabel)

$script:WidthInput = New-Object System.Windows.Forms.NumericUpDown
$script:WidthInput.Minimum = 800
$script:WidthInput.Maximum = 3840
$script:WidthInput.Value = 1280
$script:WidthInput.Location = New-Object System.Drawing.Point(78, 28)
$script:WidthInput.Size = New-Object System.Drawing.Size(86, 24)
$settings.Controls.Add($script:WidthInput)

$heightLabel = New-Object System.Windows.Forms.Label
$heightLabel.Text = 'Высота'
$heightLabel.Location = New-Object System.Drawing.Point(190, 32)
$heightLabel.Size = New-Object System.Drawing.Size(58, 22)
$settings.Controls.Add($heightLabel)

$script:HeightInput = New-Object System.Windows.Forms.NumericUpDown
$script:HeightInput.Minimum = 600
$script:HeightInput.Maximum = 2160
$script:HeightInput.Value = 720
$script:HeightInput.Location = New-Object System.Drawing.Point(252, 28)
$script:HeightInput.Size = New-Object System.Drawing.Size(86, 24)
$settings.Controls.Add($script:HeightInput)

$stopButton = New-Object System.Windows.Forms.Button
$stopButton.Text = 'Остановить всё'
$stopButton.Location = New-Object System.Drawing.Point(690, 242)
$stopButton.Size = New-Object System.Drawing.Size(170, 42)
$script:Form.Controls.Add($stopButton)

$chatGroup = New-Object System.Windows.Forms.GroupBox
$chatGroup.Text = 'Тестовая команда боту через чат'
$chatGroup.Location = New-Object System.Drawing.Point(22, 312)
$chatGroup.Size = New-Object System.Drawing.Size(840, 84)
$script:Form.Controls.Add($chatGroup)

$script:ChatInput = New-Object System.Windows.Forms.TextBox
$script:ChatInput.Location = New-Object System.Drawing.Point(16, 32)
$script:ChatInput.Size = New-Object System.Drawing.Size(660, 24)
$script:ChatInput.MaxLength = 180
$chatGroup.Controls.Add($script:ChatInput)

$sendButton = New-Object System.Windows.Forms.Button
$sendButton.Text = 'Передать боту'
$sendButton.Location = New-Object System.Drawing.Point(690, 28)
$sendButton.Size = New-Object System.Drawing.Size(132, 30)
$chatGroup.Controls.Add($sendButton)

$hint = New-Object System.Windows.Forms.Label
$hint.Text = 'Примеры: бот добудь дерево  |  бот копай вниз  |  бот прыгни'
$hint.Location = New-Object System.Drawing.Point(24, 400)
$hint.Size = New-Object System.Drawing.Size(820, 22)
$script:Form.Controls.Add($hint)

$script:StatusLabel = New-Object System.Windows.Forms.Label
$script:StatusLabel.Text = 'Статус: компоненты выключены'
$script:StatusLabel.Font = New-Object System.Drawing.Font('Segoe UI Semibold', 9)
$script:StatusLabel.Location = New-Object System.Drawing.Point(24, 428)
$script:StatusLabel.Size = New-Object System.Drawing.Size(820, 22)
$script:Form.Controls.Add($script:StatusLabel)

$script:LogBox = New-Object System.Windows.Forms.RichTextBox
$script:LogBox.Location = New-Object System.Drawing.Point(22, 456)
$script:LogBox.Size = New-Object System.Drawing.Size(840, 245)
$script:LogBox.ReadOnly = $true
$script:LogBox.DetectUrls = $false
$script:LogBox.WordWrap = $false
$script:LogBox.Font = New-Object System.Drawing.Font('Consolas', 8.5)
$script:Form.Controls.Add($script:LogBox)

$script:TShockCheck.Add_CheckedChanged({
    if ($script:MuteToggleEvents) { return }
    Invoke-PanelSafely -Operation 'TShock toggle' -Action {
        Write-PanelDiagnostic "TSHOCK TOGGLE EVENT: checked=$($script:TShockCheck.Checked)"
        if ($script:TShockCheck.Checked) { Start-TShock }
        else {
            if ($script:BotCheck.Checked) { Set-CheckState $script:BotCheck $false; Stop-Bot }
            if (Stop-TShock) { Add-PanelLog 'Переключатель TShock выключен.' }
            else {
                $caption = if ($script:ExternalServerVerified) { 'TShock · ПОДХВАЧЕН' } else { 'TShock · НЕ ПРОВЕРЕН' }
                Set-ToggleVisual $script:TShockCheck $caption 'On'
            }
        }
    }
})
$script:BotCheck.Add_CheckedChanged({
    if ($script:MuteToggleEvents) { return }
    Invoke-PanelSafely -Operation 'Bot toggle' -Action {
        if ($script:BotCheck.Checked) { Start-Bot } else { Stop-Bot }
    }
})
$script:LlmCheck.Add_CheckedChanged({
    if ($script:MuteToggleEvents) { return }
    Invoke-PanelSafely -Operation 'LLM toggle' -Action {
        if ($script:LlmCheck.Checked) { Start-Llm }
        elseif (-not (Stop-Llm)) { Set-ToggleVisual $script:LlmCheck 'LLM · :8080' 'On' }
    }
})
$script:ClientCheck.Add_CheckedChanged({
    if ($script:MuteToggleEvents) { return }
    Invoke-PanelSafely -Operation 'Terraria client toggle' -Action {
        if ($script:ClientCheck.Checked) { Start-GameClient } else { Stop-GameClient }
    }
})

$sendButton.Add_Click({
    Invoke-PanelSafely -Operation 'Send bot command' -Action {
    $message = $script:ChatInput.Text.Trim()
    if ([string]::IsNullOrWhiteSpace($message)) { return }
    if (Test-ProcessRunning $script:ExternalServerProcess) {
        [System.Windows.Forms.MessageBox]::Show($script:Form, 'TShock запущен вне панели. Панель не может отправлять ему команды; запусти сервер её переключателем после штатного завершения внешнего экземпляра.', 'Внешний TShock', [System.Windows.Forms.MessageBoxButtons]::OK, [System.Windows.Forms.MessageBoxIcon]::Information) | Out-Null
        return
    }
    if (-not $script:BotCheck.Checked -or -not (Test-ProcessRunning $script:ServerProcess)) {
        [System.Windows.Forms.MessageBox]::Show($script:Form, 'Сначала запусти TShock и игрового бота.', 'Бот не запущен', [System.Windows.Forms.MessageBoxButtons]::OK, [System.Windows.Forms.MessageBoxIcon]::Information) | Out-Null
        return
    }
    $message = [regex]::Replace($message, '[\r\n]+', ' ')
    if ($message.Length -gt 180) { $message = $message.Substring(0, 180) }
    if (Send-ServerCommand ("bt ask " + $message)) {
        Add-PanelLog 'Текст передан в чат-обработчик от имени подключённого игрока.'
        $script:ChatInput.Clear()
    }
    }
})
$stopButton.Add_Click({
    Invoke-PanelSafely -Operation 'Stop All' -Action { [void](Stop-AllComponents) }
})

$timer = New-Object System.Windows.Forms.Timer
$timer.Interval = 1000
$timer.Add_Tick({
    try {
    Read-NewLogLines -Path $script:ServerLogPath -Position ([ref]$script:ServerLogPosition) -Prefix '[TShock]'
    Read-NewLogLines -Path $script:LlmLogPath -Position ([ref]$script:LlmLogPosition) -Prefix '[LLM]'
    Read-NewLogLines -Path ($script:AdapterConfig + '.launcher.log') -Position ([ref]$script:LauncherLogPosition) -Prefix '[ClientLauncher]'
    Update-GameProcessFromPidFile

    if ($script:ExternalServerProcess -and -not (Test-ProcessRunning $script:ExternalServerProcess)) {
        Add-PanelLog 'Подхваченный TShock завершился.'
        try { $script:ExternalServerProcess.Dispose() } catch { }
        $script:ExternalServerProcess = $null
        $script:ExternalServerVerified = $false
        $script:ServerReady = $false
    }
    if (-not (Test-ProcessRunning $script:ServerProcess) -and -not (Test-ProcessRunning $script:ExternalServerProcess)) {
        [void](Get-ExternalTShockProcess)
    }

    if ($script:ServerProcess -and $script:ServerProcess.HasExited) {
        Add-PanelLog "TShock завершился с кодом $($script:ServerProcess.ExitCode)."
        try { $script:ServerProcess.Dispose() } catch { }
        $script:ServerProcess = $null
        $script:ServerReady = $false
        $script:BotName = $null
        $script:BotPending = $false
        $script:StopBotWhenStarted = $false
        Set-CheckState $script:TShockCheck $false
        Set-CheckState $script:BotCheck $false
    }
    if ($script:BotPending -and ((Get-Date) - $script:BotPendingAt).TotalSeconds -gt 30) {
        Add-PanelLog 'Бот не подтвердил запуск за 30 секунд. Проверь лог TShock и каталог BotClient.'
        $script:BotPending = $false
        $script:StopBotWhenStarted = $false
        Set-CheckState $script:BotCheck $false
    }
    if ($script:GameProcess -and $script:GameProcess.HasExited) {
        try { $script:GameProcess.Dispose() } catch { }
        $script:GameProcess = $null
    }
    if ($script:ClientProcess -and $script:ClientProcess.HasExited) {
        Add-PanelLog "ClientLauncher завершился с кодом $($script:ClientProcess.ExitCode)."
        try { $script:ClientProcess.Dispose() } catch { }
        $script:ClientProcess = $null
        if (-not (Test-ProcessRunning $script:GameProcess)) {
            Set-CheckState $script:ClientCheck $false
        }
        else {
            Add-PanelLog 'Игровое окно Terraria всё ещё работает; не сбрасываю переключатель клиента.'
        }
    }

    $llmReady = Test-LlmHealth
    if ($llmReady) {
        if (-not (Test-ProcessRunning $script:LlmProcess) -and -not $script:ExternalLlm) {
            $adoptedLlm = Find-ProjectLlmProcess
            if ($adoptedLlm) {
                $script:LlmProcess = $adoptedLlm
                Add-PanelLog "Найдена LLM этого проекта из предыдущей сессии, PID=$($adoptedLlm.Id)."
            }
            else {
                $script:ExternalLlm = $true
                Add-PanelLog 'На порту 8080 работает LLM неизвестного процесса; панель не будет его завершать.'
            }
        }
        if (-not $script:LlmCheck.Checked) { Set-CheckState $script:LlmCheck $true }
    }
    elseif ($script:LlmCheck.Checked -and -not (Test-ProcessRunning $script:LlmProcess) -and -not $script:ExternalLlm) {
        Set-CheckState $script:LlmCheck $false
    }

    $externalServerRunning = Test-ProcessRunning $script:ExternalServerProcess
    $script:BotCheck.Enabled = $script:ServerReady -and (Test-ProcessRunning $script:ServerProcess)
    $serverText = if (Test-ProcessRunning $script:ServerProcess) { if ($script:ServerReady) { 'готов' } else { 'загружается' } } elseif ($externalServerRunning -and $script:ExternalServerVerified) { 'подхвачен из прошлой сессии' } elseif ($externalServerRunning) { 'процесс не проверен' } else { 'выключен' }
    $botText = if ($script:BotName) { "создан ($($script:BotName))" } elseif ($script:BotPending) { 'запуск...' } else { 'выключен' }
    $llmText = if ($llmReady) { 'готова' } elseif (Test-ProcessRunning $script:LlmProcess) { 'загружается' } else { 'выключена' }
    $clientRunning = (Test-ProcessRunning $script:ClientProcess) -or (Test-ProcessRunning $script:GameProcess)
    $clientText = if ($clientRunning) { 'запущен' } else { 'выключен' }

    $serverToggleState = if ($externalServerRunning) { 'On' } elseif (-not (Test-ProcessRunning $script:ServerProcess)) { 'Off' } elseif ($script:ServerReady) { 'On' } else { 'Starting' }
    $serverToggleCaption = if ($externalServerRunning -and $script:ExternalServerVerified) { 'TShock · ПОДХВАЧЕН' } elseif ($externalServerRunning) { 'TShock · НЕ ПРОВЕРЕН' } else { 'TShock · 127.0.0.1:7777' }
    $botToggleState = if ($script:BotPending) { 'Starting' } elseif ($script:BotName) { 'On' } else { 'Off' }
    $llmToggleState = if ($llmReady) { 'On' } elseif (Test-ProcessRunning $script:LlmProcess) { 'Starting' } else { 'Off' }
    $llmToggleCaption = if ($script:ExternalLlm) { 'LLM · НЕ ПРОВЕРЕНА' } else { 'LLM · Qwen 3B · :8080' }
    $clientToggleState = if ($clientRunning) { 'On' } else { 'Off' }
    Set-ToggleVisual $script:TShockCheck $serverToggleCaption $serverToggleState
    Set-ToggleVisual $script:BotCheck 'Игровой бот · /bot add' $botToggleState
    Set-ToggleVisual $script:LlmCheck $llmToggleCaption $llmToggleState
    Set-ToggleVisual $script:ClientCheck 'Клиент Terraria' $clientToggleState
    $script:StatusLabel.Text = "TShock: $serverText    Бот: $botText    LLM: $llmText    Terraria: $clientText"
    }
    catch {
        $failure = $_.Exception.ToString()
        Add-PanelLog "Ошибка обновления панели: $($_.Exception.Message)"
        try {
            [System.IO.File]::AppendAllText($script:PanelLogPath, $failure + [Environment]::NewLine, $script:Utf8NoBom)
        } catch { }
    }
})

$script:Form.Add_FormClosed({
    param($sender, $eventArgs)
    Write-PanelDiagnostic "FORM CLOSED event reason=$($eventArgs.CloseReason)"
})
$script:Form.Add_FormClosing({
    param($sender, $eventArgs)
    Write-PanelDiagnostic "FORM CLOSING event reason=$($eventArgs.CloseReason)"
    if ($script:Closing) { return }
    $choice = [System.Windows.Forms.MessageBox]::Show(
        $script:Form,
        'Остановить бота, клиент и LLM? TShock, запущенный вне панели, останется работать.',
        'Закрытие TerrariaBot',
        [System.Windows.Forms.MessageBoxButtons]::YesNoCancel,
        [System.Windows.Forms.MessageBoxIcon]::Question
    )
    if ($choice -ne [System.Windows.Forms.DialogResult]::Yes) {
        $eventArgs.Cancel = $true
        return
    }
    $timer.Stop()
    if (-not (Stop-AllComponents)) {
        [System.Windows.Forms.MessageBox]::Show($script:Form, 'TShock ещё работает. Панель оставлена открытой, чтобы не прерывать сохранение мира.', 'TShock ещё работает', [System.Windows.Forms.MessageBoxButtons]::OK, [System.Windows.Forms.MessageBoxIcon]::Warning) | Out-Null
        $eventArgs.Cancel = $true
        $timer.Start()
        return
    }
    $script:Closing = $true
})

Add-PanelLog "SESSION START: id=$($script:PanelSessionId) powershellPid=$PID processLogSink=$($script:ProcessLogSinkAvailable)"
Add-PanelLog 'Панель готова. Сначала включи TShock; бот станет доступен после загрузки мира и плагина.'
Add-PanelLog 'Клиент Terraria открывается в оконном режиме 1280 x 720; размер можно изменить выше.'
Add-PanelLog "Полный журнал панели: $($script:PanelLogPath)"
$timer.Start()
try {
    [void][System.Windows.Forms.Application]::Run($script:Form)
    Write-PanelDiagnostic "APPLICATION RUN RETURNED: formDisposed=$($script:Form.IsDisposed) closingFlag=$($script:Closing)"
    if (-not $script:Closing) {
        Add-PanelLog 'ПРЕДУПРЕЖДЕНИЕ: цикл интерфейса завершился без штатного закрытия панели.'
    }
}
catch {
    $failure = $_.Exception.ToString()
    Write-PanelDiagnostic "FATAL APPLICATION RUN ERROR: $failure"
    try {
        [System.IO.File]::AppendAllText($script:PanelLogPath, "FATAL: $failure" + [Environment]::NewLine, $script:Utf8NoBom)
    } catch { }
    [System.Windows.Forms.MessageBox]::Show(
        "Панель столкнулась с критической ошибкой. Компоненты могли продолжить работу.`r`nЖурнал: $($script:PanelLogPath)`r`n`r`n$($_.Exception.Message)",
        'Ошибка TerrariaBot',
        [System.Windows.Forms.MessageBoxButtons]::OK,
        [System.Windows.Forms.MessageBoxIcon]::Error
    ) | Out-Null
}

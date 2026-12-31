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
$script:LlamaExe = Join-Path $script:ProjectRoot 'vendor\llama.cpp\cuda\llama-server.exe'
$script:LlamaModel = Join-Path $script:ProjectRoot 'models\qwen2.5-3b-instruct-q4_k_m.gguf'
$script:LogDirectory = Join-Path $env:LOCALAPPDATA 'TerrariaBot\Logs'
if (-not (Test-Path -LiteralPath $script:LogDirectory -PathType Container)) {
    New-Item -ItemType Directory -Path $script:LogDirectory -Force | Out-Null
}
$script:PanelLogPath = Join-Path $script:LogDirectory 'panel.log'
$script:CombinedLogPath = Join-Path $script:LogDirectory 'all.log'
$script:BotLogPath = Join-Path $script:LogDirectory 'bot.log'
$script:ServerLogPath = Join-Path $script:LogDirectory ('tshock-' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '.log')
$script:LlmLogPath = Join-Path $script:LogDirectory ('llm-' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '.log')
$script:PanelSessionId = [guid]::NewGuid().ToString('N')
$script:ProcessLogSinkAvailable = $false

$script:ServerProcess = $null
$script:ServerRestToken = $null
$script:ServerRestPort = 7878
$script:ServerStartLease = $null
$script:ServerStartLeasePath = Join-Path $script:ServerRoot '.terrariabot-tshock-start.lock'
$script:ExternalServerProcess = $null
$script:ExternalServerInstanceKey = $null
$script:RetiredExternalServerInstances = @{}
$script:ExternalServerVerified = $false
$script:ExternalServerRestToken = $null
$script:ExternalServerRestPort = 7878
$script:LlmProcess = $null
$script:BotName = $null
$script:BotPending = $false
$script:BotClientJoined = $false
$script:StopBotWhenStarted = $false
$script:ServerReady = $false
$script:Closing = $false
$script:MuteToggleEvents = $false
$script:ExternalLlm = $false
$script:ServerLogPosition = [long]0
$script:LlmLogPosition = [long]0
$script:Utf8NoBom = New-Object System.Text.UTF8Encoding($false)
$script:PendingHttpRequests = New-Object System.Collections.ArrayList
$script:UiLogQueue = [System.Collections.Concurrent.ConcurrentQueue[string]]::new()
$script:CommandHistory = New-Object System.Collections.ArrayList
$script:CommandHistoryIndex = -1
$script:LlmHealthTask = $null
$script:LlmHealthReady = $false
$script:NextLlmHealthCheckUtc = [DateTime]::MinValue
$script:NextTaskRefreshUtc = [DateTime]::MinValue
$script:LastLogViewerKey = ''

function Write-PanelDiagnostic {
    param([string]$Message)
    try {
        $stamp = Get-Date -Format 'yyyy-MM-ddTHH:mm:ss.fff'
        [System.IO.File]::AppendAllText($script:PanelLogPath, "[$stamp][$($script:PanelSessionId)] $Message" + [Environment]::NewLine, $script:Utf8NoBom)
    } catch { }
}

$asyncHttpPath = Join-Path $PSScriptRoot 'TerrariaBotPanelAsyncHttp.cs'
try {
    if (-not ('TerrariaBotPanelAsyncHttp' -as [type])) {
        Add-Type -Path $asyncHttpPath -ErrorAction Stop
    }
}
catch {
    Write-PanelDiagnostic ("ASYNC HTTP HELPER COMPILE ERROR: " + $_.Exception.ToString())
    throw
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
    if ($Message -notmatch '^\[(TShock|LLM)\]') { Write-PanelDiagnostic $Message }
    $script:UiLogQueue.Enqueue($line)
}

function Flush-PanelLogQueue {
    $batch = New-Object System.Collections.Generic.List[string]
    $line = $null
    while ($batch.Count -lt 500 -and $script:UiLogQueue.TryDequeue([ref]$line)) {
        $batch.Add($line)
    }
    if ($batch.Count -eq 0) { return }
    try {
        [System.IO.File]::AppendAllText(
            $script:CombinedLogPath,
            (($batch -join [Environment]::NewLine) + [Environment]::NewLine),
            $script:Utf8NoBom)
    }
    catch { Write-PanelDiagnostic ("COMBINED LOG WRITE ERROR: " + $_.Exception.Message) }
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

function New-TShockRestToken {
    $bytes = New-Object byte[] 32
    $generator = [System.Security.Cryptography.RandomNumberGenerator]::Create()
    try { $generator.GetBytes($bytes) }
    finally { $generator.Dispose() }
    return [BitConverter]::ToString($bytes).Replace('-', '').ToLowerInvariant()
}

function Test-TShockRestPortAvailable {
    param([int]$Port)
    $listener = $null
    try {
        $listener = New-Object System.Net.Sockets.TcpListener([System.Net.IPAddress]::Any, $Port)
        $listener.Start()
        return $true
    }
    catch { return $false }
    finally { if ($listener) { try { $listener.Stop() } catch { } } }
}

function Get-ActiveTShockRestSettings {
    if ((Test-ProcessRunning $script:ServerProcess) -and $script:ServerRestToken) {
        return [pscustomobject]@{
            Process = $script:ServerProcess
            Token = $script:ServerRestToken
            Port = [int]$script:ServerRestPort
            External = $false
        }
    }
    if ((Test-ProcessRunning $script:ExternalServerProcess) -and
        $script:ExternalServerVerified -and $script:ExternalServerRestToken) {
        return [pscustomobject]@{
            Process = $script:ExternalServerProcess
            Token = $script:ExternalServerRestToken
            Port = [int]$script:ExternalServerRestPort
            External = $true
        }
    }
    return $null
}

function Invoke-TShockRestRequest {
    param(
        [string]$Endpoint,
        [hashtable]$Parameters = @{},
        [string]$Token,
        [int]$Port = 7878,
        [int]$TimeoutMilliseconds = 10000
    )
    if ([string]::IsNullOrWhiteSpace($Token)) {
        return [pscustomobject]@{ StatusCode = 0; Body = ''; Error = 'REST token is not available.' }
    }

    $query = @('token=' + [System.Uri]::EscapeDataString($Token))
    foreach ($key in $Parameters.Keys) {
        $value = [string]$Parameters[$key]
        $query += ([System.Uri]::EscapeDataString([string]$key) + '=' + [System.Uri]::EscapeDataString($value))
    }
    $uri = 'http://127.0.0.1:' + $Port + $Endpoint + '?' + ($query -join '&')
    $request = [System.Net.HttpWebRequest]::Create($uri)
    $request.Method = 'GET'
    $request.Timeout = $TimeoutMilliseconds
    $request.ReadWriteTimeout = $TimeoutMilliseconds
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

    return [pscustomobject]@{ StatusCode = $statusCode; Body = $body; Error = $errorMessage }
}

function Test-TShockRestSuccess {
    param($Response)
    if ($null -eq $Response -or $Response.StatusCode -lt 200 -or $Response.StatusCode -ge 300) {
        return $false
    }
    if ([string]::IsNullOrWhiteSpace($Response.Body)) { return $true }
    try {
        $payload = ConvertFrom-Json -InputObject $Response.Body -ErrorAction Stop
        if ($payload.error) { return $false }
        if ($null -ne $payload.status -and [string]$payload.status -ne '200') { return $false }
    }
    catch {
        if ($Response.Body -match '"error"\s*:') { return $false }
    }
    return $true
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
        [string]$BotLogPath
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
    # TShock runs on .NET 9 and writes UTF-8 to redirected console streams.
    # Set the decoder explicitly so Windows PowerShell does not use the OEM code page.
    $psi.StandardOutputEncoding = [System.Text.Encoding]::UTF8
    $psi.StandardErrorEncoding = [System.Text.Encoding]::UTF8
    $psi.RedirectStandardInput = $false

    $process = New-Object System.Diagnostics.Process
    $process.StartInfo = $psi
    if ($script:ProcessLogSinkAvailable) {
        if ($BotLogPath) {
            $process.add_OutputDataReceived([TerrariaBotProcessLogSink]::CreateHandler($LogPath, '', $BotLogPath))
            $process.add_ErrorDataReceived([TerrariaBotProcessLogSink]::CreateHandler($LogPath, '[stderr] ', $BotLogPath))
        }
        else {
            $process.add_OutputDataReceived([TerrariaBotProcessLogSink]::CreateHandler($LogPath, ''))
            $process.add_ErrorDataReceived([TerrariaBotProcessLogSink]::CreateHandler($LogPath, '[stderr] '))
        }
    }
    else {
        $logPathForOutput = $LogPath
        $botLogPathForOutput = $BotLogPath
        $encodingForOutput = New-Object System.Text.UTF8Encoding($false)
        $outHandler = {
            param($sender, $eventArgs)
            if (-not [string]::IsNullOrEmpty($eventArgs.Data)) {
                try {
                    [System.IO.File]::AppendAllText($logPathForOutput, $eventArgs.Data + [Environment]::NewLine, $encodingForOutput)
                    if ($botLogPathForOutput -and $eventArgs.Data -match '\[(TerrariaBot|genuine-client|mobility-test|manual-route|bot|bt|brain|llm)\]') {
                        [System.IO.File]::AppendAllText($botLogPathForOutput, $eventArgs.Data + [Environment]::NewLine, $encodingForOutput)
                    }
                } catch { }
            }
        }.GetNewClosure()
        $errHandler = {
            param($sender, $eventArgs)
            if (-not [string]::IsNullOrEmpty($eventArgs.Data)) {
                try {
                    $line = '[stderr] ' + $eventArgs.Data + [Environment]::NewLine
                    [System.IO.File]::AppendAllText($logPathForOutput, $line, $encodingForOutput)
                    if ($botLogPathForOutput -and $eventArgs.Data -match '\[(TerrariaBot|genuine-client|mobility-test|manual-route|bot|bt|brain|llm)\]') {
                        [System.IO.File]::AppendAllText($botLogPathForOutput, $line, $encodingForOutput)
                    }
                } catch { }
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
            if ($Prefix -eq '[TShock]') {
                if ($line -match '\[TerrariaBot\]\s*tick=1\b') {
                    $script:ServerReady = $true
                }
                # Track the real Terraria process, not the removed BotClient runtime.
                $genuineStart = [regex]::Match($line, "\[genuine-client\]\s+started real Terraria process name='([^']+)' pid=(\d+)")
                if ($genuineStart.Success) {
                    $script:BotName = $genuineStart.Groups[1].Value
                    $script:BotClientJoined = $false
                    $script:BotPending = $false
                    Add-PanelLog "Запущен настоящий клиент Terraria для $($script:BotName) (PID=$($genuineStart.Groups[2].Value)); ожидаю входа на сервер."
                    if ($script:StopBotWhenStarted) {
                        [void](Send-ServerCommand ("bot remove " + $script:BotName))
                        $script:StopBotWhenStarted = $false
                        $script:BotName = $null
                        $script:BotClientJoined = $false
                        Add-PanelLog 'Запрос остановки выполнен после запуска настоящего клиента.'
                    }
                }

                $startFailed = [regex]::Match($line, "\[genuine-client\]\s+start failed name='([^']+)'")
                if ($startFailed.Success -and
                    (-not $script:BotName -or [string]::Equals($startFailed.Groups[1].Value, $script:BotName, [StringComparison]::OrdinalIgnoreCase))) {
                    $script:BotPending = $false
                    $script:StopBotWhenStarted = $false
                    $script:BotName = $null
                    $script:BotClientJoined = $false
                    Set-CheckState $script:BotCheck $false
                }

                if ($script:BotName) {
                    $escapedBotName = [regex]::Escape($script:BotName)
                    if (-not $script:BotClientJoined -and
                        ($line -match "(?i)$escapedBotName authenticated successfully as user" -or
                         $line -match "(?i)$escapedBotName has joined\.")) {
                        $script:BotClientJoined = $true
                        Add-PanelLog "Настоящий клиент $($script:BotName) вошёл на сервер."
                    }

                    $detached = [regex]::Match($line, "\[genuine-client\]\s+(.+?):\s+.*runtime detached\.")
                    $stopped = [regex]::Match($line, "\[genuine-client\]\s+stopped '([^']+)'\.")
                    $endedName = if ($detached.Success) { $detached.Groups[1].Value } elseif ($stopped.Success) { $stopped.Groups[1].Value } else { $null }
                    if ($endedName -and [string]::Equals($endedName, $script:BotName, [StringComparison]::OrdinalIgnoreCase)) {
                        Add-PanelLog "Процесс настоящего клиента $($script:BotName) завершился."
                        $script:BotName = $null
                        $script:BotClientJoined = $false
                        $script:BotPending = $false
                        Set-CheckState $script:BotCheck $false
                    }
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

function Get-TShockResponseText {
    param([string]$Body)
    if ([string]::IsNullOrWhiteSpace($Body)) { return '' }
    try {
        $payload = ConvertFrom-Json -InputObject $Body -ErrorAction Stop
        foreach ($property in @('response', 'message', 'data', 'result')) {
            if ($null -ne $payload.$property) {
                if ($payload.$property -is [string]) { return [string]$payload.$property }
                return ($payload.$property | ConvertTo-Json -Depth 8)
            }
        }
    } catch { }
    return $Body
}

function Append-TShockConsole {
    param([string]$Text)
    if ([string]::IsNullOrWhiteSpace($Text) -or -not $script:TShockConsoleBox) { return }
    $script:TShockConsoleBox.AppendText($Text.TrimEnd() + [Environment]::NewLine)
    if ($script:TShockConsoleBox.Lines.Length -gt 1500) {
        $script:TShockConsoleBox.Lines = $script:TShockConsoleBox.Lines[($script:TShockConsoleBox.Lines.Length - 1200)..($script:TShockConsoleBox.Lines.Length - 1)]
    }
    $script:TShockConsoleBox.SelectionStart = $script:TShockConsoleBox.TextLength
    $script:TShockConsoleBox.ScrollToCaret()
}

function Update-TaskGridFromResponse {
    param([string]$Text)
    if (-not $script:TaskGrid) { return }
    $script:TaskGrid.Rows.Clear()
    foreach ($rawLine in ($Text -split '\r?\n')) {
        $markerIndex = $rawLine.IndexOf('TASK|', [StringComparison]::Ordinal)
        if ($markerIndex -lt 0) { continue }
        $fields = $rawLine.Substring($markerIndex).Split('|')
        if ($fields.Length -lt 15 -or $fields[1] -eq 'none') { continue }
        $target = if ($fields[6] -eq '0' -and $fields[7] -eq '0') { '-' } else { "$($fields[6]), $($fields[7])" }
        $state = "$($fields[8]) / $($fields[9])"
        $position = if ($fields[11] -eq '-' -or $fields[12] -eq '-') { '-' } else { "$($fields[11]), $($fields[12])" }
        $presence = "$($fields[3]) / body $($fields[4])"
        [void]$script:TaskGrid.Rows.Add($fields[1], $fields[2], $presence, "$($fields[5]) $target", $state, $position, $fields[13], $fields[14])
    }
    $script:TaskStatusLabel.Text = "Обновлено: $(Get-Date -Format 'HH:mm:ss') · задач/ботов: $($script:TaskGrid.Rows.Count)"
}

function Update-LogViewer {
    if (-not $script:LogBox -or -not $script:LogSource) { return }
    $selected = [string]$script:LogSource.SelectedItem
    $path = switch ($selected) {
        'Все события' { $script:CombinedLogPath }
        'Логи бота' { $script:BotLogPath }
        'TShock' { $script:ServerLogPath }
        'LLM' { $script:LlmLogPath }
        default { $script:PanelLogPath }
    }
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
        $script:LogBox.Text = "Файл пока не создан: $path"
        return
    }
    try {
        $item = Get-Item -LiteralPath $path
        $key = "$path|$($item.Length)|$($item.LastWriteTimeUtc.Ticks)"
        if ($key -eq $script:LastLogViewerKey) { return }
        $script:LastLogViewerKey = $key
        $script:LogBox.Lines = @(Get-Content -LiteralPath $path -Tail 700 -Encoding UTF8 -ErrorAction Stop)
        $script:LogBox.SelectionStart = $script:LogBox.TextLength
        $script:LogBox.ScrollToCaret()
    }
    catch { $script:LogBox.Text = "Не удалось прочитать лог: $($_.Exception.Message)" }
}

function Complete-PanelHttpRequests {
    for ($i = $script:PendingHttpRequests.Count - 1; $i -ge 0; $i--) {
        $pending = $script:PendingHttpRequests[$i]
        if (-not $pending.Task.IsCompleted) { continue }
        try { $result = $pending.Task.GetAwaiter().GetResult() }
        catch { $result = [pscustomobject]@{ StatusCode = 0; Body = ''; Error = $_.Exception.Message } }
        [void]$script:PendingHttpRequests.RemoveAt($i)
        if (-not (Test-TShockRestSuccess $result)) {
            $details = if ($result.Body) { Get-TShockResponseText $result.Body } else { $result.Error }
            $message = "TShock не выполнил '$($pending.Command)' (HTTP $($result.StatusCode)): $details"
            Add-PanelLog $message
            if ($pending.Purpose -eq 'console') { Append-TShockConsole $message }
            if ($pending.Purpose -eq 'tasks') { $script:TaskStatusLabel.Text = "Ошибка обновления: $details" }
            continue
        }
        $responseText = Get-TShockResponseText $result.Body
        if ($pending.Purpose -eq 'console') {
            if ([string]::IsNullOrWhiteSpace($responseText)) { Append-TShockConsole 'Команда отправлена; сервер не вернул текстовый ответ.' }
            else { Append-TShockConsole $responseText }
        }
        elseif ($pending.Purpose -eq 'tasks') { Update-TaskGridFromResponse $responseText }
        Add-PanelLog "TShock принял команду: $($pending.Command)"
    }
}

function Send-ServerCommand {
    param([string]$Command, [string]$Purpose = 'general')
    $settings = Get-ActiveTShockRestSettings
    if (-not $settings) {
        Add-PanelLog 'Команда не отправлена: для этого экземпляра TShock нет проверенного REST-токена.'
        return $false
    }
    $rawCommand = $Command.Trim()
    if ([string]::IsNullOrWhiteSpace($rawCommand)) { return $false }
    if (-not $rawCommand.StartsWith('/')) { $rawCommand = '/' + $rawCommand }
    $query = 'token=' + [System.Uri]::EscapeDataString($settings.Token) + '&cmd=' + [System.Uri]::EscapeDataString($rawCommand)
    $uri = 'http://127.0.0.1:' + $settings.Port + '/v3/server/rawcmd?' + $query
    try {
        $task = [TerrariaBotPanelAsyncHttp]::GetAsync($uri, 3500)
        [void]$script:PendingHttpRequests.Add([pscustomobject]@{ Task = $task; Command = $rawCommand; Purpose = $Purpose })
        if ($Purpose -eq 'console') { Append-TShockConsole ("> $rawCommand") }
        return $true
    }
    catch { Add-PanelLog "Не удалось поставить команду в очередь: $($_.Exception.Message)"; return $false }
}

function Acquire-TShockStartLease {
    if ($null -ne $script:ServerStartLease) { return $true }
    try {
        $script:ServerStartLease = [System.IO.File]::Open(
            $script:ServerStartLeasePath,
            [System.IO.FileMode]::OpenOrCreate,
            [System.IO.FileAccess]::ReadWrite,
            [System.IO.FileShare]::None)
        return $true
    }
    catch [System.IO.IOException] {
        Add-PanelLog 'Не запускаю TShock: другая панель уже удерживает блокировку запуска этого сервера.'
        return $false
    }
    catch {
        Add-PanelLog "Не удалось получить блокировку запуска TShock: $($_.Exception.Message)"
        return $false
    }
}

function Release-TShockStartLease {
    if ($null -eq $script:ServerStartLease) { return }
    try { $script:ServerStartLease.Dispose() } catch { }
    $script:ServerStartLease = $null
}

function Test-TShockServerLogAvailable {
    $serverLog = Join-Path $script:ServerRoot 'ServerLog.txt'
    if (-not (Test-Path -LiteralPath $serverLog -PathType Leaf)) { return $true }

    $stream = $null
    try {
        # ServerLogWriter needs write access. Probe that capability without changing the file.
        $stream = [System.IO.File]::Open(
            $serverLog,
            [System.IO.FileMode]::Open,
            [System.IO.FileAccess]::Write,
            [System.IO.FileShare]::Read)
        return $true
    }
    catch [System.IO.IOException] {
        return $false
    }
    catch {
        Add-PanelLog "Не удалось проверить ServerLog.txt: $($_.Exception.Message)"
        return $false
    }
    finally {
        if ($null -ne $stream) { $stream.Dispose() }
    }
}

function Get-ExternalTShockInstanceKey {
    param($Candidate)

    $processId = [int]$Candidate.ProcessId
    $creationDate = [string]$Candidate.CreationDate
    if ([string]::IsNullOrWhiteSpace($creationDate)) { $creationDate = 'unknown' }
    return ('{0}|{1}' -f $processId, $creationDate)
}

function Get-ExternalTShockProcess {
    if (Test-ProcessRunning $script:ServerProcess) { return $null }
    if (Test-ProcessRunning $script:ExternalServerProcess) { return $script:ExternalServerProcess }

    # A process can exit between timer ticks. Retire its exact PID/creation-time
    # identity before scanning CIM again; otherwise a stale CIM row can make the
    # same dead PID appear to be adopted once per second.
    if ($script:ExternalServerProcess) {
        if ($script:ExternalServerInstanceKey) {
            $script:RetiredExternalServerInstances[$script:ExternalServerInstanceKey] = $true
        }
        try { $script:ExternalServerProcess.Dispose() } catch { }
    }
    $script:ExternalServerProcess = $null
    $script:ExternalServerInstanceKey = $null
    $script:ExternalServerVerified = $false
    $script:ExternalServerRestToken = $null
    $script:ExternalServerRestPort = 7878

    try {
        $expectedPath = [System.IO.Path]::GetFullPath($script:ServerExe)
        $candidates = Get-CimInstance -ClassName Win32_Process -Filter "Name='TShock.Server.exe' OR Name='dotnet.exe'" -ErrorAction Stop
        foreach ($candidate in $candidates) {
            $candidatePath = [string]$candidate.ExecutablePath
            $commandLine = [string]$candidate.CommandLine
            $pathMatches = $candidatePath -and [string]::Equals(
                [System.IO.Path]::GetFullPath($candidatePath),
                $expectedPath,
                [StringComparison]::OrdinalIgnoreCase)
            $argsMatch = $commandLine -match '(?i)"?-port"?\s+"?7777"?' -and $commandLine -match 'TerrariaBotTest\.wld'
            $dotnetServerMatches = $candidate.Name -ieq 'dotnet.exe' -and
                $commandLine -match '(?i)TShock\.Server\.dll'
            if ($argsMatch -and ($pathMatches -or $dotnetServerMatches)) {
                $instanceKey = Get-ExternalTShockInstanceKey $candidate
                if ($script:RetiredExternalServerInstances.ContainsKey($instanceKey)) { continue }

                $candidateProcess = $null
                try {
                    $candidateProcess = [System.Diagnostics.Process]::GetProcessById([int]$candidate.ProcessId)
                }
                catch {
                    # The CIM snapshot can outlive the process. Do not re-adopt it.
                    $script:RetiredExternalServerInstances[$instanceKey] = $true
                    continue
                }
                if (-not (Test-ProcessRunning $candidateProcess)) {
                    $script:RetiredExternalServerInstances[$instanceKey] = $true
                    try { $candidateProcess.Dispose() } catch { }
                    continue
                }

                $script:ExternalServerProcess = $candidateProcess
                $script:ExternalServerInstanceKey = $instanceKey
                $script:ExternalServerVerified = $true

                $tokenMatch = [regex]::Match($commandLine, '(?i)"?(?:--rest-token|-rest-token)"?\s+(?:"(?<quoted>[^"]+)"|(?<plain>[^\s]+))')
                if ($tokenMatch.Success) {
                    if ($tokenMatch.Groups['quoted'].Success) {
                        $script:ExternalServerRestToken = $tokenMatch.Groups['quoted'].Value
                    } else {
                        $script:ExternalServerRestToken = $tokenMatch.Groups['plain'].Value
                    }
                }
                $portMatch = [regex]::Match($commandLine, '(?i)"?(?:--rest-port|-rest-port)"?\s+"?(?<port>\d+)"?')
                if ($portMatch.Success) { $script:ExternalServerRestPort = [int]$portMatch.Groups['port'].Value }

                if ($script:ExternalServerRestToken) {
                    Add-PanelLog "Найден TShock этого проекта из предыдущего запуска панели, PID=$($candidate.ProcessId). REST-управление восстановлено."
                } else {
                    Add-PanelLog "Найден старый TShock этого проекта, PID=$($candidate.ProcessId), но он запущен без REST-токена. Панель не будет завершать его принудительно; для управления через REST его нужно один раз штатно остановить и запустить из новой панели."
                }
                return $script:ExternalServerProcess
            }
        }
    } catch {
        Add-PanelLog "Не удалось проверить процесс TShock через CIM: $($_.Exception.Message)"
    }

    try {
        $found = Get-Process -Name 'TShock.Server' -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($found -and (Test-ProcessRunning $found)) {
            $script:ExternalServerProcess = $found
            $script:ExternalServerVerified = $false
            $script:ExternalServerRestToken = $null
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
        if (-not $script:ExternalServerVerified) {
            $caption = 'TShock · НЕ ПРОВЕРЕН'
        } elseif ($script:ExternalServerRestToken) {
            $caption = 'TShock · ПОДХВАЧЕН'
        } else {
            $caption = 'TShock · СТАРЫЙ ЗАПУСК'
        }
        Set-ToggleVisual $script:TShockCheck $caption 'On'
        return
    }
    $missing = @()
    foreach ($item in @(
        @{ Path = $script:ServerExe; Name = 'TShock.Server.exe' },
        @{ Path = $script:WorldFile; Name = 'TerrariaBotTest.wld' },
        @{ Path = $script:PluginDll; Name = 'ServerPlugins\TerrariaBot.dll' }
    )) {
        if (-not (Test-Path -LiteralPath $item.Path -PathType Leaf)) { $missing += $item.Name }
    }
    if ($missing.Count -gt 0) {
        Add-PanelLog ('Не найдены файлы: ' + ($missing -join ', '))
        Add-PanelLog 'Сначала собери и установи TerrariaBot.dll согласно docs\RUNBOOK.md.'
        Set-CheckState $script:TShockCheck $false
        return
    }

    $script:ServerRestPort = 7878
    if (-not (Acquire-TShockStartLease)) {
        Set-CheckState $script:TShockCheck $false
        return
    }
    if (-not (Test-TShockServerLogAvailable)) {
        Add-PanelLog 'Не запускаю TShock: ServerLog.txt занят другим процессом. Вероятно, прежний сервер ещё работает; не закрывай его принудительно. Проверь PID и штатно останови старый экземпляр.'
        Release-TShockStartLease
        Set-CheckState $script:TShockCheck $false
        return
    }
    if (-not (Test-TShockRestPortAvailable -Port $script:ServerRestPort)) {
        Add-PanelLog "Не запускаю TShock: REST-порт $($script:ServerRestPort) уже занят. Освободи порт и повтори запуск."
        Release-TShockStartLease
        Set-CheckState $script:TShockCheck $false
        return
    }

    try {
        $script:ServerLogPosition = 0
        $script:ServerReady = $false
        $script:BotName = $null
        $script:ServerRestToken = New-TShockRestToken
        $argsList = @(
            '-world', 'worlds\TerrariaBotTest.wld',
            '-port', '7777',
            '-maxplayers', '8',
            '-forceupdate',
            '-ip', '127.0.0.1',
            '-rest-enabled', 'true',
            '-rest-port', [string]$script:ServerRestPort,
            '-rest-token', $script:ServerRestToken
        )
        $arguments = ($argsList | ForEach-Object { Quote-ProcessArgument ([string]$_) }) -join ' '
        $script:ServerLogPath = Join-Path $script:LogDirectory ('tshock-' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '.log')
        $script:ServerProcess = Start-CapturedProcess -FilePath $script:ServerExe -Arguments $arguments -WorkingDirectory $script:ServerRoot -LogPath $script:ServerLogPath -BotLogPath $script:BotLogPath
        Add-PanelLog "TShock запущен, PID=$($script:ServerProcess.Id). REST-управление включено на 127.0.0.1:$($script:ServerRestPort); ожидаю загрузку мира и TerrariaBot."
    }
    catch {
        Release-TShockStartLease
        $script:ServerRestToken = $null
        Add-PanelLog "Ошибка запуска TShock: $($_.Exception.Message)"
        Set-CheckState $script:TShockCheck $false
    }
}

function Stop-Bot {
    if (-not (Get-ActiveTShockRestSettings)) {
        $script:BotPending = $false
        $script:BotName = $null
        $script:BotClientJoined = $false
        $script:StopBotWhenStarted = $false
        return
    }
    if ($script:BotName) {
        [void](Send-ServerCommand ("bot remove " + $script:BotName))
        $script:BotName = $null
        $script:BotPending = $false
        $script:BotClientJoined = $false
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
    if (-not (Get-ActiveTShockRestSettings)) {
        Add-PanelLog 'Сначала запусти TShock из новой панели: только такой запуск имеет REST-канал управления.'
        Set-CheckState $script:BotCheck $false
        return
    }
    if (-not $script:ServerReady) {
        Add-PanelLog 'TShock ещё загружает мир или плагин. Дождись статуса «готов» и включи бота.'
        Set-CheckState $script:BotCheck $false
        return
    }
    if ($script:BotPending -or $script:BotName) { return }
    # No panel-side startup timeout: wait for genuine-client lifecycle events.
    # The server retains its own login guard; a cold Terraria client may start slowly.
    $script:BotPending = $true
    $script:BotClientJoined = $false
    $script:StopBotWhenStarted = $false
    if (-not (Send-ServerCommand 'bot add')) {
        $script:BotPending = $false
        Set-CheckState $script:BotCheck $false
        return
    }
    Add-PanelLog 'Запрошено создание одного бота. Ожидаю подтверждение запуска настоящего клиента Terraria.'
}

function Stop-TShock {
    $targetProcess = $null
    $token = $null
    $port = 7878
    $isExternal = $false

    if (Test-ProcessRunning $script:ServerProcess) {
        $targetProcess = $script:ServerProcess
        $token = $script:ServerRestToken
        $port = [int]$script:ServerRestPort
    }
    elseif (Test-ProcessRunning $script:ExternalServerProcess) {
        if (-not $script:ExternalServerVerified) {
            Add-PanelLog 'Не останавливаю TShock: процесс не совпал одновременно с путём и параметрами этого проекта.'
            return $false
        }
        $targetProcess = $script:ExternalServerProcess
        $token = $script:ExternalServerRestToken
        $port = [int]$script:ExternalServerRestPort
        $isExternal = $true
    }
    else {
        $script:ServerReady = $false
        $script:ServerRestToken = $null
        $script:ExternalServerRestToken = $null
        Release-TShockStartLease
        return $true
    }

    if ([string]::IsNullOrWhiteSpace($token)) {
        Add-PanelLog 'Этот экземпляр TShock запущен до включения REST-управления. Панель не будет завершать его принудительно. Его нужно один раз штатно остановить вне панели, затем запустить сервер переключателем новой панели.'
        return $false
    }

    $processId = $targetProcess.Id
    $response = $null
    for ($attempt = 0; $attempt -lt 20; $attempt++) {
        if (-not (Test-ProcessRunning $targetProcess)) { break }
        $response = Invoke-TShockRestRequest -Endpoint '/v2/server/off' -Parameters @{ confirm = 'true'; nosave = 'false' } -Token $token -Port $port -TimeoutMilliseconds 2500
        if (Test-TShockRestSuccess $response) {
            Add-PanelLog "REST-запрос штатной остановки принят сервером (PID=$processId, nosave=false)."
            break
        }
        if ($response.StatusCode -ne 0) {
            $details = if ($response.Body) { $response.Body } else { $response.Error }
            Add-PanelLog "REST-ответ остановки: HTTP $($response.StatusCode). $details"
            break
        }
        Start-Sleep -Milliseconds 750
    }

    if ((Test-ProcessRunning $targetProcess) -and
        ($null -eq $response -or -not (Test-TShockRestSuccess $response))) {
        Add-PanelLog 'REST API TShock не подтвердил остановку. Сервер оставлен работать; принудительное завершение запрещено.'
        return $false
    }

    try {
        if (-not $targetProcess.WaitForExit(30000)) {
            Add-PanelLog 'TShock не завершился после REST-запроса. Сервер оставлен работать; принудительное завершение запрещено.'
            return $false
        }
    }
    catch {
        Add-PanelLog "Не удалось дождаться завершения TShock PID=${processId}: $($_.Exception.Message)"
        return $false
    }

    Add-PanelLog "TShock PID=$processId штатно завершился через REST."
    try { $targetProcess.Dispose() } catch { }
    if ($isExternal) {
        if ($script:ExternalServerInstanceKey) {
            $script:RetiredExternalServerInstances[$script:ExternalServerInstanceKey] = $true
        }
        $script:ExternalServerProcess = $null
        $script:ExternalServerInstanceKey = $null
        $script:ExternalServerVerified = $false
        $script:ExternalServerRestToken = $null
        $script:ExternalServerRestPort = 7878
    } else {
        $script:ServerProcess = $null
        $script:ServerRestToken = $null
        $script:ServerRestPort = 7878
        Release-TShockStartLease
    }
    $script:ServerReady = $false
    $script:BotName = $null
    $script:BotPending = $false
    $script:BotClientJoined = $false
    $script:StopBotWhenStarted = $false
    Set-CheckState $script:BotCheck $false
    return $true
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
        $script:LlmLogPath = Join-Path $script:LogDirectory ('llm-' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '.log')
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

function Stop-AllComponents {
    if ($script:BotCheck.Checked -or $script:BotPending -or $script:BotName) { Stop-Bot }
    if (-not (Stop-Llm)) { return $false }
    if (-not (Stop-TShock)) { return $false }
    Set-CheckState $script:BotCheck $false
    Set-CheckState $script:LlmCheck $false
    if (-not (Test-ProcessRunning $script:ServerProcess) -and -not (Test-ProcessRunning $script:ExternalServerProcess)) {
        Set-CheckState $script:TShockCheck $false
    }
    return $true
}

$script:Form = New-Object System.Windows.Forms.Form
$script:Form.Text = 'TerrariaBot - панель управления'
$script:Form.StartPosition = 'CenterScreen'
$script:Form.Size = New-Object System.Drawing.Size(1120, 850)
$script:Form.MinimumSize = New-Object System.Drawing.Size(1000, 760)
$script:Form.Font = New-Object System.Drawing.Font('Segoe UI', 9)
$script:Form.MaximizeBox = $true

$title = New-Object System.Windows.Forms.Label
$title.Text = 'TerrariaBot'
$title.Font = New-Object System.Drawing.Font('Segoe UI Semibold', 18)
$title.Location = New-Object System.Drawing.Point(24, 16)
$title.Size = New-Object System.Drawing.Size(260, 34)
$script:Form.Controls.Add($title)

$subtitle = New-Object System.Windows.Forms.Label
$subtitle.Text = 'Управление сервером, игровым ботом и локальной LLM'
$subtitle.Location = New-Object System.Drawing.Point(26, 52)
$subtitle.Size = New-Object System.Drawing.Size(820, 22)
$script:Form.Controls.Add($subtitle)

$tabs = New-Object System.Windows.Forms.TabControl
$tabs.Location = New-Object System.Drawing.Point(12, 82)
$tabs.Size = New-Object System.Drawing.Size(1080, 735)
$tabs.Anchor = [System.Windows.Forms.AnchorStyles]::Top -bor [System.Windows.Forms.AnchorStyles]::Bottom -bor [System.Windows.Forms.AnchorStyles]::Left -bor [System.Windows.Forms.AnchorStyles]::Right
$overviewPage = New-Object System.Windows.Forms.TabPage('Обзор')
$consolePage = New-Object System.Windows.Forms.TabPage('Консоль TShock')
$tasksPage = New-Object System.Windows.Forms.TabPage('Задачи бота')
$logsPage = New-Object System.Windows.Forms.TabPage('Логи')
[void]$tabs.TabPages.Add($overviewPage)
[void]$tabs.TabPages.Add($consolePage)
[void]$tabs.TabPages.Add($tasksPage)
[void]$tabs.TabPages.Add($logsPage)
$script:Form.Controls.Add($tabs)

$group = New-Object System.Windows.Forms.GroupBox
$group.Text = 'Компоненты - переключатели запуска / остановки'
$group.Location = New-Object System.Drawing.Point(20, 20)
$group.Size = New-Object System.Drawing.Size(1020, 126)
$overviewPage.Controls.Add($group)

$script:TShockCheck = New-Object System.Windows.Forms.CheckBox
$script:TShockCheck.Text = 'TShock сервер'
$script:TShockCheck.Appearance = [System.Windows.Forms.Appearance]::Button
$script:TShockCheck.FlatStyle = [System.Windows.Forms.FlatStyle]::Flat
$script:TShockCheck.UseVisualStyleBackColor = $false
$script:TShockCheck.AutoSize = $false
$script:TShockCheck.TextAlign = [System.Drawing.ContentAlignment]::MiddleCenter
$script:TShockCheck.Font = New-Object System.Drawing.Font('Segoe UI Semibold', 9)
$script:TShockCheck.Size = New-Object System.Drawing.Size(470, 38)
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
$script:BotCheck.Size = New-Object System.Drawing.Size(470, 38)
$script:BotCheck.Enabled = $false
$script:BotCheck.Location = New-Object System.Drawing.Point(520, 26)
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
$script:LlmCheck.Size = New-Object System.Drawing.Size(470, 38)
$script:LlmCheck.Location = New-Object System.Drawing.Point(275, 70)
Set-ToggleVisual $script:LlmCheck 'LLM · Qwen 3B · :8080' 'Off'
$group.Controls.Add($script:LlmCheck)

$stopButton = New-Object System.Windows.Forms.Button
$stopButton.Text = 'Остановить всё'
$stopButton.Location = New-Object System.Drawing.Point(850, 160)
$stopButton.Size = New-Object System.Drawing.Size(170, 42)
$overviewPage.Controls.Add($stopButton)

$chatGroup = New-Object System.Windows.Forms.GroupBox
$chatGroup.Text = 'Тестовая команда боту через чат'
$chatGroup.Location = New-Object System.Drawing.Point(20, 215)
$chatGroup.Size = New-Object System.Drawing.Size(1020, 84)
$overviewPage.Controls.Add($chatGroup)

$script:ChatInput = New-Object System.Windows.Forms.TextBox
$script:ChatInput.Location = New-Object System.Drawing.Point(16, 32)
$script:ChatInput.Size = New-Object System.Drawing.Size(820, 24)
$script:ChatInput.MaxLength = 180
$chatGroup.Controls.Add($script:ChatInput)

$sendButton = New-Object System.Windows.Forms.Button
$sendButton.Text = 'Передать боту'
$sendButton.Location = New-Object System.Drawing.Point(855, 28)
$sendButton.Size = New-Object System.Drawing.Size(132, 30)
$chatGroup.Controls.Add($sendButton)

$hint = New-Object System.Windows.Forms.Label
$hint.Text = 'Примеры: бот добудь дерево  |  бот копай вниз  |  бот прыгни'
$hint.Location = New-Object System.Drawing.Point(20, 315)
$hint.Size = New-Object System.Drawing.Size(1000, 22)
$overviewPage.Controls.Add($hint)

$script:StatusLabel = New-Object System.Windows.Forms.Label
$script:StatusLabel.Text = 'Статус: компоненты выключены'
$script:StatusLabel.Font = New-Object System.Drawing.Font('Segoe UI Semibold', 9)
$script:StatusLabel.Location = New-Object System.Drawing.Point(20, 345)
$script:StatusLabel.Size = New-Object System.Drawing.Size(1000, 22)
$overviewPage.Controls.Add($script:StatusLabel)

$script:LogBox = New-Object System.Windows.Forms.RichTextBox
$script:LogBox.Location = New-Object System.Drawing.Point(20, 58)
$script:LogBox.Size = New-Object System.Drawing.Size(1020, 610)
$script:LogBox.ReadOnly = $true
$script:LogBox.DetectUrls = $false
$script:LogBox.WordWrap = $false
$script:LogBox.Font = New-Object System.Drawing.Font('Consolas', 8.5)
$logsPage.Controls.Add($script:LogBox)

$script:LogBox.Anchor = [System.Windows.Forms.AnchorStyles]::Top -bor [System.Windows.Forms.AnchorStyles]::Bottom -bor [System.Windows.Forms.AnchorStyles]::Left -bor [System.Windows.Forms.AnchorStyles]::Right
$script:LogSource = New-Object System.Windows.Forms.ComboBox
$script:LogSource.DropDownStyle = [System.Windows.Forms.ComboBoxStyle]::DropDownList
[void]$script:LogSource.Items.AddRange(@('Все события', 'Логи бота', 'TShock', 'LLM', 'Панель'))
$script:LogSource.SelectedIndex = 0
$script:LogSource.Location = New-Object System.Drawing.Point(20, 18)
$script:LogSource.Size = New-Object System.Drawing.Size(220, 28)
$logsPage.Controls.Add($script:LogSource)
$openLogsButton = New-Object System.Windows.Forms.Button
$openLogsButton.Text = 'Открыть папку логов'
$openLogsButton.Location = New-Object System.Drawing.Point(255, 16)
$openLogsButton.Size = New-Object System.Drawing.Size(170, 30)
$logsPage.Controls.Add($openLogsButton)

$script:TShockConsoleBox = New-Object System.Windows.Forms.RichTextBox
$script:TShockConsoleBox.Location = New-Object System.Drawing.Point(20, 18)
$script:TShockConsoleBox.Size = New-Object System.Drawing.Size(1020, 540)
$script:TShockConsoleBox.Anchor = [System.Windows.Forms.AnchorStyles]::Top -bor [System.Windows.Forms.AnchorStyles]::Bottom -bor [System.Windows.Forms.AnchorStyles]::Left -bor [System.Windows.Forms.AnchorStyles]::Right
$script:TShockConsoleBox.ReadOnly = $true
$script:TShockConsoleBox.DetectUrls = $false
$script:TShockConsoleBox.WordWrap = $false
$script:TShockConsoleBox.Font = New-Object System.Drawing.Font('Consolas', 9)
$consolePage.Controls.Add($script:TShockConsoleBox)
$script:TShockCommandInput = New-Object System.Windows.Forms.TextBox
$script:TShockCommandInput.Location = New-Object System.Drawing.Point(20, 575)
$script:TShockCommandInput.Size = New-Object System.Drawing.Size(870, 28)
$script:TShockCommandInput.Anchor = [System.Windows.Forms.AnchorStyles]::Bottom -bor [System.Windows.Forms.AnchorStyles]::Left -bor [System.Windows.Forms.AnchorStyles]::Right
$consolePage.Controls.Add($script:TShockCommandInput)
$script:TShockSendButton = New-Object System.Windows.Forms.Button
$script:TShockSendButton.Text = 'Выполнить'
$script:TShockSendButton.Location = New-Object System.Drawing.Point(905, 572)
$script:TShockSendButton.Size = New-Object System.Drawing.Size(135, 32)
$script:TShockSendButton.Anchor = [System.Windows.Forms.AnchorStyles]::Bottom -bor [System.Windows.Forms.AnchorStyles]::Right
$consolePage.Controls.Add($script:TShockSendButton)
$consoleHint = New-Object System.Windows.Forms.Label
$consoleHint.Text = 'Любые команды TShock: /help, /who, /bot list, /bot tasks, /bt status 0. Enter — выполнить, ↑/↓ — история.'
$consoleHint.Location = New-Object System.Drawing.Point(20, 615)
$consoleHint.Size = New-Object System.Drawing.Size(1000, 28)
$consolePage.Controls.Add($consoleHint)

$script:TaskGrid = New-Object System.Windows.Forms.DataGridView
$script:TaskGrid.Location = New-Object System.Drawing.Point(20, 20)
$script:TaskGrid.Size = New-Object System.Drawing.Size(1020, 560)
$script:TaskGrid.Anchor = [System.Windows.Forms.AnchorStyles]::Top -bor [System.Windows.Forms.AnchorStyles]::Bottom -bor [System.Windows.Forms.AnchorStyles]::Left -bor [System.Windows.Forms.AnchorStyles]::Right
$script:TaskGrid.ReadOnly = $true
$script:TaskGrid.AllowUserToAddRows = $false
$script:TaskGrid.AllowUserToDeleteRows = $false
$script:TaskGrid.AllowUserToResizeRows = $false
$script:TaskGrid.MultiSelect = $false
$script:TaskGrid.SelectionMode = [System.Windows.Forms.DataGridViewSelectionMode]::FullRowSelect
$script:TaskGrid.RowHeadersVisible = $false
$script:TaskGrid.AutoSizeColumnsMode = [System.Windows.Forms.DataGridViewAutoSizeColumnsMode]::Fill
foreach ($column in @(
    @('Index', '#', 35), @('Name', 'Бот', 90), @('Presence', 'Состояние', 100),
    @('Order', 'Задача', 115), @('State', 'Исполнение', 105), @('Position', 'Позиция', 65),
    @('Goal', 'Цель', 150), @('Stage', 'Этап', 80)
)) {
    $col = New-Object System.Windows.Forms.DataGridViewTextBoxColumn
    $col.Name = $column[0]
    $col.HeaderText = $column[1]
    $col.FillWeight = [single]$column[2]
    [void]$script:TaskGrid.Columns.Add($col)
}
$tasksPage.Controls.Add($script:TaskGrid)
$script:TaskStatusLabel = New-Object System.Windows.Forms.Label
$script:TaskStatusLabel.Text = 'Список задач ещё не загружен.'
$script:TaskStatusLabel.Location = New-Object System.Drawing.Point(20, 595)
$script:TaskStatusLabel.Size = New-Object System.Drawing.Size(520, 28)
$script:TaskStatusLabel.Anchor = [System.Windows.Forms.AnchorStyles]::Bottom -bor [System.Windows.Forms.AnchorStyles]::Left
$tasksPage.Controls.Add($script:TaskStatusLabel)
$refreshTasksButton = New-Object System.Windows.Forms.Button
$refreshTasksButton.Text = 'Обновить задачи'
$refreshTasksButton.Location = New-Object System.Drawing.Point(720, 590)
$refreshTasksButton.Size = New-Object System.Drawing.Size(145, 34)
$refreshTasksButton.Anchor = [System.Windows.Forms.AnchorStyles]::Bottom -bor [System.Windows.Forms.AnchorStyles]::Right
$tasksPage.Controls.Add($refreshTasksButton)
$stopTaskButton = New-Object System.Windows.Forms.Button
$stopTaskButton.Text = 'Остановить задачу'
$stopTaskButton.Location = New-Object System.Drawing.Point(875, 590)
$stopTaskButton.Size = New-Object System.Drawing.Size(165, 34)
$stopTaskButton.Anchor = [System.Windows.Forms.AnchorStyles]::Bottom -bor [System.Windows.Forms.AnchorStyles]::Right
$tasksPage.Controls.Add($stopTaskButton)

$findServerButton = New-Object System.Windows.Forms.Button
$findServerButton.Text = 'Найти работающий TShock'
$findServerButton.Location = New-Object System.Drawing.Point(20, 400)
$findServerButton.Size = New-Object System.Drawing.Size(210, 34)
$overviewPage.Controls.Add($findServerButton)
$logPathLabel = New-Object System.Windows.Forms.Label
$logPathLabel.Text = "Логи: $($script:LogDirectory)"
$logPathLabel.Location = New-Object System.Drawing.Point(20, 450)
$logPathLabel.Size = New-Object System.Drawing.Size(1000, 24)
$overviewPage.Controls.Add($logPathLabel)

$script:TShockCheck.Add_CheckedChanged({
    if ($script:MuteToggleEvents) { return }
    Invoke-PanelSafely -Operation 'TShock toggle' -Action {
        Write-PanelDiagnostic "TSHOCK TOGGLE EVENT: checked=$($script:TShockCheck.Checked)"
        if ($script:TShockCheck.Checked) { Start-TShock }
        else {
            if ($script:BotCheck.Checked) { Set-CheckState $script:BotCheck $false; Stop-Bot }
            if (Stop-TShock) { Add-PanelLog 'Переключатель TShock выключен.' }
            else {
                $caption = if (-not $script:ExternalServerVerified) { 'TShock · НЕ ПРОВЕРЕН' } elseif ($script:ExternalServerRestToken) { 'TShock · ПОДХВАЧЕН' } else { 'TShock · СТАРЫЙ ЗАПУСК' }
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
$sendButton.Add_Click({
    Invoke-PanelSafely -Operation 'Send bot command' -Action {
    $message = $script:ChatInput.Text.Trim()
    if ([string]::IsNullOrWhiteSpace($message)) { return }
    if (-not $script:BotCheck.Checked -or -not (Get-ActiveTShockRestSettings)) {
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
$openLogsButton.Add_Click({ Start-Process explorer.exe -ArgumentList $script:LogDirectory })
$findServerButton.Add_Click({
    Invoke-PanelSafely -Operation 'Find existing TShock' -Action {
        if (-not (Test-ProcessRunning $script:ServerProcess) -and -not (Test-ProcessRunning $script:ExternalServerProcess)) {
            [void](Get-ExternalTShockProcess)
        }
        if (Get-ActiveTShockRestSettings) { Add-PanelLog 'TShock найден и привязан к панели.' }
        else { Add-PanelLog 'Работающий TShock с проверяемым REST-токеном не найден.' }
    }
})
$script:LogSource.Add_SelectedIndexChanged({ $script:LastLogViewerKey = ''; Update-LogViewer })
$tabs.Add_SelectedIndexChanged({
    if ($tabs.SelectedTab -eq $tasksPage) { $script:NextTaskRefreshUtc = [DateTime]::MinValue }
    elseif ($tabs.SelectedTab -eq $logsPage) { $script:LastLogViewerKey = ''; Update-LogViewer }
})
$refreshTasksButton.Add_Click({
    $script:NextTaskRefreshUtc = [DateTime]::UtcNow.AddSeconds(4)
    [void](Send-ServerCommand 'bot tasks' 'tasks')
})
$stopTaskButton.Add_Click({
    if ($script:TaskGrid.SelectedRows.Count -eq 0) {
        $script:TaskStatusLabel.Text = 'Сначала выбери бота в таблице.'
        return
    }
    $row = $script:TaskGrid.SelectedRows[0]
    $index = [string]$row.Cells['Index'].Value
    $name = [string]$row.Cells['Name'].Value
    if ($index -match '^\d+$timer = New-Object System.Windows.Forms.Timer
$timer.Interval = 1000
$timer.Add_Tick({
    try {
    Read-NewLogLines -Path $script:ServerLogPath -Position ([ref]$script:ServerLogPosition) -Prefix '[TShock]'
    Read-NewLogLines -Path $script:LlmLogPath -Position ([ref]$script:LlmLogPosition) -Prefix '[LLM]'

    if ($script:ExternalServerProcess -and -not (Test-ProcessRunning $script:ExternalServerProcess)) {
        if ($script:ExternalServerInstanceKey) {
            $script:RetiredExternalServerInstances[$script:ExternalServerInstanceKey] = $true
        }
        Add-PanelLog 'Подхваченный TShock завершился.'
        try { $script:ExternalServerProcess.Dispose() } catch { }
        $script:ExternalServerProcess = $null
        $script:ExternalServerInstanceKey = $null
        $script:ExternalServerVerified = $false
        $script:ExternalServerRestToken = $null
        $script:ExternalServerRestPort = 7878
        $script:ServerReady = $false
    }
    if (-not (Test-ProcessRunning $script:ServerProcess) -and -not (Test-ProcessRunning $script:ExternalServerProcess)) {
        [void](Get-ExternalTShockProcess)
    }

    if ($script:ServerProcess -and $script:ServerProcess.HasExited) {
        Add-PanelLog "TShock завершился с кодом $($script:ServerProcess.ExitCode)."
        try { $script:ServerProcess.Dispose() } catch { }
        $script:ServerProcess = $null
        Release-TShockStartLease
        $script:ServerRestToken = $null
        $script:ServerRestPort = 7878
        $script:ServerReady = $false
        $script:BotName = $null
        $script:BotPending = $false
        $script:BotClientJoined = $false
        $script:StopBotWhenStarted = $false
        Set-CheckState $script:TShockCheck $false
        Set-CheckState $script:BotCheck $false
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
    $script:BotCheck.Enabled = $script:ServerReady -and [bool](Get-ActiveTShockRestSettings)
    $serverText = if (Test-ProcessRunning $script:ServerProcess) { if ($script:ServerReady) { 'готов' } else { 'загружается' } } elseif ($externalServerRunning -and $script:ExternalServerVerified -and $script:ExternalServerRestToken) { 'подхвачен, REST доступен' } elseif ($externalServerRunning -and $script:ExternalServerVerified) { 'старый запуск без REST' } elseif ($externalServerRunning) { 'процесс не проверен' } else { 'выключен' }
    $botText = if ($script:BotName -and $script:BotClientJoined) { "подключён ($($script:BotName))" } elseif ($script:BotName) { "клиент запускается ($($script:BotName))" } elseif ($script:BotPending) { 'запуск...' } else { 'выключен' }
    $llmText = if ($llmReady) { 'готова' } elseif (Test-ProcessRunning $script:LlmProcess) { 'загружается' } else { 'выключена' }
    $serverToggleState = if ($externalServerRunning) { 'On' } elseif (-not (Test-ProcessRunning $script:ServerProcess)) { 'Off' } elseif ($script:ServerReady) { 'On' } else { 'Starting' }
    $serverToggleCaption = if ($externalServerRunning -and $script:ExternalServerVerified -and $script:ExternalServerRestToken) { 'TShock · ПОДХВАЧЕН' } elseif ($externalServerRunning -and $script:ExternalServerVerified) { 'TShock · СТАРЫЙ ЗАПУСК' } elseif ($externalServerRunning) { 'TShock · НЕ ПРОВЕРЕН' } else { 'TShock · 127.0.0.1:7777' }
    $botToggleState = if ($script:BotPending -or ($script:BotName -and -not $script:BotClientJoined)) { 'Starting' } elseif ($script:BotName) { 'On' } else { 'Off' }
    $llmToggleState = if ($llmReady) { 'On' } elseif (Test-ProcessRunning $script:LlmProcess) { 'Starting' } else { 'Off' }
    $llmToggleCaption = if ($script:ExternalLlm) { 'LLM · НЕ ПРОВЕРЕНА' } else { 'LLM · Qwen 3B · :8080' }
    Set-ToggleVisual $script:TShockCheck $serverToggleCaption $serverToggleState
    Set-ToggleVisual $script:BotCheck 'Игровой бот · /bot add' $botToggleState
    Set-ToggleVisual $script:LlmCheck $llmToggleCaption $llmToggleState
    $script:StatusLabel.Text = "TShock: $serverText    Бот: $botText    LLM: $llmText"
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
        'Остановить игрового бота, LLM и TShock? Сервер завершится через REST с сохранением мира.',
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
 -and [int]$index -ge 0) {
        [void](Send-ServerCommand ("bt idle " + $index) 'general')
    }
    elseif ($name) {
        [void](Send-ServerCommand ("bt idle-name " + $name) 'general')
    }
    $script:TaskStatusLabel.Text = "Отправлена остановка задачи: $name"
})
$script:TShockSendButton.Add_Click({
    $command = $script:TShockCommandInput.Text.Trim()
    if ([string]::IsNullOrWhiteSpace($command)) { return }
    [void](Send-ServerCommand $command 'console')
    if ($script:CommandHistory.Count -eq 0 -or $script:CommandHistory[$script:CommandHistory.Count - 1] -ne $command) {
        [void]$script:CommandHistory.Add($command)
    }
    if ($script:CommandHistory.Count -gt 100) { $script:CommandHistory.RemoveAt(0) }
    $script:CommandHistoryIndex = -1
    $script:TShockCommandInput.Clear()
    $script:TShockCommandInput.Focus()
})
$script:TShockCommandInput.Add_KeyDown({
    if ($_.KeyCode -eq [System.Windows.Forms.Keys]::Enter) {
        $script:TShockSendButton.PerformClick()
        $_.SuppressKeyPress = $true
    }
    elseif ($_.KeyCode -eq [System.Windows.Forms.Keys]::Up -and $script:CommandHistory.Count -gt 0) {
        if ($script:CommandHistoryIndex -lt 0) { $script:CommandHistoryIndex = $script:CommandHistory.Count - 1 }
        elseif ($script:CommandHistoryIndex -gt 0) { $script:CommandHistoryIndex-- }
        $script:TShockCommandInput.Text = [string]$script:CommandHistory[$script:CommandHistoryIndex]
        $script:TShockCommandInput.SelectionStart = $script:TShockCommandInput.TextLength
        $_.SuppressKeyPress = $true
    }
    elseif ($_.KeyCode -eq [System.Windows.Forms.Keys]::Down -and $script:CommandHistoryIndex -ge 0) {
        if ($script:CommandHistoryIndex -lt ($script:CommandHistory.Count - 1)) {
            $script:CommandHistoryIndex++
            $script:TShockCommandInput.Text = [string]$script:CommandHistory[$script:CommandHistoryIndex]
        }
        else {
            $script:CommandHistoryIndex = -1
            $script:TShockCommandInput.Clear()
        }
        $script:TShockCommandInput.SelectionStart = $script:TShockCommandInput.TextLength
        $_.SuppressKeyPress = $true
    }
})

$timer = New-Object System.Windows.Forms.Timer
$timer.Interval = 1000
$timer.Add_Tick({
    try {
    Read-NewLogLines -Path $script:ServerLogPath -Position ([ref]$script:ServerLogPosition) -Prefix '[TShock]'
    Read-NewLogLines -Path $script:LlmLogPath -Position ([ref]$script:LlmLogPosition) -Prefix '[LLM]'

    if ($script:ExternalServerProcess -and -not (Test-ProcessRunning $script:ExternalServerProcess)) {
        if ($script:ExternalServerInstanceKey) {
            $script:RetiredExternalServerInstances[$script:ExternalServerInstanceKey] = $true
        }
        Add-PanelLog 'Подхваченный TShock завершился.'
        try { $script:ExternalServerProcess.Dispose() } catch { }
        $script:ExternalServerProcess = $null
        $script:ExternalServerInstanceKey = $null
        $script:ExternalServerVerified = $false
        $script:ExternalServerRestToken = $null
        $script:ExternalServerRestPort = 7878
        $script:ServerReady = $false
    }
    if (-not (Test-ProcessRunning $script:ServerProcess) -and -not (Test-ProcessRunning $script:ExternalServerProcess)) {
        [void](Get-ExternalTShockProcess)
    }

    if ($script:ServerProcess -and $script:ServerProcess.HasExited) {
        Add-PanelLog "TShock завершился с кодом $($script:ServerProcess.ExitCode)."
        try { $script:ServerProcess.Dispose() } catch { }
        $script:ServerProcess = $null
        Release-TShockStartLease
        $script:ServerRestToken = $null
        $script:ServerRestPort = 7878
        $script:ServerReady = $false
        $script:BotName = $null
        $script:BotPending = $false
        $script:BotClientJoined = $false
        $script:StopBotWhenStarted = $false
        Set-CheckState $script:TShockCheck $false
        Set-CheckState $script:BotCheck $false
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
    $script:BotCheck.Enabled = $script:ServerReady -and [bool](Get-ActiveTShockRestSettings)
    $serverText = if (Test-ProcessRunning $script:ServerProcess) { if ($script:ServerReady) { 'готов' } else { 'загружается' } } elseif ($externalServerRunning -and $script:ExternalServerVerified -and $script:ExternalServerRestToken) { 'подхвачен, REST доступен' } elseif ($externalServerRunning -and $script:ExternalServerVerified) { 'старый запуск без REST' } elseif ($externalServerRunning) { 'процесс не проверен' } else { 'выключен' }
    $botText = if ($script:BotName -and $script:BotClientJoined) { "подключён ($($script:BotName))" } elseif ($script:BotName) { "клиент запускается ($($script:BotName))" } elseif ($script:BotPending) { 'запуск...' } else { 'выключен' }
    $llmText = if ($llmReady) { 'готова' } elseif (Test-ProcessRunning $script:LlmProcess) { 'загружается' } else { 'выключена' }
    $serverToggleState = if ($externalServerRunning) { 'On' } elseif (-not (Test-ProcessRunning $script:ServerProcess)) { 'Off' } elseif ($script:ServerReady) { 'On' } else { 'Starting' }
    $serverToggleCaption = if ($externalServerRunning -and $script:ExternalServerVerified -and $script:ExternalServerRestToken) { 'TShock · ПОДХВАЧЕН' } elseif ($externalServerRunning -and $script:ExternalServerVerified) { 'TShock · СТАРЫЙ ЗАПУСК' } elseif ($externalServerRunning) { 'TShock · НЕ ПРОВЕРЕН' } else { 'TShock · 127.0.0.1:7777' }
    $botToggleState = if ($script:BotPending -or ($script:BotName -and -not $script:BotClientJoined)) { 'Starting' } elseif ($script:BotName) { 'On' } else { 'Off' }
    $llmToggleState = if ($llmReady) { 'On' } elseif (Test-ProcessRunning $script:LlmProcess) { 'Starting' } else { 'Off' }
    $llmToggleCaption = if ($script:ExternalLlm) { 'LLM · НЕ ПРОВЕРЕНА' } else { 'LLM · Qwen 3B · :8080' }
    Set-ToggleVisual $script:TShockCheck $serverToggleCaption $serverToggleState
    Set-ToggleVisual $script:BotCheck 'Игровой бот · /bot add' $botToggleState
    Set-ToggleVisual $script:LlmCheck $llmToggleCaption $llmToggleState
    $script:StatusLabel.Text = "TShock: $serverText    Бот: $botText    LLM: $llmText"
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
        'Остановить игрового бота, LLM и TShock? Сервер завершится через REST с сохранением мира.',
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

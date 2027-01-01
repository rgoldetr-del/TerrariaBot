#requires -Version 5.1
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing

$script:StartupLogPath = Join-Path $env:TEMP 'TerrariaBot-panel-startup.log'
trap {
    $fatalText = $_.Exception.ToString()
    try {
        $stamp = Get-Date -Format 'yyyy-MM-ddTHH:mm:ss.fff'
        [System.IO.File]::AppendAllText(
            $script:StartupLogPath,
            "[$stamp] FATAL PANEL STARTUP: " + $fatalText + [Environment]::NewLine + [Environment]::NewLine,
            [System.Text.Encoding]::UTF8)
    } catch { }
    try {
        [System.Windows.Forms.MessageBox]::Show(
            ('Не удалось открыть панель TerrariaBot.' + [Environment]::NewLine + [Environment]::NewLine + $fatalText + [Environment]::NewLine + [Environment]::NewLine + 'Журнал ошибки: ' + $script:StartupLogPath),
            'Ошибка запуска TerrariaBot',
            [System.Windows.Forms.MessageBoxButtons]::OK,
            [System.Windows.Forms.MessageBoxIcon]::Error
        ) | Out-Null
    } catch {
        try { [Console]::Error.WriteLine($fatalText) } catch { }
    }
    break
}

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
$script:DevelopmentSliderDirty = $false
$script:ApplyingDevelopmentSliderResponse = $false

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

$uiHelperPath = Join-Path $PSScriptRoot 'TerrariaBotPanelUi.cs'
try {
    if (-not ('TerrariaBotPanelUi.CardToggle' -as [type])) {
        Add-Type -Path $uiHelperPath -ReferencedAssemblies 'System.Windows.Forms', 'System.Drawing' -ErrorAction Stop
    }
}
catch {
    Write-PanelDiagnostic ("UI HELPER COMPILE ERROR: " + $_.Exception.ToString())
    throw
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
    param(
        $Control,
        [string]$Caption,
        [ValidateSet('Off', 'Starting', 'On')][string]$State,
        [string]$StatusText = '',
        [string]$SubtitleText = ''
    )
    switch ($State) {
        'On' {
            Set-CheckState $Control $true
            $numericState = 2
            if ([string]::IsNullOrWhiteSpace($StatusText)) { $StatusText = 'Работает' }
        }
        'Starting' {
            Set-CheckState $Control $true
            $numericState = 1
            if ([string]::IsNullOrWhiteSpace($StatusText)) { $StatusText = 'Запускается…' }
        }
        default {
            Set-CheckState $Control $false
            $numericState = 0
            if ([string]::IsNullOrWhiteSpace($StatusText)) { $StatusText = 'Выключено' }
        }
    }
    if ($Control -is [TerrariaBotPanelUi.CardToggle]) {
        if (-not [string]::IsNullOrEmpty($Caption)) { $Control.Title = $Caption }
        if (-not [string]::IsNullOrEmpty($SubtitleText)) { $Control.Subtitle = $SubtitleText }
        $Control.StatusState = $numericState
        $Control.StatusText = $StatusText
        $Control.Invalidate()
        return
    }
    $Control.Text = "$Caption`r`n$($StatusText.ToUpperInvariant())"
    switch ($State) {
        'On' { $Control.BackColor = [System.Drawing.Color]::PaleGreen; $Control.ForeColor = [System.Drawing.Color]::DarkGreen }
        'Starting' { $Control.BackColor = [System.Drawing.Color]::LightGoldenrodYellow; $Control.ForeColor = [System.Drawing.Color]::DarkGoldenrod }
        default { $Control.BackColor = [System.Drawing.Color]::Gainsboro; $Control.ForeColor = [System.Drawing.Color]::DimGray }
    }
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

function Update-DevelopmentSliderLabel {
    if (-not $script:DevelopmentTrackBar -or -not $script:DevelopmentValueLabel) { return }
    $value = [int]$script:DevelopmentTrackBar.Value
    if ($value -eq 0) {
        $script:DevelopmentValueLabel.Text = '0% · Пауза'
    }
    elseif ($value -eq 100) {
        $script:DevelopmentValueLabel.Text = '100% · Максимум'
    }
    else {
        $script:DevelopmentValueLabel.Text = "$value% · Активность"
    }
}

function Update-DevelopmentSliderFromResponse {
    param([string]$Text)
    foreach ($rawLine in ($Text -split '\r?\n')) {
        $markerIndex = $rawLine.IndexOf('DEVELOPMENT|', [StringComparison]::Ordinal)
        if ($markerIndex -lt 0) { continue }
        $valueText = $rawLine.Substring($markerIndex + 'DEVELOPMENT|'.Length).Trim()
        if ($valueText -match '^(?<value>\d{1,3})') {
            $value = [Math]::Max(0, [Math]::Min(100, [int]$Matches.value))
            if ($script:DevelopmentTrackBar -and
                (-not $script:DevelopmentSliderDirty -or $script:DevelopmentTrackBar.Value -eq $value)) {
                $script:DevelopmentSliderDirty = $false
                $script:ApplyingDevelopmentSliderResponse = $true
                try { $script:DevelopmentTrackBar.Value = $value }
                finally { $script:ApplyingDevelopmentSliderResponse = $false }
                Update-DevelopmentSliderLabel
                $script:TaskStatusLabel.Text = "Автономное развитие: $value%"
            }
            elseif ($script:DevelopmentSliderDirty) {
                $script:TaskStatusLabel.Text = "Не применено: $($script:DevelopmentTrackBar.Value)% · нажми «Применить»."
            }
            return
        }
    }
    if (-not $script:DevelopmentSliderDirty) {
        $script:TaskStatusLabel.Text = 'Сервер не вернул значение развития.'
    }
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
            if ($pending.Purpose -eq 'development') { $script:TaskStatusLabel.Text = "Не удалось применить развитие: $details" }
            continue
        }
        $responseText = Get-TShockResponseText $result.Body
        if ($pending.Purpose -eq 'console') {
            if ([string]::IsNullOrWhiteSpace($responseText)) { Append-TShockConsole 'Команда отправлена; сервер не вернул текстовый ответ.' }
            else { Append-TShockConsole $responseText }
        }
        elseif ($pending.Purpose -eq 'tasks') { Update-TaskGridFromResponse $responseText }
        elseif ($pending.Purpose -eq 'development') { Update-DevelopmentSliderFromResponse $responseText }
        Add-PanelLog "TShock принял команду: $($pending.Command)"
    }
}

function Send-ServerCommand {
    param([string]$Command, [string]$Purpose = 'general')
    $settings = Get-ActiveTShockRestSettings
    if (-not $settings) {
        $message = 'Команда не отправлена: панель не подключена к TShock с REST-токеном. Запусти TShock переключателем на вкладке «Обзор» и дождись статуса «готов».'
        Add-PanelLog $message
        if ($Purpose -eq 'console') { Append-TShockConsole $message }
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
            Set-ToggleVisual $script:TShockCheck 'TShock' 'On' 'Не проверен' 'Процесс не подтверждён'
        } elseif ($script:ExternalServerRestToken) {
            Set-ToggleVisual $script:TShockCheck 'TShock' 'On' 'Подхвачен' 'REST-управление восстановлено'
        } else {
            Set-ToggleVisual $script:TShockCheck 'TShock' 'On' 'Старый запуск' 'Запущен без REST-токена'
        }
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

# ===================== UI =====================
$script:UiBg = [System.Drawing.Color]::FromArgb(241, 245, 249)
$script:UiSurface = [System.Drawing.Color]::White
$script:UiBorder = [System.Drawing.Color]::FromArgb(226, 232, 240)
$script:UiText = [System.Drawing.Color]::FromArgb(15, 23, 42)
$script:UiMuted = [System.Drawing.Color]::FromArgb(100, 116, 139)
$script:UiAccent = [System.Drawing.Color]::FromArgb(37, 99, 235)
$script:UiDanger = [System.Drawing.Color]::FromArgb(220, 38, 38)
$script:UiConsoleBg = [System.Drawing.Color]::FromArgb(15, 23, 42)
$script:UiConsoleFg = [System.Drawing.Color]::FromArgb(226, 232, 240)

$script:FontTitle = New-Object System.Drawing.Font('Segoe UI Semibold', 18)
$script:FontSubtitle = New-Object System.Drawing.Font('Segoe UI', 9.5)
$script:FontSection = New-Object System.Drawing.Font('Segoe UI Semibold', 9)
$script:FontCardTitle = New-Object System.Drawing.Font('Segoe UI Semibold', 11)
$script:FontBody = New-Object System.Drawing.Font('Segoe UI', 9.5)
$script:FontBodySemibold = New-Object System.Drawing.Font('Segoe UI Semibold', 9.5)
$script:FontSmall = New-Object System.Drawing.Font('Segoe UI', 8.5)
$script:FontInput = New-Object System.Drawing.Font('Segoe UI', 10.5)
$script:FontMono = New-Object System.Drawing.Font('Consolas', 9.5)

function New-UiLabel {
    param(
        [string]$Text,
        [System.Drawing.Font]$Font,
        [System.Drawing.Color]$Color,
        [System.Drawing.ContentAlignment]$Align = [System.Drawing.ContentAlignment]::MiddleLeft
    )
    $label = New-Object System.Windows.Forms.Label
    $label.Text = $Text
    $label.Font = $Font
    $label.ForeColor = $Color
    $label.BackColor = [System.Drawing.Color]::Transparent
    $label.TextAlign = $Align
    $label.AutoEllipsis = $true
    $label.Margin = New-Object System.Windows.Forms.Padding(0)
    return $label
}

function New-UiButton {
    param(
        [string]$Text,
        [System.Drawing.Color]$Back,
        [System.Drawing.Color]$Fore,
        [System.Drawing.Color]$Border = [System.Drawing.Color]::Empty,
        [int]$Width = 160,
        [int]$Height = 36,
        [System.Drawing.Font]$Font = $null
    )
    $button = New-Object TerrariaBotPanelUi.RoundedButton
    $button.Text = $Text
    $button.Size = New-Object System.Drawing.Size($Width, $Height)
    $button.BackColor = $Back
    $button.ForeColor = $Fore
    $button.BorderColor = $Border
    $button.Margin = New-Object System.Windows.Forms.Padding(0)
    if ($null -ne $Font) { $button.Font = $Font }
    return $button
}

function New-UiCard {
    param([string]$Title, [string]$Subtitle, [System.Drawing.Color]$Accent)
    $card = New-Object TerrariaBotPanelUi.CardToggle
    $card.Title = $Title
    $card.Subtitle = $Subtitle
    $card.AccentColor = $Accent
    $card.Dock = [System.Windows.Forms.DockStyle]::Fill
    $card.Margin = New-Object System.Windows.Forms.Padding(0, 0, 10, 10)
    return $card
}

function Add-UiColumn {
    param($Layout, [System.Windows.Forms.SizeType]$Type, [single]$Value)
    [void]$Layout.ColumnStyles.Add((New-Object System.Windows.Forms.ColumnStyle($Type, $Value)))
}

function Add-UiRow {
    param($Layout, [System.Windows.Forms.SizeType]$Type, [single]$Value)
    [void]$Layout.RowStyles.Add((New-Object System.Windows.Forms.RowStyle($Type, $Value)))
}

function Update-NavSelection {
    if (-not $script:NavButtons -or -not $script:Tabs) { return }
    $selected = $script:Tabs.SelectedIndex
    foreach ($navButton in $script:NavButtons) {
        if ([int]$navButton.Tag -eq $selected) {
            $navButton.BackColor = $script:UiAccent
            $navButton.ForeColor = [System.Drawing.Color]::White
            $navButton.BorderColor = $script:UiAccent
        }
        else {
            $navButton.BackColor = $script:UiSurface
            $navButton.ForeColor = [System.Drawing.Color]::FromArgb(71, 85, 105)
            $navButton.BorderColor = $script:UiBorder
        }
        $navButton.Invalidate()
    }
}

function Update-StatusChip {
    param($Chip, [string]$Name, [string]$Value, [ValidateSet('Off', 'Starting', 'On')][string]$State)
    if (-not $Chip) { return }
    $dotColor = [System.Drawing.Color]::FromArgb(148, 163, 184)
    if ($State -eq 'On') { $dotColor = [System.Drawing.Color]::FromArgb(74, 222, 128) }
    elseif ($State -eq 'Starting') { $dotColor = [System.Drawing.Color]::FromArgb(251, 191, 36) }
    $newText = "$Name`: $Value"
    if ($Chip.Text -ne $newText) { $Chip.Text = $newText }
    $Chip.DotColor = $dotColor
    $Chip.Invalidate()
}

$script:Form = New-Object System.Windows.Forms.Form
$script:Form.Text = 'TerrariaBot — панель управления'
$script:Form.StartPosition = 'CenterScreen'
$script:Form.Size = New-Object System.Drawing.Size(1200, 860)
$script:Form.MinimumSize = New-Object System.Drawing.Size(940, 640)
$script:Form.BackColor = $script:UiBg
$script:Form.Font = New-Object System.Drawing.Font('Segoe UI', 9.5)
$script:Form.MaximizeBox = $true

# ---------- Header ----------
$header = New-Object System.Windows.Forms.Panel
$header.Dock = [System.Windows.Forms.DockStyle]::Top
$header.Height = 78
$header.BackColor = [System.Drawing.Color]::FromArgb(15, 23, 42)
$script:Form.Controls.Add($header)

$headerLayout = New-Object System.Windows.Forms.TableLayoutPanel
$headerLayout.Dock = [System.Windows.Forms.DockStyle]::Fill
$headerLayout.ColumnCount = 2
$headerLayout.RowCount = 1
$headerLayout.BackColor = $header.BackColor
$headerLayout.Padding = New-Object System.Windows.Forms.Padding(24, 12, 20, 12)
Add-UiColumn $headerLayout ([System.Windows.Forms.SizeType]::Percent) 100
Add-UiColumn $headerLayout ([System.Windows.Forms.SizeType]::AutoSize) 0
Add-UiRow $headerLayout ([System.Windows.Forms.SizeType]::Percent) 100
$header.Controls.Add($headerLayout)

$headerTextPanel = New-Object System.Windows.Forms.Panel
$headerTextPanel.Dock = [System.Windows.Forms.DockStyle]::Fill
$headerTextPanel.BackColor = [System.Drawing.Color]::Transparent
$headerLayout.Controls.Add($headerTextPanel, 0, 0)

$title = New-UiLabel 'TerrariaBot' $script:FontTitle ([System.Drawing.Color]::White)
$title.AutoSize = $false
$title.AutoEllipsis = $false
$title.Location = New-Object System.Drawing.Point(0, 0)
$title.Size = New-Object System.Drawing.Size(560, 32)
$headerTextPanel.Controls.Add($title)

$subtitle = New-UiLabel 'Управление TShock, игровым ботом и локальной LLM' $script:FontSubtitle ([System.Drawing.Color]::FromArgb(148, 163, 184))
$subtitle.AutoSize = $false
$subtitle.Location = New-Object System.Drawing.Point(2, 34)
$subtitle.Size = New-Object System.Drawing.Size(560, 20)
$headerTextPanel.Controls.Add($subtitle)

$chipPanel = New-Object System.Windows.Forms.FlowLayoutPanel
$chipPanel.Dock = [System.Windows.Forms.DockStyle]::Fill
$chipPanel.AutoSize = $true
$chipPanel.AutoSizeMode = [System.Windows.Forms.AutoSizeMode]::GrowAndShrink
$chipPanel.WrapContents = $false
$chipPanel.FlowDirection = [System.Windows.Forms.FlowDirection]::LeftToRight
$chipPanel.BackColor = [System.Drawing.Color]::Transparent
$chipPanel.Margin = New-Object System.Windows.Forms.Padding(0)
$headerLayout.Controls.Add($chipPanel, 1, 0)

$script:HeaderTShockChip = New-Object TerrariaBotPanelUi.StatusChip
$script:HeaderTShockChip.Font = New-Object System.Drawing.Font('Segoe UI Semibold', 9)
$script:HeaderTShockChip.Text = 'TShock: выключен'
$script:HeaderTShockChip.Margin = New-Object System.Windows.Forms.Padding(8, 12, 0, 0)
$chipPanel.Controls.Add($script:HeaderTShockChip)

$script:HeaderBotChip = New-Object TerrariaBotPanelUi.StatusChip
$script:HeaderBotChip.Font = New-Object System.Drawing.Font('Segoe UI Semibold', 9)
$script:HeaderBotChip.Text = 'Бот: выключен'
$script:HeaderBotChip.Margin = New-Object System.Windows.Forms.Padding(8, 12, 0, 0)
$chipPanel.Controls.Add($script:HeaderBotChip)

$script:HeaderLlmChip = New-Object TerrariaBotPanelUi.StatusChip
$script:HeaderLlmChip.Font = New-Object System.Drawing.Font('Segoe UI Semibold', 9)
$script:HeaderLlmChip.Text = 'LLM: выключена'
$script:HeaderLlmChip.Margin = New-Object System.Windows.Forms.Padding(8, 12, 0, 0)
$chipPanel.Controls.Add($script:HeaderLlmChip)

# ---------- Navigation bar ----------
$navBar = New-Object System.Windows.Forms.Panel
$navBar.Dock = [System.Windows.Forms.DockStyle]::Top
$navBar.Height = 56
$navBar.BackColor = $script:UiSurface
$script:Form.Controls.Add($navBar)

$navFlow = New-Object System.Windows.Forms.FlowLayoutPanel
$navFlow.Dock = [System.Windows.Forms.DockStyle]::Fill
$navFlow.FlowDirection = [System.Windows.Forms.FlowDirection]::LeftToRight
$navFlow.WrapContents = $false
$navFlow.Padding = New-Object System.Windows.Forms.Padding(16, 10, 16, 8)
$navFlow.BackColor = $script:UiSurface
$navBar.Controls.Add($navFlow)

$script:NavButtons = New-Object System.Collections.ArrayList
$navSpecs = @(
    @{ Text = 'Обзор'; Page = 0 },
    @{ Text = 'Консоль TShock'; Page = 1 },
    @{ Text = 'Задачи бота'; Page = 2 },
    @{ Text = 'Логи'; Page = 3 }
)
foreach ($navSpec in $navSpecs) {
    $navButton = New-UiButton $navSpec.Text $script:UiSurface ([System.Drawing.Color]::FromArgb(71, 85, 105)) $script:UiBorder 158 36 $script:FontBodySemibold
    $navButton.Margin = New-Object System.Windows.Forms.Padding(0, 0, 8, 0)
    $navButton.Tag = [int]$navSpec.Page
    $navButton.Add_Click({
        param($sender, $eventArgs)
        if ($script:Tabs -and [int]$sender.Tag -lt $script:Tabs.TabCount) {
            $script:Tabs.SelectedIndex = [int]$sender.Tag
        }
        Update-NavSelection
    })
    [void]$script:NavButtons.Add($navButton)
    $navFlow.Controls.Add($navButton)
}

# ---------- Content / tabs ----------
$contentPanel = New-Object System.Windows.Forms.Panel
$contentPanel.Dock = [System.Windows.Forms.DockStyle]::Fill
$contentPanel.Padding = New-Object System.Windows.Forms.Padding(14, 10, 14, 14)
$contentPanel.BackColor = $script:UiBg
$script:Form.Controls.Add($contentPanel)

$tabs = New-Object System.Windows.Forms.TabControl
$script:Tabs = $tabs
$tabs.BackColor = $script:UiBg
$tabs.SizeMode = [System.Windows.Forms.TabSizeMode]::Fixed
$tabs.ItemSize = New-Object System.Drawing.Size(1, 1)
$tabs.Padding = New-Object System.Drawing.Point(0, 0)
$tabs.Appearance = [System.Windows.Forms.TabAppearance]::FlatButtons
$tabs.DrawMode = [System.Windows.Forms.TabDrawMode]::OwnerDrawFixed
$tabs.Add_DrawItem({
    param($sender, $eventArgs)
    $brush = New-Object System.Drawing.SolidBrush($script:UiBg)
    try { $eventArgs.Graphics.FillRectangle($brush, $eventArgs.Bounds) } finally { $brush.Dispose() }
})
$overviewPage = New-Object System.Windows.Forms.TabPage
$overviewPage.Text = 'Обзор'
$overviewPage.BackColor = $script:UiBg
$consolePage = New-Object System.Windows.Forms.TabPage
$consolePage.Text = 'Консоль TShock'
$consolePage.BackColor = $script:UiBg
$tasksPage = New-Object System.Windows.Forms.TabPage
$tasksPage.Text = 'Задачи бота'
$tasksPage.BackColor = $script:UiBg
$logsPage = New-Object System.Windows.Forms.TabPage
$logsPage.Text = 'Логи'
$logsPage.BackColor = $script:UiBg
[void]$tabs.TabPages.Add($overviewPage)
[void]$tabs.TabPages.Add($consolePage)
[void]$tabs.TabPages.Add($tasksPage)
[void]$tabs.TabPages.Add($logsPage)
$contentPanel.Controls.Add($tabs)
$script:Form.Controls.SetChildIndex($contentPanel, 0)
$script:Form.Controls.SetChildIndex($navBar, 1)
$script:Form.Controls.SetChildIndex($header, 2)

$script:LayoutTabs = {
    # The native tab strip is 4px left / 5px top around the page area; hide it by
    # shifting the whole TabControl so the page fills the content panel.
    $innerWidth = $contentPanel.ClientSize.Width - $contentPanel.Padding.Horizontal
    $innerHeight = $contentPanel.ClientSize.Height - $contentPanel.Padding.Vertical
    if ($innerWidth -lt 100) { $innerWidth = 100 }
    if ($innerHeight -lt 100) { $innerHeight = 100 }
    $tabs.Location = New-Object System.Drawing.Point(($contentPanel.Padding.Left - 4), ($contentPanel.Padding.Top - 5))
    $tabs.Size = New-Object System.Drawing.Size(($innerWidth + 8), ($innerHeight + 9))
}
$contentPanel.Add_Resize({ & $script:LayoutTabs })
& $script:LayoutTabs

$tabHeaderCover = New-Object System.Windows.Forms.Panel
$tabHeaderCover.BackColor = $script:UiBg
$tabHeaderCover.Location = New-Object System.Drawing.Point(0, 0)
$tabHeaderCover.Size = New-Object System.Drawing.Size($contentPanel.ClientSize.Width, 10)
$tabHeaderCover.Anchor = [System.Windows.Forms.AnchorStyles]::Top -bor [System.Windows.Forms.AnchorStyles]::Left -bor [System.Windows.Forms.AnchorStyles]::Right
$contentPanel.Controls.Add($tabHeaderCover)
$tabHeaderCover.BringToFront()

# ==================== OVERVIEW PAGE ====================
$overviewScroll = New-Object System.Windows.Forms.Panel
$overviewScroll.Dock = [System.Windows.Forms.DockStyle]::Fill
$overviewScroll.AutoScroll = $true
$overviewScroll.BackColor = $script:UiBg
$overviewPage.Controls.Add($overviewScroll)

$ovRoot = New-Object System.Windows.Forms.TableLayoutPanel
$ovRoot.ColumnCount = 1
$ovRoot.AutoSize = $false
$ovRoot.Dock = [System.Windows.Forms.DockStyle]::Top
$ovRoot.Height = 542
$ovRoot.BackColor = $script:UiBg
$overviewScroll.Controls.Add($ovRoot)
$overviewScroll.AutoScrollMinSize = New-Object System.Drawing.Size(0, 542)

$compHeader = New-Object System.Windows.Forms.TableLayoutPanel
$compHeader.Dock = [System.Windows.Forms.DockStyle]::Fill
$compHeader.ColumnCount = 2
$compHeader.RowCount = 1
$compHeader.BackColor = $script:UiBg
$compHeader.Margin = New-Object System.Windows.Forms.Padding(0)
Add-UiColumn $compHeader ([System.Windows.Forms.SizeType]::Percent) 100
Add-UiColumn $compHeader ([System.Windows.Forms.SizeType]::AutoSize) 0
Add-UiRow $compHeader ([System.Windows.Forms.SizeType]::Percent) 100
$compHeaderLabel = New-UiLabel 'КОМПОНЕНТЫ' $script:FontSection $script:UiMuted
$compHeaderLabel.Dock = [System.Windows.Forms.DockStyle]::Fill
$compHeader.Controls.Add($compHeaderLabel, 0, 0)
$compHint = New-UiLabel 'Нажмите на карточку, чтобы запустить или остановить' $script:FontSmall $script:UiMuted ([System.Drawing.ContentAlignment]::MiddleRight)
$compHint.AutoSize = $true
$compHint.Anchor = [System.Windows.Forms.AnchorStyles]::Right
$compHeader.Controls.Add($compHint, 1, 0)

$cardsRow = New-Object System.Windows.Forms.TableLayoutPanel
$cardsRow.Dock = [System.Windows.Forms.DockStyle]::Fill
$cardsRow.ColumnCount = 3
$cardsRow.RowCount = 1
$cardsRow.BackColor = $script:UiBg
$cardsRow.Margin = New-Object System.Windows.Forms.Padding(0)
Add-UiColumn $cardsRow ([System.Windows.Forms.SizeType]::Percent) 33.3333
Add-UiColumn $cardsRow ([System.Windows.Forms.SizeType]::Percent) 33.3333
Add-UiColumn $cardsRow ([System.Windows.Forms.SizeType]::Percent) 33.3334
Add-UiRow $cardsRow ([System.Windows.Forms.SizeType]::Percent) 100

$script:TShockCheck = New-UiCard 'TShock' 'Сервер · 127.0.0.1:7777' ([System.Drawing.Color]::FromArgb(37, 99, 235))
Set-ToggleVisual $script:TShockCheck 'TShock' 'Off' 'Выключен' 'Сервер · 127.0.0.1:7777'
$cardsRow.Controls.Add($script:TShockCheck, 0, 0)

$script:BotCheck = New-UiCard 'Игровой бот' 'Настоящий клиент Terraria · /bot add' ([System.Drawing.Color]::FromArgb(22, 163, 74))
$script:BotCheck.Enabled = $false
Set-ToggleVisual $script:BotCheck 'Игровой бот' 'Off' 'Выключен' 'Настоящий клиент Terraria · /bot add'
$cardsRow.Controls.Add($script:BotCheck, 1, 0)

$script:LlmCheck = New-UiCard 'Локальная LLM' 'Qwen 2.5 3B · 127.0.0.1:8080' ([System.Drawing.Color]::FromArgb(124, 58, 237))
Set-ToggleVisual $script:LlmCheck 'Локальная LLM' 'Off' 'Выключена' 'Qwen 2.5 3B · 127.0.0.1:8080'
$cardsRow.Controls.Add($script:LlmCheck, 2, 0)
$script:LlmCheck.Margin = New-Object System.Windows.Forms.Padding(0, 0, 0, 10)

$actionsRow = New-Object System.Windows.Forms.TableLayoutPanel
$actionsRow.Dock = [System.Windows.Forms.DockStyle]::Fill
$actionsRow.ColumnCount = 4
$actionsRow.RowCount = 1
$actionsRow.BackColor = $script:UiBg
$actionsRow.Margin = New-Object System.Windows.Forms.Padding(0)
Add-UiColumn $actionsRow ([System.Windows.Forms.SizeType]::Absolute) 176
Add-UiColumn $actionsRow ([System.Windows.Forms.SizeType]::Absolute) 218
Add-UiColumn $actionsRow ([System.Windows.Forms.SizeType]::Absolute) 178
Add-UiColumn $actionsRow ([System.Windows.Forms.SizeType]::Percent) 100
Add-UiRow $actionsRow ([System.Windows.Forms.SizeType]::Percent) 100

$stopButton = New-UiButton 'Остановить всё' $script:UiDanger ([System.Drawing.Color]::White) $script:UiDanger 166 38 $script:FontBodySemibold
$stopButton.Dock = [System.Windows.Forms.DockStyle]::Fill
$stopButton.Margin = New-Object System.Windows.Forms.Padding(0, 0, 10, 12)
$actionsRow.Controls.Add($stopButton, 0, 0)

$findServerButton = New-UiButton 'Найти работающий TShock' $script:UiSurface $script:UiText $script:UiBorder 208 38 $script:FontBodySemibold
$findServerButton.Dock = [System.Windows.Forms.DockStyle]::Fill
$findServerButton.Margin = New-Object System.Windows.Forms.Padding(0, 0, 10, 12)
$actionsRow.Controls.Add($findServerButton, 1, 0)

$openLogsButton = New-UiButton 'Открыть логи' $script:UiSurface $script:UiText $script:UiBorder 168 38 $script:FontBodySemibold
$openLogsButton.Dock = [System.Windows.Forms.DockStyle]::Fill
$openLogsButton.Margin = New-Object System.Windows.Forms.Padding(0, 0, 10, 12)
$actionsRow.Controls.Add($openLogsButton, 2, 0)

$logPathLabel = New-UiLabel 'Логи: %LOCALAPPDATA%\TerrariaBot\Logs' $script:FontSmall $script:UiMuted ([System.Drawing.ContentAlignment]::MiddleRight)
$logPathLabel.Dock = [System.Windows.Forms.DockStyle]::Fill
$logPathLabel.Margin = New-Object System.Windows.Forms.Padding(0, 0, 0, 12)
$actionsRow.Controls.Add($logPathLabel, 3, 0)
$script:UiToolTip = New-Object System.Windows.Forms.ToolTip
$script:UiToolTip.SetToolTip($openLogsButton, "Папка логов: $($script:LogDirectory)")
$script:UiToolTip.SetToolTip($logPathLabel, "Папка логов: $($script:LogDirectory)")

$chatCard = New-Object TerrariaBotPanelUi.RoundedPanel
$chatCard.Dock = [System.Windows.Forms.DockStyle]::Fill
$chatCard.BackColor = $script:UiSurface
$chatCard.BorderColor = $script:UiBorder
$chatCard.Radius = 14
$chatCard.Padding = New-Object System.Windows.Forms.Padding(18, 14, 18, 12)
$chatCard.Margin = New-Object System.Windows.Forms.Padding(0, 0, 0, 12)

$chatLayout = New-Object System.Windows.Forms.TableLayoutPanel
$chatLayout.Dock = [System.Windows.Forms.DockStyle]::Fill
$chatLayout.ColumnCount = 1
$chatLayout.RowCount = 3
$chatLayout.BackColor = $script:UiSurface
$chatLayout.Margin = New-Object System.Windows.Forms.Padding(0)
Add-UiColumn $chatLayout ([System.Windows.Forms.SizeType]::Percent) 100
Add-UiRow $chatLayout ([System.Windows.Forms.SizeType]::Absolute) 24
Add-UiRow $chatLayout ([System.Windows.Forms.SizeType]::Absolute) 42
Add-UiRow $chatLayout ([System.Windows.Forms.SizeType]::Percent) 100
$chatCard.Controls.Add($chatLayout)

$chatTitle = New-UiLabel 'Тестовая команда боту' $script:FontCardTitle $script:UiText
$chatTitle.Dock = [System.Windows.Forms.DockStyle]::Fill
$chatLayout.Controls.Add($chatTitle, 0, 0)

$chatInputRow = New-Object System.Windows.Forms.TableLayoutPanel
$chatInputRow.Dock = [System.Windows.Forms.DockStyle]::Fill
$chatInputRow.ColumnCount = 2
$chatInputRow.RowCount = 1
$chatInputRow.BackColor = $script:UiSurface
$chatInputRow.Margin = New-Object System.Windows.Forms.Padding(0)
Add-UiColumn $chatInputRow ([System.Windows.Forms.SizeType]::Percent) 100
Add-UiColumn $chatInputRow ([System.Windows.Forms.SizeType]::Absolute) 156
Add-UiRow $chatInputRow ([System.Windows.Forms.SizeType]::Percent) 100
$chatLayout.Controls.Add($chatInputRow, 0, 1)

$script:ChatInput = New-Object System.Windows.Forms.TextBox
$script:ChatInput.Font = $script:FontInput
$script:ChatInput.BorderStyle = [System.Windows.Forms.BorderStyle]::FixedSingle
$script:ChatInput.MaxLength = 180
$script:ChatInput.Anchor = [System.Windows.Forms.AnchorStyles]::Left -bor [System.Windows.Forms.AnchorStyles]::Right
$script:ChatInput.Margin = New-Object System.Windows.Forms.Padding(0, 4, 12, 4)
$script:ChatInput.Size = New-Object System.Drawing.Size(400, 28)
$chatInputRow.Controls.Add($script:ChatInput, 0, 0)

$sendButton = New-UiButton 'Передать боту' $script:UiAccent ([System.Drawing.Color]::White) $script:UiAccent 144 36 $script:FontBodySemibold
$sendButton.Dock = [System.Windows.Forms.DockStyle]::Fill
$sendButton.Margin = New-Object System.Windows.Forms.Padding(0, 2, 0, 4)
$chatInputRow.Controls.Add($sendButton, 1, 0)

$chatHint = New-UiLabel 'Примеры: «бот добудь дерево»  ·  «бот копай вниз»  ·  «бот прыгни»' $script:FontSmall $script:UiMuted
$chatHint.Dock = [System.Windows.Forms.DockStyle]::Fill
$chatLayout.Controls.Add($chatHint, 0, 2)

$helpCard = New-Object TerrariaBotPanelUi.RoundedPanel
$helpCard.Dock = [System.Windows.Forms.DockStyle]::Fill
$helpCard.BackColor = $script:UiSurface
$helpCard.BorderColor = $script:UiBorder
$helpCard.Radius = 14
$helpCard.Padding = New-Object System.Windows.Forms.Padding(18, 14, 18, 12)
$helpCard.Margin = New-Object System.Windows.Forms.Padding(0, 0, 0, 12)

$helpLayout = New-Object System.Windows.Forms.TableLayoutPanel
$helpLayout.Dock = [System.Windows.Forms.DockStyle]::Fill
$helpLayout.ColumnCount = 1
$helpLayout.RowCount = 2
$helpLayout.BackColor = $script:UiSurface
$helpLayout.Margin = New-Object System.Windows.Forms.Padding(0)
Add-UiColumn $helpLayout ([System.Windows.Forms.SizeType]::Percent) 100
Add-UiRow $helpLayout ([System.Windows.Forms.SizeType]::Absolute) 24
Add-UiRow $helpLayout ([System.Windows.Forms.SizeType]::Percent) 100
$helpCard.Controls.Add($helpLayout)

$helpTitle = New-UiLabel 'Как пользоваться' $script:FontCardTitle $script:UiText
$helpTitle.Dock = [System.Windows.Forms.DockStyle]::Fill
$helpLayout.Controls.Add($helpTitle, 0, 0)

$helpSteps = New-UiLabel ("1.  Включите TShock и дождитесь статуса «Готов».`r`n" +
    "2.  Включите игрового бота — он подключится к серверу.`r`n" +
    "3.  Для команд ИИ запустите локальную LLM.`r`n" +
    "4.  Отправляйте команды боту в поле «Тестовая команда боту».") $script:FontBody ([System.Drawing.Color]::FromArgb(71, 85, 105))
$helpSteps.Dock = [System.Windows.Forms.DockStyle]::Fill
$helpSteps.AutoEllipsis = $false
$helpLayout.Controls.Add($helpSteps, 0, 1)

$script:StatusLabel = New-UiLabel 'Статус: компоненты выключены' $script:FontSection $script:UiMuted
$script:StatusLabel.AutoSize = $false
$script:StatusLabel.Height = 22
$script:StatusLabel.Dock = [System.Windows.Forms.DockStyle]::Fill

$overviewRowSpecs = @(
    @{ Control = $compHeader; Height = 24 },
    @{ Control = $cardsRow; Height = 170 },
    @{ Control = $actionsRow; Height = 50 },
    @{ Control = $chatCard; Height = 142 },
    @{ Control = $helpCard; Height = 132 },
    @{ Control = $script:StatusLabel; Height = 24 }
)
$overviewRowIndex = 0
foreach ($overviewRowSpec in $overviewRowSpecs) {
    $ovRoot.RowCount = $overviewRowIndex + 1
    Add-UiRow $ovRoot ([System.Windows.Forms.SizeType]::Absolute) ([single]$overviewRowSpec.Height)
    $ovRoot.Controls.Add($overviewRowSpec.Control, 0, $overviewRowIndex)
    $overviewRowIndex++
}

# ==================== CONSOLE PAGE ====================
$consoleLayout = New-Object System.Windows.Forms.TableLayoutPanel
$consoleLayout.Dock = [System.Windows.Forms.DockStyle]::Fill
$consoleLayout.ColumnCount = 1
$consoleLayout.RowCount = 3
$consoleLayout.BackColor = $script:UiBg
$consoleLayout.Padding = New-Object System.Windows.Forms.Padding(2, 4, 2, 2)
Add-UiColumn $consoleLayout ([System.Windows.Forms.SizeType]::Percent) 100
Add-UiRow $consoleLayout ([System.Windows.Forms.SizeType]::Absolute) 118
Add-UiRow $consoleLayout ([System.Windows.Forms.SizeType]::Percent) 100
Add-UiRow $consoleLayout ([System.Windows.Forms.SizeType]::Absolute) 24
$consolePage.Controls.Add($consoleLayout)

$consoleTop = New-Object System.Windows.Forms.TableLayoutPanel
$consoleTop.Dock = [System.Windows.Forms.DockStyle]::Fill
$consoleTop.ColumnCount = 1
$consoleTop.RowCount = 3
$consoleTop.BackColor = $script:UiBg
$consoleTop.Margin = New-Object System.Windows.Forms.Padding(0)
Add-UiColumn $consoleTop ([System.Windows.Forms.SizeType]::Percent) 100
Add-UiRow $consoleTop ([System.Windows.Forms.SizeType]::Absolute) 26
Add-UiRow $consoleTop ([System.Windows.Forms.SizeType]::Absolute) 42
Add-UiRow $consoleTop ([System.Windows.Forms.SizeType]::Absolute) 42
$consoleLayout.Controls.Add($consoleTop, 0, 0)

$consoleHeader = New-Object System.Windows.Forms.TableLayoutPanel
$consoleHeader.Dock = [System.Windows.Forms.DockStyle]::Fill
$consoleHeader.ColumnCount = 2
$consoleHeader.RowCount = 1
$consoleHeader.BackColor = $script:UiBg
$consoleHeader.Margin = New-Object System.Windows.Forms.Padding(0)
Add-UiColumn $consoleHeader ([System.Windows.Forms.SizeType]::Percent) 100
Add-UiColumn $consoleHeader ([System.Windows.Forms.SizeType]::AutoSize) 0
Add-UiRow $consoleHeader ([System.Windows.Forms.SizeType]::Percent) 100
$consoleTop.Controls.Add($consoleHeader, 0, 0)

$consoleCommandLabel = New-UiLabel 'Команда TShock' $script:FontCardTitle $script:UiText
$consoleCommandLabel.Dock = [System.Windows.Forms.DockStyle]::Fill
$consoleHeader.Controls.Add($consoleCommandLabel, 0, 0)
$consoleTopHint = New-UiLabel 'Enter — отправить  ·  ↑/↓ — история команд' $script:FontSmall $script:UiMuted ([System.Drawing.ContentAlignment]::MiddleRight)
$consoleTopHint.AutoSize = $true
$consoleTopHint.Anchor = [System.Windows.Forms.AnchorStyles]::Right
$consoleHeader.Controls.Add($consoleTopHint, 1, 0)

$consoleInputRow = New-Object System.Windows.Forms.TableLayoutPanel
$consoleInputRow.Dock = [System.Windows.Forms.DockStyle]::Fill
$consoleInputRow.ColumnCount = 2
$consoleInputRow.RowCount = 1
$consoleInputRow.BackColor = $script:UiBg
$consoleInputRow.Margin = New-Object System.Windows.Forms.Padding(0)
Add-UiColumn $consoleInputRow ([System.Windows.Forms.SizeType]::Percent) 100
Add-UiColumn $consoleInputRow ([System.Windows.Forms.SizeType]::Absolute) 152
Add-UiRow $consoleInputRow ([System.Windows.Forms.SizeType]::Percent) 100
$consoleTop.Controls.Add($consoleInputRow, 0, 1)

$script:TShockCommandInput = New-Object System.Windows.Forms.TextBox
$script:TShockCommandInput.Font = $script:FontInput
$script:TShockCommandInput.BackColor = [System.Drawing.Color]::White
$script:TShockCommandInput.ForeColor = $script:UiText
$script:TShockCommandInput.BorderStyle = [System.Windows.Forms.BorderStyle]::FixedSingle
$script:TShockCommandInput.MaxLength = 1024
$script:TShockCommandInput.TabStop = $true
$script:TShockCommandInput.Enabled = $true
$script:TShockCommandInput.Anchor = [System.Windows.Forms.AnchorStyles]::Left -bor [System.Windows.Forms.AnchorStyles]::Right
$script:TShockCommandInput.Margin = New-Object System.Windows.Forms.Padding(0, 4, 12, 4)
$script:TShockCommandInput.Size = New-Object System.Drawing.Size(400, 28)
$consoleInputRow.Controls.Add($script:TShockCommandInput, 0, 0)

$script:TShockSendButton = New-UiButton 'Выполнить' $script:UiAccent ([System.Drawing.Color]::White) $script:UiAccent 140 36 $script:FontBodySemibold
$script:TShockSendButton.Dock = [System.Windows.Forms.DockStyle]::Fill
$script:TShockSendButton.Margin = New-Object System.Windows.Forms.Padding(0, 2, 0, 4)
$consoleInputRow.Controls.Add($script:TShockSendButton, 1, 0)

$quickFlow = New-Object System.Windows.Forms.FlowLayoutPanel
$quickFlow.Dock = [System.Windows.Forms.DockStyle]::Fill
$quickFlow.FlowDirection = [System.Windows.Forms.FlowDirection]::LeftToRight
$quickFlow.WrapContents = $false
$quickFlow.AutoScroll = $true
$quickFlow.BackColor = $script:UiBg
$quickFlow.Margin = New-Object System.Windows.Forms.Padding(0)
$consoleTop.Controls.Add($quickFlow, 0, 2)

$quickLabel = New-UiLabel 'Быстрые:' $script:FontSmall $script:UiMuted
$quickLabel.AutoSize = $true
$quickLabel.Margin = New-Object System.Windows.Forms.Padding(0, 9, 8, 0)
$quickFlow.Controls.Add($quickLabel)

$quickCommands = @(
    @{ Text = '/help'; Width = 78 },
    @{ Text = '/who'; Width = 78 },
    @{ Text = '/bot list'; Width = 100 },
    @{ Text = '/bot tasks'; Width = 108 },
    @{ Text = '/bt status 0'; Width = 122 }
)
foreach ($quickSpec in $quickCommands) {
    $quickButton = New-UiButton $quickSpec.Text $script:UiSurface $script:UiText $script:UiBorder ([int]$quickSpec.Width) 30 (New-Object System.Drawing.Font('Segoe UI Semibold', 9))
    $quickButton.Tag = $quickSpec.Text
    $quickButton.Margin = New-Object System.Windows.Forms.Padding(0, 3, 6, 0)
    $quickButton.Add_Click({
        param($sender, $eventArgs)
        Invoke-PanelSafely -Operation 'Quick command' -Action {
            $quickCommand = [string]$sender.Tag
            if (-not [string]::IsNullOrWhiteSpace($quickCommand)) {
                [void](Send-ServerCommand $quickCommand 'console')
            }
        }
    })
    $quickFlow.Controls.Add($quickButton)
}

$consoleOutCard = New-Object TerrariaBotPanelUi.RoundedPanel
$consoleOutCard.Dock = [System.Windows.Forms.DockStyle]::Fill
$consoleOutCard.BackColor = $script:UiConsoleBg
$consoleOutCard.BorderColor = [System.Drawing.Color]::FromArgb(30, 41, 59)
$consoleOutCard.Radius = 14
$consoleOutCard.Padding = New-Object System.Windows.Forms.Padding(12, 10, 8, 10)
$consoleOutCard.Margin = New-Object System.Windows.Forms.Padding(0, 8, 0, 6)
$consoleLayout.Controls.Add($consoleOutCard, 0, 1)

$script:TShockConsoleBox = New-Object System.Windows.Forms.RichTextBox
$script:TShockConsoleBox.Dock = [System.Windows.Forms.DockStyle]::Fill
$script:TShockConsoleBox.BorderStyle = [System.Windows.Forms.BorderStyle]::None
$script:TShockConsoleBox.BackColor = $script:UiConsoleBg
$script:TShockConsoleBox.ForeColor = $script:UiConsoleFg
$script:TShockConsoleBox.ReadOnly = $true
$script:TShockConsoleBox.DetectUrls = $false
$script:TShockConsoleBox.WordWrap = $false
$script:TShockConsoleBox.ScrollBars = [System.Windows.Forms.RichTextBoxScrollBars]::Both
$script:TShockConsoleBox.Font = $script:FontMono
$consoleOutCard.Controls.Add($script:TShockConsoleBox)

$consoleHint = New-UiLabel 'Ответы сервера TShock появляются в консоли выше. Команды доступны, когда TShock запущен и REST-токен активен.' $script:FontSmall $script:UiMuted
$consoleHint.Dock = [System.Windows.Forms.DockStyle]::Fill
$consoleLayout.Controls.Add($consoleHint, 0, 2)

# ==================== TASKS PAGE ====================
$tasksLayout = New-Object System.Windows.Forms.TableLayoutPanel
$tasksLayout.Dock = [System.Windows.Forms.DockStyle]::Fill
$tasksLayout.ColumnCount = 1
$tasksLayout.RowCount = 3
$tasksLayout.BackColor = $script:UiBg
$tasksLayout.Padding = New-Object System.Windows.Forms.Padding(2, 4, 2, 2)
Add-UiColumn $tasksLayout ([System.Windows.Forms.SizeType]::Percent) 100
Add-UiRow $tasksLayout ([System.Windows.Forms.SizeType]::Absolute) 86
Add-UiRow $tasksLayout ([System.Windows.Forms.SizeType]::Absolute) 52
Add-UiRow $tasksLayout ([System.Windows.Forms.SizeType]::Percent) 100
$tasksPage.Controls.Add($tasksLayout)

$developmentPanel = New-Object System.Windows.Forms.TableLayoutPanel
$developmentPanel.Dock = [System.Windows.Forms.DockStyle]::Fill
$developmentPanel.ColumnCount = 4
$developmentPanel.RowCount = 2
$developmentPanel.BackColor = $script:UiSurface
$developmentPanel.Margin = New-Object System.Windows.Forms.Padding(0, 0, 0, 4)
$developmentPanel.Padding = New-Object System.Windows.Forms.Padding(10, 2, 10, 2)
Add-UiColumn $developmentPanel ([System.Windows.Forms.SizeType]::Absolute) 150
Add-UiColumn $developmentPanel ([System.Windows.Forms.SizeType]::Percent) 100
Add-UiColumn $developmentPanel ([System.Windows.Forms.SizeType]::Absolute) 130
Add-UiColumn $developmentPanel ([System.Windows.Forms.SizeType]::Absolute) 138
Add-UiRow $developmentPanel ([System.Windows.Forms.SizeType]::Absolute) 54
Add-UiRow $developmentPanel ([System.Windows.Forms.SizeType]::Absolute) 24
$tasksLayout.Controls.Add($developmentPanel, 0, 0)

$developmentTitle = New-UiLabel 'Развитие' $script:FontCardTitle $script:UiText
$developmentTitle.Dock = [System.Windows.Forms.DockStyle]::Fill
$developmentPanel.Controls.Add($developmentTitle, 0, 0)

$script:DevelopmentTrackBar = New-Object System.Windows.Forms.TrackBar
$script:DevelopmentTrackBar.Minimum = 0
$script:DevelopmentTrackBar.Maximum = 100
$script:DevelopmentTrackBar.Value = 100
$script:DevelopmentTrackBar.TickFrequency = 20
$script:DevelopmentTrackBar.SmallChange = 1
$script:DevelopmentTrackBar.LargeChange = 10
$script:DevelopmentTrackBar.TickStyle = [System.Windows.Forms.TickStyle]::BottomRight
$script:DevelopmentTrackBar.Dock = [System.Windows.Forms.DockStyle]::Fill
$script:DevelopmentTrackBar.Margin = New-Object System.Windows.Forms.Padding(0, 0, 6, 0)
$developmentPanel.Controls.Add($script:DevelopmentTrackBar, 1, 0)

$script:DevelopmentValueLabel = New-UiLabel '100% · Максимум' $script:FontBodySemibold $script:UiText ([System.Drawing.ContentAlignment]::MiddleCenter)
$script:DevelopmentValueLabel.Dock = [System.Windows.Forms.DockStyle]::Fill
$developmentPanel.Controls.Add($script:DevelopmentValueLabel, 2, 0)

$applyDevelopmentButton = New-UiButton 'Применить' $script:UiAccent ([System.Drawing.Color]::White) $script:UiAccent 126 34 $script:FontBodySemibold
$applyDevelopmentButton.Dock = [System.Windows.Forms.DockStyle]::Fill
$applyDevelopmentButton.Margin = New-Object System.Windows.Forms.Padding(0, 8, 0, 8)
$developmentPanel.Controls.Add($applyDevelopmentButton, 3, 0)

$developmentHint = New-UiLabel '0% — только ручные команды; 1–100% регулируют частоту новых самостоятельных целей.' $script:FontSmall $script:UiMuted
$developmentHint.Dock = [System.Windows.Forms.DockStyle]::Fill
$developmentPanel.Controls.Add($developmentHint, 0, 1)
[System.Windows.Forms.TableLayoutPanel]::SetColumnSpan($developmentHint, 4)

$tasksToolbar = New-Object System.Windows.Forms.TableLayoutPanel
$tasksToolbar.Dock = [System.Windows.Forms.DockStyle]::Fill
$tasksToolbar.ColumnCount = 3
$tasksToolbar.RowCount = 1
$tasksToolbar.BackColor = $script:UiBg
$tasksToolbar.Margin = New-Object System.Windows.Forms.Padding(0)
Add-UiColumn $tasksToolbar ([System.Windows.Forms.SizeType]::Percent) 100
Add-UiColumn $tasksToolbar ([System.Windows.Forms.SizeType]::Absolute) 168
Add-UiColumn $tasksToolbar ([System.Windows.Forms.SizeType]::Absolute) 192
Add-UiRow $tasksToolbar ([System.Windows.Forms.SizeType]::Percent) 100
$tasksLayout.Controls.Add($tasksToolbar, 0, 1)

$script:TaskStatusLabel = New-UiLabel 'Список задач ещё не загружен.' $script:FontBody $script:UiMuted
$script:TaskStatusLabel.Dock = [System.Windows.Forms.DockStyle]::Fill
$tasksToolbar.Controls.Add($script:TaskStatusLabel, 0, 0)

$refreshTasksButton = New-UiButton 'Обновить задачи' $script:UiSurface $script:UiText $script:UiBorder 154 36 $script:FontBodySemibold
$refreshTasksButton.Dock = [System.Windows.Forms.DockStyle]::Fill
$refreshTasksButton.Margin = New-Object System.Windows.Forms.Padding(0, 6, 10, 10)
$tasksToolbar.Controls.Add($refreshTasksButton, 1, 0)

$stopTaskButton = New-UiButton 'Остановить задачу' $script:UiAccent ([System.Drawing.Color]::White) $script:UiAccent 178 36 $script:FontBodySemibold
$stopTaskButton.Dock = [System.Windows.Forms.DockStyle]::Fill
$stopTaskButton.Margin = New-Object System.Windows.Forms.Padding(0, 6, 0, 10)
$tasksToolbar.Controls.Add($stopTaskButton, 2, 0)

$tasksGridCard = New-Object TerrariaBotPanelUi.RoundedPanel
$tasksGridCard.Dock = [System.Windows.Forms.DockStyle]::Fill
$tasksGridCard.BackColor = $script:UiSurface
$tasksGridCard.BorderColor = $script:UiBorder
$tasksGridCard.Radius = 12
$tasksGridCard.Padding = New-Object System.Windows.Forms.Padding(3, 3, 3, 3)
$tasksGridCard.Margin = New-Object System.Windows.Forms.Padding(0)
$tasksLayout.Controls.Add($tasksGridCard, 0, 2)

$script:TaskGrid = New-Object System.Windows.Forms.DataGridView
$script:TaskGrid.Dock = [System.Windows.Forms.DockStyle]::Fill
$script:TaskGrid.BackgroundColor = $script:UiSurface
$script:TaskGrid.BorderStyle = [System.Windows.Forms.BorderStyle]::None
$script:TaskGrid.GridColor = $script:UiBorder
$script:TaskGrid.CellBorderStyle = [System.Windows.Forms.DataGridViewCellBorderStyle]::SingleHorizontal
$script:TaskGrid.EnableHeadersVisualStyles = $false
$script:TaskGrid.ColumnHeadersBorderStyle = [System.Windows.Forms.DataGridViewHeaderBorderStyle]::None
$script:TaskGrid.ColumnHeadersHeight = 40
$script:TaskGrid.ColumnHeadersHeightSizeMode = [System.Windows.Forms.DataGridViewColumnHeadersHeightSizeMode]::DisableResizing
$script:TaskGrid.ColumnHeadersDefaultCellStyle.BackColor = [System.Drawing.Color]::FromArgb(248, 250, 252)
$script:TaskGrid.ColumnHeadersDefaultCellStyle.ForeColor = [System.Drawing.Color]::FromArgb(51, 65, 85)
$script:TaskGrid.ColumnHeadersDefaultCellStyle.Font = New-Object System.Drawing.Font('Segoe UI Semibold', 9)
$script:TaskGrid.ColumnHeadersDefaultCellStyle.Alignment = [System.Windows.Forms.DataGridViewContentAlignment]::MiddleLeft
$script:TaskGrid.ColumnHeadersDefaultCellStyle.Padding = New-Object System.Windows.Forms.Padding(6, 0, 6, 0)
$script:TaskGrid.DefaultCellStyle.BackColor = $script:UiSurface
$script:TaskGrid.DefaultCellStyle.ForeColor = $script:UiText
$script:TaskGrid.DefaultCellStyle.SelectionBackColor = [System.Drawing.Color]::FromArgb(219, 234, 254)
$script:TaskGrid.DefaultCellStyle.SelectionForeColor = $script:UiText
$script:TaskGrid.DefaultCellStyle.Font = New-Object System.Drawing.Font('Segoe UI', 9)
$script:TaskGrid.DefaultCellStyle.Padding = New-Object System.Windows.Forms.Padding(6, 0, 6, 0)
$script:TaskGrid.AlternatingRowsDefaultCellStyle.BackColor = [System.Drawing.Color]::FromArgb(248, 250, 252)
$script:TaskGrid.RowTemplate.Height = 32
$script:TaskGrid.ReadOnly = $true
$script:TaskGrid.AllowUserToAddRows = $false
$script:TaskGrid.AllowUserToDeleteRows = $false
$script:TaskGrid.AllowUserToResizeRows = $false
$script:TaskGrid.MultiSelect = $false
$script:TaskGrid.SelectionMode = [System.Windows.Forms.DataGridViewSelectionMode]::FullRowSelect
$script:TaskGrid.RowHeadersVisible = $false
$script:TaskGrid.AutoSizeColumnsMode = [System.Windows.Forms.DataGridViewAutoSizeColumnsMode]::Fill
$taskColumnSpecs = @(
    [pscustomobject]@{ Name = 'Index'; Header = '#'; FillWeight = 35 }
    [pscustomobject]@{ Name = 'Name'; Header = 'Бот'; FillWeight = 90 }
    [pscustomobject]@{ Name = 'Presence'; Header = 'Состояние'; FillWeight = 100 }
    [pscustomobject]@{ Name = 'Order'; Header = 'Задача'; FillWeight = 115 }
    [pscustomobject]@{ Name = 'State'; Header = 'Исполнение'; FillWeight = 105 }
    [pscustomobject]@{ Name = 'Position'; Header = 'Позиция'; FillWeight = 65 }
    [pscustomobject]@{ Name = 'Goal'; Header = 'Цель'; FillWeight = 150 }
    [pscustomobject]@{ Name = 'Stage'; Header = 'Этап'; FillWeight = 80 }
)
foreach ($columnSpec in $taskColumnSpecs) {
    $col = New-Object System.Windows.Forms.DataGridViewTextBoxColumn
    $col.Name = $columnSpec.Name
    $col.HeaderText = $columnSpec.Header
    $col.FillWeight = [single]$columnSpec.FillWeight
    [void]$script:TaskGrid.Columns.Add($col)
}
$tasksGridCard.Controls.Add($script:TaskGrid)

# ==================== LOGS PAGE ====================
$logsLayout = New-Object System.Windows.Forms.TableLayoutPanel
$logsLayout.Dock = [System.Windows.Forms.DockStyle]::Fill
$logsLayout.ColumnCount = 1
$logsLayout.RowCount = 2
$logsLayout.BackColor = $script:UiBg
$logsLayout.Padding = New-Object System.Windows.Forms.Padding(2, 4, 2, 2)
Add-UiColumn $logsLayout ([System.Windows.Forms.SizeType]::Percent) 100
Add-UiRow $logsLayout ([System.Windows.Forms.SizeType]::Absolute) 52
Add-UiRow $logsLayout ([System.Windows.Forms.SizeType]::Percent) 100
$logsPage.Controls.Add($logsLayout)

$logsToolbar = New-Object System.Windows.Forms.TableLayoutPanel
$logsToolbar.Dock = [System.Windows.Forms.DockStyle]::Fill
$logsToolbar.ColumnCount = 4
$logsToolbar.RowCount = 1
$logsToolbar.BackColor = $script:UiBg
$logsToolbar.Margin = New-Object System.Windows.Forms.Padding(0)
Add-UiColumn $logsToolbar ([System.Windows.Forms.SizeType]::AutoSize) 0
Add-UiColumn $logsToolbar ([System.Windows.Forms.SizeType]::Absolute) 236
Add-UiColumn $logsToolbar ([System.Windows.Forms.SizeType]::Absolute) 202
Add-UiColumn $logsToolbar ([System.Windows.Forms.SizeType]::Percent) 100
Add-UiRow $logsToolbar ([System.Windows.Forms.SizeType]::Percent) 100
$logsLayout.Controls.Add($logsToolbar, 0, 0)

$logsSourceLabel = New-UiLabel 'Источник:' $script:FontBodySemibold $script:UiText
$logsSourceLabel.AutoSize = $true
$logsSourceLabel.Margin = New-Object System.Windows.Forms.Padding(0, 0, 10, 10)
$logsToolbar.Controls.Add($logsSourceLabel, 0, 0)

$script:LogSource = New-Object System.Windows.Forms.ComboBox
$script:LogSource.DropDownStyle = [System.Windows.Forms.ComboBoxStyle]::DropDownList
$script:LogSource.FlatStyle = [System.Windows.Forms.FlatStyle]::Flat
$script:LogSource.Font = $script:FontBody
[void]$script:LogSource.Items.AddRange(@('Все события', 'Логи бота', 'TShock', 'LLM', 'Панель'))
$script:LogSource.SelectedIndex = 0
$script:LogSource.Anchor = [System.Windows.Forms.AnchorStyles]::Left -bor [System.Windows.Forms.AnchorStyles]::Right
$script:LogSource.Margin = New-Object System.Windows.Forms.Padding(0, 11, 12, 10)
$script:LogSource.Size = New-Object System.Drawing.Size(210, 26)
$logsToolbar.Controls.Add($script:LogSource, 1, 0)

$openLogsButton = New-UiButton 'Открыть папку логов' $script:UiSurface $script:UiText $script:UiBorder 190 36 $script:FontBodySemibold
$openLogsButton.Dock = [System.Windows.Forms.DockStyle]::Fill
$openLogsButton.Margin = New-Object System.Windows.Forms.Padding(0, 6, 10, 10)
$logsToolbar.Controls.Add($openLogsButton, 2, 0)

$logsAutoLabel = New-UiLabel 'Обновляется автоматически · показаны последние 700 строк' $script:FontSmall $script:UiMuted ([System.Drawing.ContentAlignment]::MiddleRight)
$logsAutoLabel.Dock = [System.Windows.Forms.DockStyle]::Fill
$logsAutoLabel.Margin = New-Object System.Windows.Forms.Padding(0, 0, 0, 10)
$logsToolbar.Controls.Add($logsAutoLabel, 3, 0)

$logsCard = New-Object TerrariaBotPanelUi.RoundedPanel
$logsCard.Dock = [System.Windows.Forms.DockStyle]::Fill
$logsCard.BackColor = $script:UiConsoleBg
$logsCard.BorderColor = [System.Drawing.Color]::FromArgb(30, 41, 59)
$logsCard.Radius = 14
$logsCard.Padding = New-Object System.Windows.Forms.Padding(12, 10, 8, 10)
$logsCard.Margin = New-Object System.Windows.Forms.Padding(0)
$logsLayout.Controls.Add($logsCard, 0, 1)

$script:LogBox = New-Object System.Windows.Forms.RichTextBox
$script:LogBox.Dock = [System.Windows.Forms.DockStyle]::Fill
$script:LogBox.BorderStyle = [System.Windows.Forms.BorderStyle]::None
$script:LogBox.BackColor = $script:UiConsoleBg
$script:LogBox.ForeColor = $script:UiConsoleFg
$script:LogBox.ReadOnly = $true
$script:LogBox.DetectUrls = $false
$script:LogBox.WordWrap = $false
$script:LogBox.ScrollBars = [System.Windows.Forms.RichTextBoxScrollBars]::Both
$script:LogBox.Font = $script:FontMono
$logsCard.Controls.Add($script:LogBox)

$tabs.SelectedIndex = 0
Update-NavSelection
$script:Form.Add_Shown({ Update-NavSelection })
$script:TShockCheck.Add_CheckedChanged({
    if ($script:MuteToggleEvents) { return }
    Invoke-PanelSafely -Operation 'TShock toggle' -Action {
        Write-PanelDiagnostic "TSHOCK TOGGLE EVENT: checked=$($script:TShockCheck.Checked)"
        if ($script:TShockCheck.Checked) { Start-TShock }
        else {
            if ($script:BotCheck.Checked) { Set-CheckState $script:BotCheck $false; Stop-Bot }
            if (Stop-TShock) { Add-PanelLog 'Переключатель TShock выключен.' }
            else {
                Set-ToggleVisual $script:TShockCheck 'TShock' 'On' 'Активен' 'Сервер · внешний процесс'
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
        elseif (-not (Stop-Llm)) { Set-ToggleVisual $script:LlmCheck 'Локальная LLM' 'On' 'Работает' 'Qwen 2.5 3B · 127.0.0.1:8080' }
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
        Add-PanelLog 'Команда чат-обработчика отправлена TShock; ожидаю результат.'
        $script:ChatInput.Clear()
    }
    }
})
$script:ChatInput.Add_KeyDown({
    if ($_.KeyCode -eq [System.Windows.Forms.Keys]::Enter) {
        $sendButton.PerformClick()
        $_.SuppressKeyPress = $true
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
    Update-NavSelection
    if ($tabs.SelectedTab -eq $consolePage) {
        [void]$script:TShockCommandInput.Focus()
    }
    elseif ($tabs.SelectedTab -eq $tasksPage) {
        $script:NextTaskRefreshUtc = [DateTime]::UtcNow.AddSeconds(4)
        [void](Send-ServerCommand 'bot development' 'development')
        [void](Send-ServerCommand 'bot tasks' 'tasks')
    }
    elseif ($tabs.SelectedTab -eq $logsPage) { $script:LastLogViewerKey = ''; Update-LogViewer }
})
$script:DevelopmentTrackBar.Add_ValueChanged({
    Update-DevelopmentSliderLabel
    if (-not $script:ApplyingDevelopmentSliderResponse) {
        $script:DevelopmentSliderDirty = $true
        $script:TaskStatusLabel.Text = "Не применено: $($script:DevelopmentTrackBar.Value)% · нажми «Применить»."
    }
})
$applyDevelopmentButton.Add_Click({
    $percent = [int]$script:DevelopmentTrackBar.Value
    $script:DevelopmentSliderDirty = $true
    $script:TaskStatusLabel.Text = "Применяю развитие: $percent%..."
    [void](Send-ServerCommand ("bot development " + $percent) 'development')
})
$refreshTasksButton.Add_Click({
    $script:NextTaskRefreshUtc = [DateTime]::UtcNow.AddSeconds(4)
    [void](Send-ServerCommand 'bot development' 'development')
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
    if ($index -match '^\d+$' -and [int]$index -ge 0) {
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
    $sent = Send-ServerCommand $command 'console'
    if (-not $sent) {
        $script:TShockCommandInput.Focus()
        $script:TShockCommandInput.SelectionStart = $script:TShockCommandInput.TextLength
        return
    }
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
    if ($null -eq $script:LlmHealthTask -and [DateTime]::UtcNow -ge $script:NextLlmHealthCheckUtc) {
        $script:LlmHealthTask = [TerrariaBotPanelAsyncHttp]::GetAsync('http://127.0.0.1:8080/health', 650)
        $script:NextLlmHealthCheckUtc = [DateTime]::UtcNow.AddSeconds(3)
    }
    if ($script:LlmHealthTask -and $script:LlmHealthTask.IsCompleted) {
        try {
            $healthResult = $script:LlmHealthTask.GetAwaiter().GetResult()
            $script:LlmHealthReady = $healthResult.StatusCode -ge 200 -and $healthResult.StatusCode -lt 300
        }
        catch { $script:LlmHealthReady = $false }
        $script:LlmHealthTask = $null
        if ($script:LlmHealthReady -and -not (Test-ProcessRunning $script:LlmProcess) -and -not $script:ExternalLlm) {
            $script:ExternalLlm = $true
            Add-PanelLog 'На :8080 отвечает LLM; процесс не привязан к этой панели.'
        }
        if ($script:LlmHealthReady -and -not $script:LlmCheck.Checked) {
            Set-CheckState $script:LlmCheck $true
        }
        elseif (-not $script:LlmHealthReady -and $script:LlmCheck.Checked -and
                -not (Test-ProcessRunning $script:LlmProcess) -and -not $script:ExternalLlm) {
            Set-CheckState $script:LlmCheck $false
        }
    }
    Complete-PanelHttpRequests
    Flush-PanelLogQueue

    $serverProcessRunning = Test-ProcessRunning $script:ServerProcess
    $externalServerRunning = Test-ProcessRunning $script:ExternalServerProcess
    $llmProcessRunning = Test-ProcessRunning $script:LlmProcess
    $script:BotCheck.Enabled = $script:ServerReady -and [bool](Get-ActiveTShockRestSettings)
    $serverText = if ($serverProcessRunning) { if ($script:ServerReady) { 'готов' } else { 'загружается' } } elseif ($externalServerRunning -and $script:ExternalServerVerified -and $script:ExternalServerRestToken) { 'подхвачен, REST доступен' } elseif ($externalServerRunning -and $script:ExternalServerVerified) { 'старый запуск без REST' } elseif ($externalServerRunning) { 'процесс не проверен' } else { 'выключен' }
    $botText = if ($script:BotName -and $script:BotClientJoined) { "подключён ($($script:BotName))" } elseif ($script:BotName) { "клиент запускается ($($script:BotName))" } elseif ($script:BotPending) { 'запуск...' } else { 'выключен' }
    $llmText = if ($script:LlmHealthReady) { 'готова' } elseif ($llmProcessRunning) { 'загружается' } else { 'выключена' }

    $serverChipState = if ($serverProcessRunning) { if ($script:ServerReady) { 'On' } else { 'Starting' } } elseif ($externalServerRunning) { 'On' } else { 'Off' }
    $botChipState = if ($script:BotName -and $script:BotClientJoined) { 'On' } elseif ($script:BotName -or $script:BotPending) { 'Starting' } else { 'Off' }
    $llmChipState = if ($script:LlmHealthReady) { 'On' } elseif ($llmProcessRunning) { 'Starting' } else { 'Off' }
    $serverChipText = if ($serverProcessRunning) { if ($script:ServerReady) { 'готов' } else { 'загрузка' } } elseif ($externalServerRunning) { if ($script:ExternalServerVerified -and $script:ExternalServerRestToken) { 'подхвачен' } else { 'внешний' } } else { 'выключен' }
    $botChipText = if ($script:BotName -and $script:BotClientJoined) { 'подключён' } elseif ($script:BotName -or $script:BotPending) { 'запуск' } else { 'выключен' }
    $llmChipText = if ($script:LlmHealthReady) { 'готова' } elseif ($llmProcessRunning) { 'загрузка' } else { 'выключена' }
    Update-StatusChip $script:HeaderTShockChip 'TShock' $serverChipText $serverChipState
    Update-StatusChip $script:HeaderBotChip 'Бот' $botChipText $botChipState
    Update-StatusChip $script:HeaderLlmChip 'LLM' $llmChipText $llmChipState

    $serverCardState = if ($externalServerRunning) { 'On' } elseif (-not $serverProcessRunning) { 'Off' } elseif ($script:ServerReady) { 'On' } else { 'Starting' }
    $serverStatusText = if ($externalServerRunning -and $script:ExternalServerVerified -and $script:ExternalServerRestToken) { 'Подхвачен' } elseif ($externalServerRunning -and $script:ExternalServerVerified) { 'Старый запуск' } elseif ($externalServerRunning) { 'Не проверен' } elseif ($serverProcessRunning) { if ($script:ServerReady) { 'Готов' } else { 'Запускается…' } } else { 'Выключен' }
    $serverSubtitle = if ($externalServerRunning -and $script:ExternalServerVerified -and $script:ExternalServerRestToken) { 'REST-управление восстановлено' } elseif ($externalServerRunning -and $script:ExternalServerVerified) { 'Запущен без REST-токена' } elseif ($externalServerRunning) { 'Процесс не подтверждён' } elseif ($serverProcessRunning -and -not $script:ServerReady) { 'Сервер · загрузка мира и плагина' } else { 'Сервер · 127.0.0.1:7777' }

    $botCardState = if ($script:BotPending -or ($script:BotName -and -not $script:BotClientJoined)) { 'Starting' } elseif ($script:BotName) { 'On' } else { 'Off' }
    $botStatusText = if ($script:BotName -and $script:BotClientJoined) { 'Подключён' } elseif ($script:BotName -or $script:BotPending) { 'Запускается…' } else { 'Выключен' }
    $botSubtitle = if ($script:BotName) { "Клиент Terraria · $($script:BotName)" } else { 'Настоящий клиент Terraria · /bot add' }

    $llmCardState = if ($script:LlmHealthReady) { 'On' } elseif ($llmProcessRunning) { 'Starting' } else { 'Off' }
    $llmStatusText = if ($script:LlmHealthReady -and $script:ExternalLlm) { 'Не проверена' } elseif ($script:LlmHealthReady) { 'Готова' } elseif ($llmProcessRunning) { 'Загружается…' } else { 'Выключена' }
    $llmSubtitle = if ($script:ExternalLlm) { 'Порт 8080 занят другим процессом' } else { 'Qwen 2.5 3B · 127.0.0.1:8080' }

    Set-ToggleVisual $script:TShockCheck 'TShock' $serverCardState $serverStatusText $serverSubtitle
    Set-ToggleVisual $script:BotCheck 'Игровой бот' $botCardState $botStatusText $botSubtitle
    Set-ToggleVisual $script:LlmCheck 'Локальная LLM' $llmCardState $llmStatusText $llmSubtitle
    $script:StatusLabel.Text = "TShock: $serverText    Бот: $botText    LLM: $llmText"
    if ($tabs.SelectedTab -eq $logsPage) { Update-LogViewer }
    if ($tabs.SelectedTab -eq $tasksPage -and [DateTime]::UtcNow -ge $script:NextTaskRefreshUtc -and $script:PendingHttpRequests.Count -eq 0) {
        $script:NextTaskRefreshUtc = [DateTime]::UtcNow.AddSeconds(4)
        [void](Send-ServerCommand 'bot development' 'development')
        [void](Send-ServerCommand 'bot tasks' 'tasks')
    }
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
Add-PanelLog "Журнал панели: $($script:PanelLogPath)"
Add-PanelLog "Все журналы находятся здесь: $($script:LogDirectory)"
Flush-PanelLogQueue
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
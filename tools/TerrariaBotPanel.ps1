#Requires -Version 5.1
# TerrariaBot — панель запуска. Лицензия GPLv3.
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
[System.Windows.Forms.Application]::EnableVisualStyles()

# ---------- Пути ----------
$script:c = Resolve-Path "$env:USERPROFILE\Desktop\*\TerrariaBot" -ErrorAction SilentlyContinue | Select-Object -First 1
$script:root = if ($script:c) { $script:c.Path }
               elseif ($PSScriptRoot) { Split-Path $PSScriptRoot -Parent }
               else { throw "TerrariaBot не найден на рабочем столе" }
$script:serverExe = Join-Path $script:root 'vendor\TShock-1.4.6\TShockLauncher\bin\Release\net9.0\TShock.Server.exe'
$script:serverWD  = if (Test-Path $script:serverExe) { Split-Path $script:serverExe -Parent } else { $script:root }
$script:llamaExe  = Join-Path $script:root 'vendor\llama.cpp\cuda\llama-server.exe'
$script:model     = Join-Path $script:root 'models\qwen2.5-3b-instruct-q4_k_m.gguf'
$script:logFile   = Join-Path $script:root 'panel.log'
$script:adminPass = 'changeit123'   # пароль админа TShock, который авто-отправится при первом запуске

# ---------- Состояние ----------
$script:srv = $null        # Process сервера (stdin/stdout/stderr редиректены)
$script:logQueue = [System.Collections.Concurrent.ConcurrentQueue[string]]::new()
$script:stopRequested = $false

# ---------- Утилиты ----------
function Write-PanelLog($msg) {
    $ts = Get-Date -f 'HH:mm:ss'
    $line = "[$ts] $msg"
    try { Add-Content -LiteralPath $script:logFile -Value $line -Encoding UTF8 } catch {}
    $script:logQueue.Enqueue($line)
}
function Get-ServerProc { Get-Process TShock.Server -ErrorAction SilentlyContinue | Select-Object -First 1 }
function Get-LlmProc    { Get-Process llama-server -ErrorAction SilentlyContinue | Select-Object -First 1 }
function Test-Port($port) {
    $c = $null
    try {
        $c = New-Object System.Net.Sockets.TcpClient
        $ar = $c.BeginConnect('127.0.0.1', $port, $null, $null)
        $ok = $ar.AsyncWaitHandle.WaitOne(300, $false) -and $c.Connected
        return $ok
    } catch { return $false }
    finally { if ($c) { try { $c.Close() } catch {} } }
}
function Test-LlmHealth {
    try {
        $r = Invoke-WebRequest 'http://127.0.0.1:8080/health' -UseBasicParsing -TimeoutSec 2
        return ($r.StatusCode -eq 200) ? 'готов' : 'загружается'
    } catch {
        if ($_.Exception.Response -and [int]$_.Exception.Response.StatusCode -eq 503) { return 'загружается' }
        return 'нет ответа'
    }
}

# ---------- UI ----------
$form = New-Object System.Windows.Forms.Form
$form.Text = "TerrariaBot — панель запуска [$script:root]"
$form.Size = '900,640'
$form.MinimumSize = '800,500'
$form.FormBorderStyle = 'Sizable'
$form.StartPosition = 'CenterScreen'
$form.Font = [System.Drawing.Font]::new('Segoe UI', 9)

$tabs = New-Object System.Windows.Forms.TabControl
$tabs.Dock = 'Fill'
$form.Controls.Add($tabs)

# --- Вкладка: Сервер ---
$tabSrv = New-Object System.Windows.Forms.TabPage
$tabSrv.Text = 'Сервер'
$tabSrv.Padding = '10,8,10,8'
$tabs.TabPages.Add($tabSrv)

$y = 10
function Add-Row($parent, $labelText, $ctrl) {
    $lbl = New-Object System.Windows.Forms.Label
    $lbl.Text = $labelText; $lbl.Location = "0,$y"; $lbl.Size = '140,24'; $lbl.TextAlign = 'MiddleLeft'
    $parent.Controls.Add($lbl)
    $ctrl.Location = "150,$y"; $parent.Controls.Add($ctrl)
    $script:y = $y + 32
}

$txtPort = New-Object System.Windows.Forms.TextBox; $txtPort.Text = '7777'; $txtPort.Size = '80,24'
Add-Row $tabSrv 'Порт сервера:' $txtPort

$txtWorld = New-Object System.Windows.Forms.TextBox
$txtWorld.Text = 'worlds\TerrariaBotTest.wld'; $txtWorld.Size = '400,24'
Add-Row $tabSrv 'Мир (отн. WD):' $txtWorld

$chkAutocreate = New-Object System.Windows.Forms.CheckBox
$chkAutocreate.Text = 'Автосоздать мир, если отсутствует (large, -autocreate 3)'
$chkAutocreate.Checked = $true; $chkAutocreate.Size = '400,24'
Add-Row $tabSrv '' $chkAutocreate

$chkAutoAdmin = New-Object System.Windows.Forms.CheckBox
$chkAutoAdmin.Text = "Автоответ: создать админа с паролем '$script:adminPass' при первом запуске"
$chkAutoAdmin.Checked = $true; $chkAutoAdmin.Size = '500,24'
Add-Row $tabSrv '' $chkAutoAdmin

$chkWindowed = New-Object System.Windows.Forms.CheckBox
$chkWindowed.Text = 'Показывать окно сервера (вместо hidden + stdin)'
$chkWindowed.Size = '400,24'
Add-Row $tabSrv '' $chkWindowed

$btnStartSrv = New-Object System.Windows.Forms.Button
$btnStartSrv.Text = 'Запустить сервер'; $btnStartSrv.Size = '180,32'
$btnStartSrv.Location = "0,$y"; $tabSrv.Controls.Add($btnStartSrv)

$btnStopSrv = New-Object System.Windows.Forms.Button
$btnStopSrv.Text = 'Остановить сервер'; $btnStopSrv.Size = '180,32'; $btnStopSrv.Enabled = $false
$btnStopSrv.Location = "190,$y"; $tabSrv.Controls.Add($btnStopSrv)

$btnOpenLogs = New-Object System.Windows.Forms.Button
$btnOpenLogs.Text = 'Открыть папку логов TShock'; $btnOpenLogs.Size = '240,32'
$btnOpenLogs.Location = "380,$y"; $tabSrv.Controls.Add($btnOpenLogs)

$y += 44
$lblSrvStatus = New-Object System.Windows.Forms.Label
$lblSrvStatus.Text = '● Сервер выключен'; $lblSrvStatus.ForeColor = 'Gray'
$lblSrvStatus.Location = "0,$y"; $lblSrvStatus.Size = '600,22'; $lblSrvStatus.Font = [System.Drawing.Font]::new('Segoe UI', 10, [System.Drawing.FontStyle]::Bold)
$tabSrv.Controls.Add($lblSrvStatus)

# --- Вкладка: LLM ---
$tabLlm = New-Object System.Windows.Forms.TabPage
$tabLlm.Text = 'LLM'
$tabLlm.Padding = '10,8,10,8'
$tabs.TabPages.Add($tabLlm)
$y = 10

$btnStartLlm = New-Object System.Windows.Forms.Button
$btnStartLlm.Text = 'Запустить LLM'; $btnStartLlm.Size = '180,32'
$btnStartLlm.Location = "0,$y"; $tabLlm.Controls.Add($btnStartLlm)

$btnStopLlm = New-Object System.Windows.Forms.Button
$btnStopLlm.Text = 'Остановить LLM'; $btnStopLlm.Size = '180,32'; $btnStopLlm.Enabled = $false
$btnStopLlm.Location = "190,$y"; $tabLlm.Controls.Add($btnStopLlm)

$y += 44
$lblLlmStatus = New-Object System.Windows.Forms.Label
$lblLlmStatus.Text = '● LLM выключен'; $lblLlmStatus.ForeColor = 'Gray'
$lblLlmStatus.Location = "0,$y"; $lblLlmStatus.Size = '600,22'; $lblLlmStatus.Font = [System.Drawing.Font]::new('Segoe UI', 10, [System.Drawing.FontStyle]::Bold)
$tabLlm.Controls.Add($lblLlmStatus)

# --- Вкладка: Лог сервера ---
$tabLog = New-Object System.Windows.Forms.TabPage
$tabLog.Text = 'Лог сервера'
$tabLog.Padding = '6'
$tabs.TabPages.Add($tabLog)

$txtLog = New-Object System.Windows.Forms.RichTextBox
$txtLog.Dock = 'Fill'; $txtLog.ReadOnly = $true; $txtLog.BackColor = [System.Drawing.Color]::FromArgb(24,24,24)
$txtLog.ForeColor = [System.Drawing.Color]::WhiteSmoke
$txtLog.Font = [System.Drawing.Font]::new('Consolas', 9)
$txtLog.ScrollBars = 'Vertical'
$tabLog.Controls.Add($txtLog)

# --- Командная строка ---
$cmdPanel = New-Object System.Windows.Forms.Panel
$cmdPanel.Dock = 'Bottom'; $cmdPanel.Height = 36
$form.Controls.Add($cmdPanel)
$txtCmd = New-Object System.Windows.Forms.TextBox
$txtCmd.Location = '10,6'; $txtCmd.Size = '660,24'; $txtCmd.Anchor = 'Top,Left,Right'
$cmdPanel.Controls.Add($txtCmd)
$btnSend = New-Object System.Windows.Forms.Button
$btnSend.Text = 'В stdin сервера'; $btnSend.Location = '680,4'; $btnSend.Size = '140,28'
$btnSend.Anchor = 'Top,Right'
$cmdPanel.Controls.Add($btnSend)

# ---------- Логика ----------
function Start-Server {
    if (Get-ServerProc) { Write-PanelLog "Сервер уже запущен"; return }
    if (-not (Test-Path $script:serverExe)) {
        Write-PanelLog "ОШИБКА: нет файла $script:serverExe"
        [System.Windows.Forms.MessageBox]::Show("TShock.Server.exe не найден.`n`nПуть: $script:serverExe`n`nСобери vendor по RUNBOOK.md.", 'TerrariaBot', 'OK', 'Error') | Out-Null
        return
    }

    $worldRel = $txtWorld.Text.Trim()
    $worldFull = Join-Path $script:serverWD $worldRel
    $port = if ([int]::TryParse($txtPort.Text, [ref]$null)) { [int]$txtPort.Text } else { 7777 }

    # Автосоздание мира
    if ($chkAutocreate.Checked -and -not (Test-Path $worldFull)) {
        Write-PanelLog "Мир $worldRel отсутствует — будет создан (-autocreate 3, large)"
    }

    $args = @(
        '-ip','127.0.0.1'
        '-port',"$port"
        '-maxplayers','8'
        '-lang','1'
        '-forceupdate'
    )
    if ($chkAutocreate.Checked -and -not (Test-Path $worldFull)) {
        $args += @('-autocreate','3','-worldname','TerrariaBotTest')
    } else {
        $args += @('-world',$worldRel)
    }

    if ($chkWindowed.Checked) {
        $psi = New-Object System.Diagnostics.ProcessStartInfo
        $psi.FileName = $script:serverExe; $psi.Arguments = ($args -join ' ')
        $psi.WorkingDirectory = $script:serverWD
        $psi.UseShellExecute = $true   # в отдельном окне, без редиректа
        [System.Diagnostics.Process]::Start($psi) | Out-Null
        $script:srv = $null
        Write-PanelLog "Сервер запущен в отдельном окне (управление через его консоль)"
    } else {
        $psi = New-Object System.Diagnostics.ProcessStartInfo
        $psi.FileName = $script:serverExe; $psi.Arguments = ($args -join ' ')
        $psi.WorkingDirectory = $script:serverWD
        $psi.UseShellExecute = $false; $psi.CreateNoWindow = $true
        $psi.RedirectStandardInput = $true
        $psi.RedirectStandardOutput = $true
        $psi.RedirectStandardError = $true
        $psi.StandardOutputEncoding = [System.Text.Encoding]::UTF8
        $psi.StandardErrorEncoding  = [System.Text.Encoding]::UTF8

        $script:srv = [System.Diagnostics.Process]::Start($psi)
        $script:srv.EnableRaisingEvents = $true

        # Асинхронные читатели stdout/stderr → очередь лога
        $outHandler = {
            param($s, $e)
            if ($e.Data) { $script:logQueue.Enqueue($e.Data) }
        }
        $errHandler = {
            param($s, $e)
            if ($e.Data) { $script:logQueue.Enqueue("[ERR] " + $e.Data) }
        }
        $script:srv.add_OutputDataReceived($outHandler)
        $script:srv.add_ErrorDataReceived($errHandler)
        $script:srv.BeginOutputReadLine()
        $script:srv.BeginErrorReadLine()
        $script:srv.add_Exited({
            $script:stopRequested = $true
            Write-PanelLog "Серверный процесс завершился (exit code $($script:srv.ExitCode))"
            $script:srv = $null
        })

        Write-PanelLog "Сервер запущен (hidden, порт $port, PID $($script:srv.Id))"
    }
    $btnStartSrv.Enabled = $false; $btnStopSrv.Enabled = $true
}

function Stop-Server {
    $p = Get-ServerProc
    if (-not $p) { Write-PanelLog "Сервер не запущен"; return }

    if ($script:srv -and -not $script:srv.HasExited) {
        Write-PanelLog "Отправляю 'exit' серверу..."
        try {
            $script:srv.StandardInput.WriteLine('exit')
            $script:srv.StandardInput.Flush()
        } catch { Write-PanelLog "Не удалось отправить exit: $_" }
        if (-not $script:srv.WaitForExit(20000)) {
            $r = [System.Windows.Forms.MessageBox]::Show(
                "Сервер не закрылся за 20 секунд.`nУбить принудительно?`n(риск повреждения мира)",
                'TerrariaBot', 'YesNo', 'Warning')
            if ($r -eq 'Yes') { $p | Stop-Process -Force; Write-PanelLog "Сервер убит принудительно" }
        } else {
            Write-PanelLog "Сервер корректно остановлен"
        }
    } else {
        $r = [System.Windows.Forms.MessageBox]::Show(
            "Сервер запущен не панелью.`nКорректно закрыть — командой 'exit' в его консоли.`n`nУбить принудительно? (риск повреждения мира)",
            'TerrariaBot', 'YesNo', 'Warning')
        if ($r -eq 'Yes') { $p | Stop-Process -Force; Write-PanelLog "Сервер убит принудительно" }
    }
    $script:srv = $null
    $btnStartSrv.Enabled = $true; $btnStopSrv.Enabled = $false
}

function Start-Llm {
    if (Get-LlmProc) { Write-PanelLog "LLM уже запущен"; return }
    if (-not (Test-Path $script:llamaExe)) {
        Write-PanelLog "ОШИБКА: нет $script:llamaExe"
        [System.Windows.Forms.MessageBox]::Show("llama-server.exe не найден.`n`n$($script:llamaExe)", 'TerrariaBot', 'OK', 'Error') | Out-Null
        return
    }
    $a = @('-m', $script:model, '--host','127.0.0.1','--port','8080',
           '-c','4096','-ngl','99','--cache-type-k','q8_0','--cache-type-v','q8_0','-fa','on')
    Start-Process -FilePath $script:llamaExe -ArgumentList $a -WindowStyle Hidden
    Write-PanelLog "LLM запущен (порт 8080)"
    $btnStartLlm.Enabled = $false; $btnStopLlm.Enabled = $true
}

function Stop-Llm {
    $p = Get-LlmProc
    if (-not $p) { Write-PanelLog "LLM не запущен"; return }
    $p | Stop-Process -Force
    Write-PanelLog "LLM остановлен"
    $btnStartLlm.Enabled = $true; $btnStopLlm.Enabled = $false
}

# Автоответчик: смотрит последнюю строку лога, на запросы админа отправляет пароль
$script:lastAutoSent = ''
function Handle-InteractivePrompt($line) {
    if (-not $chkAutoAdmin.Checked) { return }
    if ($script:srv -eq $null -or $script:srv.HasExited) { return }

    $lower = $line.ToLowerInvariant()
    $needsPassword = $lower -match 'enter (the )?password' -or $lower -match 'create (a )?(new )?(super)?admin' -or $lower -match 'password:'
    $needsYes      = $lower -match 'do you want to' -or $lower -match 'continue\? \(y/n\)' -or $lower -match 'overwrite\?'

    if ($needsPassword -and $script:lastAutoSent -ne 'password') {
        try {
            $script:srv.StandardInput.WriteLine($script:adminPass)
            $script:srv.StandardInput.Flush()
            $script:lastAutoSent = 'password'
            Write-PanelLog "[AUTO] отправлен пароль админа"
        } catch {}
    } elseif ($needsYes -and $script:lastAutoSent -ne 'yes') {
        try {
            $script:srv.StandardInput.WriteLine('y')
            $script:srv.StandardInput.Flush()
            $script:lastAutoSent = 'yes'
            Write-PanelLog "[AUTO] отправлено 'y'"
        } catch {}
    }
}

# Таймер: опрос очереди лога + health check + UI статус
$timer = New-Object System.Windows.Forms.Timer
$timer.Interval = 400
$timer.Add_Tick({
    # 1) Дренаж очереди лога
    $added = $false
    while ($script:logQueue.TryDequeue([ref]$null)) {
        # используем локальную переменную через обход
        break
    }
    $batch = @()
    while ($true) {
        $item = $null
        if ($script:logQueue.TryDequeue([ref]$item)) {
            $batch += $item
            Handle-InteractivePrompt $item
        } else { break }
    }
    if ($batch.Count -gt 0) {
        $txtLog.BeginUpdate()
        foreach ($ln in $batch) {
            $color = [System.Drawing.Color]::WhiteSmoke
            $l = $ln.ToLowerInvariant()
            if    ($l -match 'error|fail|exception|fatal') { $color = '#ff6b6b' }
            elseif($l -match 'warn')                       { $color = '#ffd166' }
            elseif($l -match 'listening on port|server started|ready') { $color = '#06d6a0' }
            elseif($l -match 'player .* joined|player .* logged') { $color = '#7ec8e3' }
            elseif($l -match '\[auto\]')                   { $color = '#c792ea' }
            $txtLog.SelectionStart = $txtLog.TextLength
            $txtLog.SelectionColor = $color
            $txtLog.AppendText("$ln`n")
        }
        $txtLog.ScrollToCaret()
        $txtLog.EndUpdate()
        $added = $true
    }

    # 2) Статус сервера
    $sp = Get-ServerProc
    if ($sp) {
        $port = if ([int]::TryParse($txtPort.Text, [ref]$null)) { [int]$txtPort.Text } else { 7777 }
        $open = Test-Port $port
        if ($open) {
            $lblSrvStatus.Text = "● Сервер работает — порт $port открыт (PID $($sp.Id))"
            $lblSrvStatus.ForeColor = '#06d6a0'
        } else {
            $lblSrvStatus.Text = "● Сервер запущен — порт $port ещё не слушает (загрузка?)"
            $lblSrvStatus.ForeColor = '#ffd166'
        }
        $btnStartSrv.Enabled = $false; $btnStopSrv.Enabled = $true
    } else {
        $lblSrvStatus.Text = '● Сервер выключен'
        $lblSrvStatus.ForeColor = 'Gray'
        $btnStartSrv.Enabled = $true; $btnStopSrv.Enabled = $false
    }

    # 3) Статус LLM
    $lp = Get-LlmProc
    if ($lp) {
        $h = Test-LlmHealth
        $lblLlmStatus.Text = "● LLM работает — $h (PID $($lp.Id))"
        $lblLlmStatus.ForeColor = '#06d6a0'
        $btnStartLlm.Enabled = $false; $btnStopLlm.Enabled = $true
    } else {
        $lblLlmStatus.Text = '● LLM выключен'
        $lblLlmStatus.ForeColor = 'Gray'
        $btnStartLlm.Enabled = $true; $btnStopLlm.Enabled = $false
    }
})
$timer.Start()

# Привязки кнопок
$btnStartSrv.Add_Click({ Start-Server })
$btnStopSrv.Add_Click({ Stop-Server })
$btnStartLlm.Add_Click({ Start-Llm })
$btnStopLlm.Add_Click({ Stop-Llm })
$btnOpenLogs.Add_Click({
    $tshockRoot = Join-Path $script:serverWD 'tshock'
    if (Test-Path $tshockRoot) { Start-Process explorer.exe $tshockRoot }
    else { Start-Process explorer.exe $script:serverWD }
})
$btnSend.Add_Click({
    if ($script:srv -and -not $script:srv.HasExited) {
        try {
            $script:srv.StandardInput.WriteLine($txtCmd.Text)
            $script:srv.StandardInput.Flush()
            Write-PanelLog "> $($txtCmd.Text)"
            $txtCmd.Text = ''
        } catch { Write-PanelLog "Не удалось отправить: $_" }
    } else {
        Write-PanelLog "Сервер не под управлением панели (запущен в отдельном окне — вводите в его консоли)"
    }
})
$txtCmd.Add_KeyDown({
    if ($_.KeyCode -eq 'Return') { $btnSend.PerformClick(); $_.SuppressKeyPress = $true }
})

$form.Add_Shown({
    Write-PanelLog "Панель запущена. Корень: $script:root"
    if (-not (Test-Path $script:serverExe)) { Write-PanelLog "ВНИМАНИЕ: TShock.Server.exe отсутствует — сервер запустить нельзя" }
})
$form.Add_FormClosing({
    if (Get-ServerProc) {
        $r = [System.Windows.Forms.MessageBox]::Show("Сервер работает. Остановить его корректно перед выходом?", 'TerrariaBot', 'YesNo', 'Question')
        if ($r -eq 'Yes') { Stop-Server }
    }
    $timer.Stop()
    if (Get-LlmProc) { Stop-Llm }
})

[void]$form.ShowDialog()
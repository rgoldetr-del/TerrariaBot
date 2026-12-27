#Requires -Version 5.1
# TerrariaBot — панель запуска (сервер + LLM). Лицензия GPLv3.
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
[System.Windows.Forms.Application]::EnableVisualStyles()

# --- пути (как в твоих скриптах) ---
$c = Resolve-Path "$env:USERPROFILE\Desktop\*\TerrariaBot" -ErrorAction SilentlyContinue | Select-Object -First 1
$root = if ($c) { $c.Path } elseif ($PSScriptRoot) { Split-Path $PSScriptRoot -Parent } else { throw "TerrariaBot не найден" }
$serverExe = Join-Path $root 'vendor\TShock-1.4.6\TShockLauncher\bin\Release\net9.0\TShock.Server.exe'
$serverWD  = Split-Path $serverExe -Parent
$llamaExe  = Join-Path $root 'vendor\llama.cpp\cuda\llama-server.exe'
$model     = Join-Path $root 'models\qwen2.5-3b-instruct-q4_k_m.gguf'
$script:srv = $null   # процесс сервера, запущенный панелью (нужен для stdin/exit)

function Log($t) { $script:txtLog.AppendText("[$(Get-Date -f HH:mm:ss)] $t`r`n") }
function SrvProc { Get-Process TShock.Server -ErrorAction SilentlyContinue | Select-Object -First 1 }
function LlmProc { Get-Process llama-server  -ErrorAction SilentlyContinue | Select-Object -First 1 }
function PortOpen($port) {
    try { $cl = New-Object System.Net.Sockets.TcpClient
          $ar = $cl.BeginConnect('127.0.0.1', $port, $null, $null)
          $ok = $ar.AsyncWaitHandle.WaitOne(300, $false) -and $cl.Connected
          $cl.Close(); return $ok } catch { return $false }
}
function LlmHealth {
    try { $r = Invoke-WebRequest 'http://127.0.0.1:8080/health' -UseBasicParsing -TimeoutSec 2
          if ($r.StatusCode -eq 200) { return 'готов' } else { return 'загружается' } }
    catch { if ($_.Exception.Response -and [int]$_.Exception.Response.StatusCode -eq 503) { return 'загружается' } return 'нет ответа' }
}

function Start-Llm {
    if (LlmProc) { Log "LLM уже запущен"; return }
    if (-not (Test-Path $llamaExe)) { Log "НЕТ файла: $llamaExe"; return }
    $a = @('-m', $model, '--host','127.0.0.1','--port','8080','-c','4096','-ngl','99',
           '--cache-type-k','q8_0','--cache-type-v','q8_0','-fa','on')
    Start-Process -FilePath $llamaExe -ArgumentList $a -WindowStyle Hidden
    Log "LLM запущен (порт 8080)"
}
function Stop-Llm {
    $p = LlmProc; if (-not $p) { Log "LLM не запущен"; return }
    $p | Stop-Process -Force; Log "LLM остановлен"
}

function Start-Srv {
    if (SrvProc) { Log "Сервер уже запущен"; return }
    if (-not (Test-Path $serverExe)) { Log "НЕТ файла: $serverExe"; return }
    $srvArgs = '-world worlds\TerrariaBotTest.wld -port 7777 -maxplayers 8 -forceupdate'
    if ($script:chkWindow.Checked) {
        Start-Process -FilePath $serverExe -ArgumentList $srvArgs -WorkingDirectory $serverWD
        $script:srv = $null
        Log "Сервер запущен в отдельном окне (exit вводить там)"
    } else {
        $psi = New-Object System.Diagnostics.ProcessStartInfo
        $psi.FileName = $serverExe; $psi.Arguments = $srvArgs; $psi.WorkingDirectory = $serverWD
        $psi.UseShellExecute = $false; $psi.CreateNoWindow = $true
        $psi.RedirectStandardInput = $true
        $script:srv = [System.Diagnostics.Process]::Start($psi)
        Log "Сервер запущен (управляется панелью, порт 7777)"
    }
}
function Stop-Srv {
    $p = SrvProc; if (-not $p) { Log "Сервер не запущен"; return }
    if ($script:srv -and -not $script:srv.HasExited) {
        Log "Отправляю exit серверу..."
        try { $script:srv.StandardInput.WriteLine('exit'); $script:srv.StandardInput.Flush() } catch { }
        if (-not $script:srv.WaitForExit(20000)) {
            $r = [System.Windows.Forms.MessageBox]::Show("Сервер не закрылся за 20 с. Убить принудительно?`n(риск повреждения мира)", "TerrariaBot", 'YesNo', 'Warning')
            if ($r -eq 'Yes') { $p | Stop-Process -Force; Log "Сервер убит принудительно" }
        } else { Log "Сервер корректно остановлен" }
        $script:srv = $null
    } else {
        $r = [System.Windows.Forms.MessageBox]::Show("Сервер запущен не панелью — корректно закрыть его можно командой exit в его консоли.`nУбить принудительно? (риск повреждения мира)", "TerrariaBot", 'YesNo', 'Warning')
        if ($r -eq 'Yes') { $p | Stop-Process -Force; Log "Сервер убит принудительно" }
    }
}

# --- окно ---
$form = New-Object System.Windows.Forms.Form
$form.Text = 'TerrariaBot — панель запуска'; $form.Size = '520,470'
$form.FormBorderStyle = 'FixedSingle'; $form.MaximizeBox = $false; $form.StartPosition = 'CenterScreen'

$lblRoot = New-Object System.Windows.Forms.Label
$lblRoot.Text = "Проект: $root"; $lblRoot.Location = '12,10'; $lblRoot.Size = '480,18'
$form.Controls.Add($lblRoot)

$btnLlm = New-Object System.Windows.Forms.Button
$btnLlm.Text = 'LLM'; $btnLlm.Location = '12,36'; $btnLlm.Size = '110,34'
$btnLlm.Add_Click({ if (LlmProc) { Stop-Llm } else { Start-Llm }; Refresh-Ui })
$form.Controls.Add($btnLlm)
$script:lblLlm = New-Object System.Windows.Forms.Label
$script:lblLlm.Location = '132,44'; $script:lblLlm.Size = '360,20'; $form.Controls.Add($script:lblLlm)

$btnSrv = New-Object System.Windows.Forms.Button
$btnSrv.Text = 'Сервер'; $btnSrv.Location = '12,78'; $btnSrv.Size = '110,34'
$btnSrv.Add_Click({ if (SrvProc) { Stop-Srv } else { Start-Srv }; Refresh-Ui })
$form.Controls.Add($btnSrv)
$script:lblSrv = New-Object System.Windows.Forms.Label
$script:lblSrv.Location = '132,86'; $script:lblSrv.Size = '360,20'; $form.Controls.Add($script:lblSrv)

$script:chkWindow = New-Object System.Windows.Forms.CheckBox
$script:chkWindow.Text = 'Сервер в отдельном окне консоли'; $script:chkWindow.Location = '12,120'; $script:chkWindow.Size = '300,20'
$form.Controls.Add($script:chkWindow)

$btnAllOn = New-Object System.Windows.Forms.Button
$btnAllOn.Text = 'Включить всё'; $btnAllOn.Location = '12,146'; $btnAllOn.Size = '120,30'
$btnAllOn.Add_Click({ Start-Llm; Start-Srv; Refresh-Ui }); $form.Controls.Add($btnAllOn)
$btnAllOff = New-Object System.Windows.Forms.Button
$btnAllOff.Text = 'Выключить всё'; $btnAllOff.Location = '140,146'; $btnAllOff.Size = '120,30'
$btnAllOff.Add_Click({ Stop-Srv; Stop-Llm; Refresh-Ui }); $form.Controls.Add($btnAllOff)
$btnLnk = New-Object System.Windows.Forms.Button
$btnLnk.Text = 'Ярлык на рабочий стол'; $btnLnk.Location = '268,146'; $btnLnk.Size = '224,30'
$btnLnk.Add_Click({
    $ws = New-Object -ComObject WScript.Shell
    $lnk = $ws.CreateShortcut((Join-Path ([Environment]::GetFolderPath('Desktop')) 'TerrariaBot панель.lnk'))
    $lnk.TargetPath = 'powershell.exe'
    $lnk.Arguments = "-NoProfile -STA -ExecutionPolicy Bypass -WindowStyle Hidden -File `"$PSCommandPath`""
    $lnk.WorkingDirectory = $root; $lnk.IconLocation = "$serverExe,0"; $lnk.Save()
    Log "Ярлык создан на рабочем столе"
}); $form.Controls.Add($btnLnk)

$txtCmd = New-Object System.Windows.Forms.TextBox
$txtCmd.Location = '12,186'; $txtCmd.Size = '360,24'; $txtCmd.Text = 'exit'
$form.Controls.Add($txtCmd)
$btnSend = New-Object System.Windows.Forms.Button
$btnSend.Text = 'В консоль сервера'; $btnSend.Location = '378,184'; $btnSend.Size = '114,28'
$btnSend.Add_Click({
    if ($script:srv -and -not $script:srv.HasExited) {
        try { $script:srv.StandardInput.WriteLine($txtCmd.Text); $script:srv.StandardInput.Flush(); Log "> $($txtCmd.Text)" } catch { Log "Не удалось отправить (сервер не под управлением панели)" }
    } else { Log "Сервер не под управлением панели — вводи команду в его окне" }
}); $form.Controls.Add($btnSend)

$script:txtLog = New-Object System.Windows.Forms.TextBox
$script:txtLog.Location = '12,218'; $script:txtLog.Size = '480,180'
$script:txtLog.Multiline = $true; $script:txtLog.ReadOnly = $true; $script:txtLog.ScrollBars = 'Vertical'
$form.Controls.Add($script:txtLog)

function Refresh-Ui {
    $l = LlmProc
    if ($l) { $h = LlmHealth; $script:lblLlm.Text = "● LLM работает — $h"; $script:lblLlm.ForeColor = 'Green'; $btnLlm.Text = 'Выключить LLM' }
    else    { $script:lblLlm.Text = '○ LLM выключен'; $script:lblLlm.ForeColor = 'Gray'; $btnLlm.Text = 'Включить LLM' }
    $s = SrvProc
    if ($s) { $p = PortOpen 7777; $script:lblSrv.Text = "● Сервер работает — порт 7777 $(if($p){'открыт'}else{'ещё не открыт'})"; $script:lblSrv.ForeColor = 'Green'; $btnSrv.Text = 'Выключить сервер' }
    else    { $script:lblSrv.Text = '○ Сервер выключен'; $script:lblSrv.ForeColor = 'Gray'; $btnSrv.Text = 'Включить сервер' }
}
$timer = New-Object System.Windows.Forms.Timer; $timer.Interval = 2000
$timer.Add_Tick({ Refresh-Ui }); $timer.Start()

$form.Add_Shown({ Refresh-Ui; Log "Панель готова. Корень: $root" })
$form.Add_FormClosing({
    if (SrvProc) {
        $r = [System.Windows.Forms.MessageBox]::Show("Сервер работает. Остановить его перед выходом?", "TerrariaBot", 'YesNo', 'Question')
        if ($r -eq 'Yes') { Stop-Srv }
    }
    $timer.Stop()
})
[void]$form.ShowDialog()
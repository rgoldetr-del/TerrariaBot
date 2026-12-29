[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$panelScript = Join-Path $PSScriptRoot 'terrariabot-control-panel.ps1'
if (-not (Test-Path -LiteralPath $panelScript -PathType Leaf)) {
    throw "Control panel script not found: $panelScript"
}

$desktop = [Environment]::GetFolderPath('Desktop')
$shortcutPath = Join-Path $desktop 'TerrariaBot - Control Panel.lnk'
$powerShell = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'

$wsh = New-Object -ComObject WScript.Shell
$shortcut = $wsh.CreateShortcut($shortcutPath)
$shortcut.TargetPath = $powerShell
$shortcut.Arguments = '-NoLogo -NoProfile -STA -ExecutionPolicy Bypass -WindowStyle Hidden -File "' + $panelScript + '"'
$shortcut.WorkingDirectory = $projectRoot
$shortcut.Description = 'Open TerrariaBot control panel'
$gameExe = Join-Path $projectRoot 'local\Terraria1462Bot\Terraria.exe'
if (Test-Path -LiteralPath $gameExe -PathType Leaf) {
    $shortcut.IconLocation = "$gameExe,0"
}
$shortcut.Save()

Write-Host ''
Write-Host 'Shortcut created:' -ForegroundColor Green
Write-Host $shortcutPath
Write-Host 'Double-click it to open the TerrariaBot control panel.'

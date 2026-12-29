[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$startScript = Join-Path $PSScriptRoot 'start-terrariabot.ps1'
if (-not (Test-Path -LiteralPath $startScript -PathType Leaf)) {
    throw "Не найден скрипт запуска: $startScript"
}

$desktop = [Environment]::GetFolderPath('Desktop')
$shortcutPath = Join-Path $desktop 'TerrariaBot - Запуск.lnk'
$powerShell = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'

$wsh = New-Object -ComObject WScript.Shell
$shortcut = $wsh.CreateShortcut($shortcutPath)
$shortcut.TargetPath = $powerShell
$shortcut.Arguments = '-NoLogo -NoProfile -ExecutionPolicy Bypass -File "' + $startScript + '"'
$shortcut.WorkingDirectory = $projectRoot
$shortcut.Description = 'Запуск локального TShock и клиента TerrariaBot'
$gameExe = Join-Path $projectRoot 'local\Terraria1462Bot\Terraria.exe'
if (Test-Path -LiteralPath $gameExe -PathType Leaf) {
    $shortcut.IconLocation = "$gameExe,0"
}
$shortcut.Save()

Write-Host ''
Write-Host 'Ярлык создан:' -ForegroundColor Green
Write-Host $shortcutPath
Write-Host 'Теперь запускай TShock и клиента двойным щелчком по ярлыку на рабочем столе.'

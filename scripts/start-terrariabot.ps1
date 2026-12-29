[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$serverRoot = Join-Path $projectRoot 'vendor\TShock-1.4.6\TShockLauncher\bin\Release\net9.0'
$serverExe = Join-Path $serverRoot 'TShock.Server.exe'
$world = Join-Path $serverRoot 'worlds\TerrariaBotTest.wld'
$gameCopy = Join-Path $projectRoot 'local\Terraria1462Bot'
$config = Join-Path $projectRoot 'local\adapter-bot.json'
$launcher = Join-Path $projectRoot 'client\ClientLauncher\bin\Release\net48\ClientLauncher.exe'

Write-Host ''
Write-Host '=== TerrariaBot launcher ===' -ForegroundColor Cyan
Write-Host "Project: $projectRoot"

$missing = @()
foreach ($entry in @(
    @{ Path = $serverExe; Label = 'TShock.Server.exe' },
    @{ Path = $world; Label = 'TerrariaBotTest.wld' },
    @{ Path = (Join-Path $gameCopy 'Terraria.exe'); Label = 'Bot Terraria.exe' },
    @{ Path = $config; Label = 'adapter-bot.json' },
    @{ Path = $launcher; Label = 'ClientLauncher.exe (build)' }
)) {
    if (-not (Test-Path -LiteralPath $entry.Path -PathType Leaf)) {
        $missing += "$($entry.Label): $($entry.Path)"
    }
}
if ($missing.Count -gt 0) {
    Write-Host 'Не найдены необходимые файлы:' -ForegroundColor Red
    $missing | ForEach-Object { Write-Host " - $_" -ForegroundColor Red }
    Write-Host ''
    Write-Host 'Проверь локальную сборку TShock, тестовый мир и шаг сборки Client Adapter.'
    Read-Host 'Нажми Enter для закрытия'
    exit 1
}

# Do not accidentally start a second dedicated server.
$existingServer = Get-Process -Name 'TShock.Server' -ErrorAction SilentlyContinue
if ($existingServer) {
    Write-Host 'TShock.Server уже запущен. Второй экземпляр не запускаю.' -ForegroundColor Yellow
    Write-Host 'Если это нужный сервер, продолжай. Если нет — штатно останови его командой exit.'
    $startServer = $false
}
else {
    $startServer = $true
}

if ($startServer) {
    Write-Host 'Запускаю TShock...' -ForegroundColor Green
    $serverArgs = '-world worlds\TerrariaBotTest.wld -port 7777 -maxplayers 8 -forceupdate'
    $serverProcess = Start-Process -FilePath $serverExe -ArgumentList $serverArgs -WorkingDirectory $serverRoot -PassThru
    Write-Host "TShock запущен (PID $($serverProcess.Id)); его консоль откроется отдельно."
    Start-Sleep -Seconds 3
}

Write-Host 'Запускаю клиент бота...' -ForegroundColor Green
$launcherArgs = '--game "{0}" --config "{1}"' -f $gameCopy, $config
$botProcess = Start-Process -FilePath $launcher -ArgumentList $launcherArgs -WorkingDirectory $projectRoot -PassThru
Write-Host "Лаунчер запущен (PID $($botProcess.Id)). Дождись открытия Terraria."

Write-Host ''
Write-Host 'Готово. Подключи оба клиента к 127.0.0.1:7777 через Multiplayer.' -ForegroundColor Cyan
Write-Host 'Для остановки сервера введи exit в окне TShock. Клиент бота закрой обычным способом.'
Read-Host 'Нажми Enter, чтобы закрыть это окно'

param(
    [string]$ClientAssemblyPath = '',
    [string]$ServerAssemblyPath = '',
    [string]$OutputDirectory = ''
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$project = Join-Path $PSScriptRoot 'EngineApiProbe\EngineApiProbe.csproj'

if ([string]::IsNullOrWhiteSpace($OutputDirectory)) {
    $OutputDirectory = Join-Path $repoRoot 'local\tests\engine-api'
}

if ([string]::IsNullOrWhiteSpace($ClientAssemblyPath)) {
    $candidate = 'C:\Program Files (x86)\Steam\steamapps\common\Terraria\Terraria.exe'
    if (Test-Path -LiteralPath $candidate -PathType Leaf) {
        $ClientAssemblyPath = $candidate
    }
}

if ([string]::IsNullOrWhiteSpace($ServerAssemblyPath)) {
    $serverCandidates = @(
        (Join-Path $repoRoot 'vendor\TShock-1.4.6\TShockLauncher\bin\Release\net9.0\bin\TerrariaServer.dll'),
        (Join-Path $repoRoot 'vendor\TShock-1.4.6\TShockLauncher\bin\Release\net9.0\TerrariaServer.dll'),
        (Join-Path $repoRoot 'vendor\TShock-1.4.6\TShockLauncher\bin\Release\net9.0\TerrariaServer.exe')
    )
    $ServerAssemblyPath = $serverCandidates |
        Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } |
        Select-Object -First 1

    if ([string]::IsNullOrWhiteSpace($ServerAssemblyPath)) {
        $vendor = Join-Path $repoRoot 'vendor\TShock-1.4.6'
        if (Test-Path -LiteralPath $vendor -PathType Container) {
            $ServerAssemblyPath = Get-ChildItem -LiteralPath $vendor -Recurse -File |
                Where-Object { $_.Name -in @('TerrariaServer.dll', 'TerrariaServer.exe') } |
                Select-Object -First 1 -ExpandProperty FullName
        }
    }
}

if ([string]::IsNullOrWhiteSpace($ClientAssemblyPath) -and
    [string]::IsNullOrWhiteSpace($ServerAssemblyPath)) {
    throw 'Не найдены Terraria.exe и TerrariaServer.dll. Передай -ClientAssemblyPath и/или -ServerAssemblyPath.'
}

$arguments = @(
    'run',
    '--project', $project,
    '--configuration', 'Release',
    '--',
    '--out', $OutputDirectory
)

if (-not [string]::IsNullOrWhiteSpace($ClientAssemblyPath)) {
    if (-not (Test-Path -LiteralPath $ClientAssemblyPath -PathType Leaf)) {
        throw "Клиентская сборка не найдена: $ClientAssemblyPath"
    }
    $arguments += @('--client', (Resolve-Path -LiteralPath $ClientAssemblyPath).Path)
}

if (-not [string]::IsNullOrWhiteSpace($ServerAssemblyPath)) {
    if (-not (Test-Path -LiteralPath $ServerAssemblyPath -PathType Leaf)) {
        throw "Серверная сборка не найдена: $ServerAssemblyPath"
    }
    $arguments += @('--server', (Resolve-Path -LiteralPath $ServerAssemblyPath).Path)
}

Write-Host 'Игра и сервер не запускаются: анализируются только метаданные файлов сборок.'
Write-Host "Отчёты: $OutputDirectory"
Push-Location $repoRoot
try {
    & dotnet @arguments
    if ($LASTEXITCODE -ne 0) {
        throw "Engine API probe завершился с кодом $LASTEXITCODE."
    }
}
finally {
    Pop-Location
}

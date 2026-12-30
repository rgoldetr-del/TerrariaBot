param(
    [string]$ClientAssemblyPath = '',
    [string]$ServerAssemblyPath = '',
    [string]$OutputDirectory = '',
    [string[]]$AdditionalSearchDirectories = @()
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
    throw 'Terraria.exe and TerrariaServer.dll were not found. Pass -ClientAssemblyPath and/or -ServerAssemblyPath.'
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
        throw "Client assembly not found: $ClientAssemblyPath"
    }
    $arguments += @('--client', (Resolve-Path -LiteralPath $ClientAssemblyPath).Path)
}

if (-not [string]::IsNullOrWhiteSpace($ServerAssemblyPath)) {
    if (-not (Test-Path -LiteralPath $ServerAssemblyPath -PathType Leaf)) {
        throw "Server assembly not found: $ServerAssemblyPath"
    }
    $arguments += @('--server', (Resolve-Path -LiteralPath $ServerAssemblyPath).Path)
}

foreach ($directory in $AdditionalSearchDirectories) {
    if (-not (Test-Path -LiteralPath $directory -PathType Container)) {
        throw "Additional assembly search directory not found: $directory"
    }
    $arguments += @('--search-dir', (Resolve-Path -LiteralPath $directory).Path)
}

Write-Host 'The game and server will NOT be started. Only assembly metadata is inspected.'
Write-Host "Reports: $OutputDirectory"
Push-Location $repoRoot
try {
    & dotnet @arguments
    if ($LASTEXITCODE -ne 0) {
        throw "Engine API probe failed with exit code $LASTEXITCODE."
    }
}
finally {
    Pop-Location
}

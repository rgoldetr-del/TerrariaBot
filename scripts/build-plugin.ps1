[CmdletBinding()]
param(
    [string]$TShockRoot = $env:TSHOCK_ROOT,
    [string]$TShockApiDll,
    [string]$TerrariaServerDll,
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Release"
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
$project = Join-Path $repoRoot "plugin\TerrariaBot\TerrariaBot.csproj"

if (-not $TShockRoot) {
    $TShockRoot = Join-Path $repoRoot "vendor\TShock-1.4.6\TShockLauncher\bin\Release\net9.0"
}

function Resolve-RequiredDll {
    param(
        [string]$ExplicitPath,
        [string]$Root,
        [string]$FileName
    )

    if ($ExplicitPath) {
        if (-not (Test-Path -LiteralPath $ExplicitPath -PathType Leaf)) {
            throw "$FileName was not found at: $ExplicitPath"
        }

        $resolved = (Resolve-Path -LiteralPath $ExplicitPath).Path
        if ([IO.Path]::GetFileName($resolved) -ine $FileName) {
            throw "Expected a file named $FileName, received: $resolved"
        }
        return $resolved
    }

    if (-not (Test-Path -LiteralPath $Root -PathType Container)) {
        throw "TShock root directory does not exist: $Root. Pass -TShockRoot or exact DLL paths."
    }

    $matches = @(Get-ChildItem -LiteralPath $Root -Filter $FileName -File -Recurse -ErrorAction SilentlyContinue)
    if ($matches.Count -eq 0) {
        throw "Could not find $FileName under '$Root'. Pass the exact path with the matching DLL parameter."
    }
    if ($matches.Count -gt 1) {
        $paramName = "TShockApiDll"
        if ($FileName -eq "TerrariaServer.dll") {
            $paramName = "TerrariaServerDll"
        }
        $found = ($matches | ForEach-Object { "  $($_.FullName)" }) -join [Environment]::NewLine
        throw ("Found more than one " + $FileName + " under '" + $Root + "'. Pass -" + $paramName + " with the exact file path:" + [Environment]::NewLine + $found)
    }

    return $matches[0].FullName
}

$apiPath = Resolve-RequiredDll -ExplicitPath $TShockApiDll -Root $TShockRoot -FileName "TShockAPI.dll"
$terrariaPath = Resolve-RequiredDll -ExplicitPath $TerrariaServerDll -Root $TShockRoot -FileName "TerrariaServer.dll"

Write-Host "TShockAPI:      $apiPath"
Write-Host "TerrariaServer: $terrariaPath"
Write-Host "Building against the supplied TShock assemblies..."

$buildArgs = @(
    "build",
    $project,
    "--configuration", $Configuration,
    "-p:TShockApiDll=$apiPath",
    "-p:TerrariaServerDll=$terrariaPath"
)

& dotnet @buildArgs
if ($LASTEXITCODE -ne 0) {
    throw "Plugin build failed with exit code $LASTEXITCODE."
}

Write-Host ""
Write-Host "Plugin build succeeded:"
Write-Host (Join-Path $repoRoot "plugin\TerrariaBot\bin\$Configuration\net9.0\TerrariaBot.dll")

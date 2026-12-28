[CmdletBinding()]
param(
    [switch]$SkipBuild
)

$ErrorActionPreference = "Stop"
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
Set-Location $repoRoot

function Invoke-Checked {
    param(
        [Parameter(Mandatory = $true)][string]$FilePath,
        [Parameter(Mandatory = $true)][string[]]$Arguments
    )

    Write-Host ""
    Write-Host ("> " + $FilePath + " " + ($Arguments -join " ")) -ForegroundColor Cyan
    & $FilePath @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "Command failed with exit code $LASTEXITCODE"
    }
}

$dotnet = (Get-Command dotnet -ErrorAction Stop).Source
$harnessProject = "tools/AdapterPipeHarness/AdapterPipeHarness.csproj"

Write-Host "TerrariaBot Client Adapter tests" -ForegroundColor Green
Write-Host "Repository: $repoRoot"

Invoke-Checked -FilePath $dotnet -Arguments @("--version")

if (-not $SkipBuild) {
    Invoke-Checked -FilePath $dotnet -Arguments @(
        "build", "client/ClientAdapter/ClientAdapter.csproj",
        "--configuration", "Release"
    )

    Invoke-Checked -FilePath $dotnet -Arguments @(
        "build", "client/ClientLauncher/ClientLauncher.csproj",
        "--configuration", "Release"
    )

    Invoke-Checked -FilePath $dotnet -Arguments @(
        "build", $harnessProject,
        "--configuration", "Release"
    )
}

Invoke-Checked -FilePath $dotnet -Arguments @(
    "run", "--project", $harnessProject,
    "--configuration", "Release", "--no-build", "--", "--selftest"
)

$launcher = Join-Path $repoRoot "client/ClientLauncher/bin/Release/net48/ClientLauncher.exe"
$harness = Join-Path $repoRoot "tools/AdapterPipeHarness/bin/Release/net9.0/AdapterPipeHarness.dll"

Write-Host ""
Write-Host "Build and protocol checks passed." -ForegroundColor Green
if (Test-Path $launcher) {
    Write-Host "Launcher: $launcher"
} else {
    Write-Warning "Launcher output was not found at the default net48 path. Inspect the build output."
}
if (Test-Path $harness) {
    Write-Host "Harness:  $harness"
} else {
    Write-Warning "Harness output was not found at the expected net9.0 path."
}
Write-Host "For live Terraria checks, see docs/CLIENT_ADAPTER_TESTING.md."

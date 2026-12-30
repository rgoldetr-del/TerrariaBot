[CmdletBinding()]
param(
    [switch]$SkipBuild,
    [ValidateSet("Debug", "$Configuration")]
    [string]$Configuration = "$Configuration"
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
$runtimeHarnessProject = "tools/ClientRuntimePipeHarness/ClientRuntimePipeHarness.csproj"
$steeringTestsProject = "tests/TerrariaBot.SteeringTests/TerrariaBot.SteeringTests.csproj"

Write-Host "TerrariaBot Client Adapter tests" -ForegroundColor Green
Write-Host "Repository: $repoRoot"

Invoke-Checked -FilePath $dotnet -Arguments @("--version")

if (-not $SkipBuild) {
    Invoke-Checked -FilePath $dotnet -Arguments @(
        "build", "client/ClientAdapter/ClientAdapter.csproj",
        "--configuration", "$Configuration"
    )

    Invoke-Checked -FilePath $dotnet -Arguments @(
        "build", "client/ClientLauncher/ClientLauncher.csproj",
        "--configuration", "$Configuration"
    )

    Invoke-Checked -FilePath $dotnet -Arguments @(
        "build", $harnessProject,
        "--configuration", "$Configuration"
    )

    Invoke-Checked -FilePath $dotnet -Arguments @(
        "build", $runtimeHarnessProject,
        "--configuration", "$Configuration"
    )

    Invoke-Checked -FilePath $dotnet -Arguments @(
        "build", $steeringTestsProject,
        "--configuration", "$Configuration"
    )
}

Invoke-Checked -FilePath $dotnet -Arguments @(
    "run", "--project", $harnessProject,
    "--configuration", "$Configuration", "--no-build", "--", "--selftest"
)

Invoke-Checked -FilePath $dotnet -Arguments @(
    "run", "--project", $runtimeHarnessProject,
    "--configuration", "$Configuration", "--no-build", "--", "--selftest"
)

Invoke-Checked -FilePath $dotnet -Arguments @(
    "run", "--project", $steeringTestsProject,
    "--configuration", "$Configuration", "--no-build"
)

& (Join-Path $PSScriptRoot "test-genuine-client-architecture.ps1")
if ($LASTEXITCODE -ne 0) {
    throw "Genuine-client architecture check failed with exit code $LASTEXITCODE"
}

$launcher = Join-Path $repoRoot "client/ClientLauncher/bin/$Configuration/net48/ClientLauncher.exe"
$harness = Join-Path $repoRoot "tools/AdapterPipeHarness/bin/$Configuration/net9.0/AdapterPipeHarness.dll"
$runtimeHarness = Join-Path $repoRoot "tools/ClientRuntimePipeHarness/bin/$Configuration/net9.0/ClientRuntimePipeHarness.dll"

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
if (Test-Path $runtimeHarness) {
    Write-Host "IPC:      $runtimeHarness"
} else {
    Write-Warning "Client runtime pipe harness output was not found at the expected net9.0 path."
}
Write-Host "For live Terraria checks, see docs/CLIENT_ADAPTER_TESTING.md."

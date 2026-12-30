param(
    [string]$InspectionPath = '',
    [string]$OutputPath = ''
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot

if ([string]::IsNullOrWhiteSpace($InspectionPath)) {
    $InspectionPath = Join-Path $repoRoot 'local\tests\engine-api\inspection.txt'
}
if ([string]::IsNullOrWhiteSpace($OutputPath)) {
    $OutputPath = Join-Path $repoRoot 'local\tests\engine-api\mobility-engine-bootstrap.txt'
}
if (-not (Test-Path -LiteralPath $InspectionPath -PathType Leaf)) {
    throw "Inspection report not found: $InspectionPath"
}

$raw = [System.IO.File]::ReadAllText((Resolve-Path -LiteralPath $InspectionPath).Path)
$headerText = '--- Vanilla mobility engine methods / headless bootstrap IL ---'
$headers = [regex]::Matches($raw, '(?m)^--- [^\r\n]+ ---\r?$')
$builder = [System.Text.StringBuilder]::new()
$included = 0
$lastAssemblyName = $null

for ($index = 0; $index -lt $headers.Count; $index++) {
    $header = $headers[$index]
    if ($header.Value.TrimEnd() -ne $headerText) {
        continue
    }

    $prefix = $raw.Substring(0, $header.Index)
    $assemblyMatches = [regex]::Matches(
        $prefix,
        '(?m)^========== (?<name>.+?) ==========\r?$'
    )
    $assemblyName = if ($assemblyMatches.Count -gt 0) {
        $assemblyMatches[$assemblyMatches.Count - 1].Groups['name'].Value
    }
    else {
        'Unknown assembly'
    }

    if ($assemblyName -ne $lastAssemblyName) {
        [void]$builder.AppendLine(("========== {0} ==========" -f $assemblyName))
        [void]$builder.AppendLine()
        $lastAssemblyName = $assemblyName
    }

    $sectionStart = $header.Index
    $sectionEnd = if ($index + 1 -lt $headers.Count) {
        $headers[$index + 1].Index
    }
    else {
        $raw.Length
    }

    [void]$builder.Append($raw.Substring($sectionStart, $sectionEnd - $sectionStart))
    [void]$builder.AppendLine()
    $included++
}

if ($included -eq 0) {
    throw "Mobility engine section was not found. Rerun tests\inspect-engine-api.ps1 with the current repository version."
}

$outputDirectory = Split-Path -Parent $OutputPath
if (-not [string]::IsNullOrWhiteSpace($outputDirectory)) {
    New-Item -ItemType Directory -Force -Path $outputDirectory | Out-Null
}
[System.IO.File]::WriteAllText(
    [System.IO.Path]::GetFullPath($OutputPath),
    $builder.ToString(),
    [System.Text.UTF8Encoding]::new($false)
)

$fileInfo = Get-Item -LiteralPath $OutputPath
$lineCount = ($builder.ToString() -split "\r?\n").Length
Write-Host ("Mobility engine context saved: {0} ({1} lines, {2} bytes, {3} assembly sections)" -f $fileInfo.FullName, $lineCount, $fileInfo.Length, $included)

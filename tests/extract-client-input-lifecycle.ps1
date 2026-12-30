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
    $OutputPath = Join-Path $repoRoot 'local\tests\engine-api\client-input-lifecycle.txt'
}
if (-not (Test-Path -LiteralPath $InspectionPath -PathType Leaf)) {
    throw "Inspection report not found: $InspectionPath"
}

$raw = [System.IO.File]::ReadAllText((Resolve-Path -LiteralPath $InspectionPath).Path)
$wantedHeader = '^--- (Exact client input pipeline / hook callback IL|Trigger / Player\.control\* field access bridge|Static initialization / constructors: client engine dependency hints|Main\.DoUpdate and client input sampling IL|NetMessage\.SendData / TrySendData IL around PlayerControls and transform encoding|Main world-tick dispatch IL|Player\.Update movement gates \(nearby IL instructions\)|InputMode enum constants used by CopyInto) ---$'
$headers = [regex]::Matches($raw, '(?m)^--- [^\r\n]+ ---\r?$')
$builder = [System.Text.StringBuilder]::new()
$included = 0
$lastAssemblyName = $null

for ($index = 0; $index -lt $headers.Count; $index++) {
    $header = $headers[$index]
    if ($header.Value.TrimEnd() -notmatch $wantedHeader) {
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
    throw 'No input-lifecycle sections were found. Rerun tests\inspect-engine-api.ps1 with the latest repository version.'
}

$bridgeHeader = '--- Trigger / Player.control* field access bridge ---'
$extracted = $builder.ToString()
if ($raw.Contains($bridgeHeader) -and -not $extracted.Contains($bridgeHeader)) {
    throw 'The trigger-to-Player.control* bridge section exists in the inspection report but was not extracted.'
}

$outputDirectory = Split-Path -Parent $OutputPath
if (-not [string]::IsNullOrWhiteSpace($outputDirectory)) {
    New-Item -ItemType Directory -Force -Path $outputDirectory | Out-Null
}
[System.IO.File]::WriteAllText(
    [System.IO.Path]::GetFullPath($OutputPath),
    $extracted,
    [System.Text.UTF8Encoding]::new($false)
)

$lineCount = ($extracted -split "\r?\n").Length
$fileInfo = Get-Item -LiteralPath $OutputPath
Write-Host ("Input lifecycle report saved: {0} ({1} lines, {2} bytes, {3} sections)" -f $fileInfo.FullName, $lineCount, $fileInfo.Length, $included)

$headers = [regex]::Matches($raw, '(?m)^--- [^\r\n]+ ---\r?$')
$builder = [System.Text.StringBuilder]::new()
$included = 0
$lastAssemblyName = $null

for ($index = 0; $index -lt $headers.Count; $index++) {
    $header = $headers[$index]
    if ($header.Value.TrimEnd() -notmatch $wantedHeader) {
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
    throw 'No input-lifecycle sections were found. Rerun tests\inspect-engine-api.ps1 with the latest repository version.'
}

$bridgeHeader = '--- Trigger / Player.control* field access bridge ---'
$extracted = $builder.ToString()
if ($raw.Contains($bridgeHeader) -and -not $extracted.Contains($bridgeHeader)) {
    throw 'The trigger-to-Player.control* bridge section exists in the inspection report but was not extracted.'
}

$outputDirectory = Split-Path -Parent $OutputPath
if (-not [string]::IsNullOrWhiteSpace($outputDirectory)) {
    New-Item -ItemType Directory -Force -Path $outputDirectory | Out-Null
}
[System.IO.File]::WriteAllText(
    [System.IO.Path]::GetFullPath($OutputPath),
    $extracted,
    [System.Text.UTF8Encoding]::new($false)
)

$lineCount = ($extracted -split "\r?\n").Length
$fileInfo = Get-Item -LiteralPath $OutputPath
Write-Host ("Input lifecycle report saved: {0} ({1} lines, {2} bytes, {3} sections)" -f $fileInfo.FullName, $lineCount, $fileInfo.Length, $included)

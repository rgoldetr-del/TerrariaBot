param(
    [Parameter(Mandatory=$true)][string]$Url,
    [Parameter(Mandatory=$true)][string]$OutFile,
    [long]$ExpectedSize = 0
)
$ErrorActionPreference = 'Continue'
$dir = Split-Path -Parent $OutFile
if ($dir -and -not (Test-Path $dir)) { New-Item -ItemType Directory -Force -Path $dir | Out-Null }

if ($ExpectedSize -le 0) {
    $hdr = curl.exe -sIL --max-time 60 $Url 2>$null
    $lenLine = $hdr | Select-String -Pattern '^\s*content-length:\s*(\d+)' | Select-Object -Last 1
    if ($lenLine) { $ExpectedSize = [long]$lenLine.Matches[0].Groups[1].Value }
}
"target=$OutFile expected=$ExpectedSize"

for ($i = 1; $i -le 200; $i++) {
    $cur = if (Test-Path $OutFile) { (Get-Item $OutFile).Length } else { 0 }
    if ($ExpectedSize -gt 0 -and $cur -ge $ExpectedSize) {
        "DONE $OutFile size=$cur attempts=$($i-1)"
        exit 0
    }
    curl.exe -sS -L -C - --max-time 240 --connect-timeout 20 -o $OutFile $Url 2>&1 | Out-Null
    $new = if (Test-Path $OutFile) { (Get-Item $OutFile).Length } else { 0 }
    "[$i] $([math]::Round($new/1MB,1)) / $([math]::Round($ExpectedSize/1MB,1)) MB"
    if ($ExpectedSize -gt 0 -and $new -ge $ExpectedSize) {
        "DONE $OutFile size=$new attempts=$i"
        exit 0
    }
    Start-Sleep -Seconds 2
}
"GAVEUP $OutFile"
exit 1

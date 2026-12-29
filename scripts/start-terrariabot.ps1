[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$panel = Join-Path $PSScriptRoot 'terrariabot-control-panel.ps1'
if (-not (Test-Path -LiteralPath $panel -PathType Leaf)) {
    throw "Control panel script not found: $panel"
}

& $panel

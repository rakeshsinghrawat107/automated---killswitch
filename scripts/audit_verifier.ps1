$repoRoot = Split-Path -Parent $PSScriptRoot
$scriptPath = Join-Path $repoRoot 'scripts/ks.ps1'
powershell -ExecutionPolicy Bypass -File $scriptPath audit verify

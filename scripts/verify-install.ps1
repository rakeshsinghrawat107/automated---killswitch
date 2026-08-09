$repoRoot = Split-Path -Parent $PSScriptRoot
$scriptPath = Join-Path $repoRoot 'scripts/ks.ps1'
powershell -ExecutionPolicy Bypass -File $scriptPath version
powershell -ExecutionPolicy Bypass -File $scriptPath status
powershell -ExecutionPolicy Bypass -File $scriptPath doctor

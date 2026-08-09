$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$installScript = Join-Path $repoRoot 'scripts/install.ps1'
$startScript = Join-Path $repoRoot 'scripts/start.ps1'
$doctorScript = Join-Path $repoRoot 'scripts/doctor.ps1'
$ksScript = Join-Path $repoRoot 'scripts/ks.ps1'
$reactivateHelper = Join-Path $repoRoot 'scripts/reactivate-helper.ps1'
$auditScript = Join-Path $repoRoot 'scripts/audit_verifier.ps1'

& $installScript
& powershell -ExecutionPolicy Bypass -File $startScript
$state = & powershell -ExecutionPolicy Bypass -File $ksScript status | ConvertFrom-Json
if ($state.state -ne 'READY') {
    throw "Expected READY state, got $($state.state)"
}

& powershell -ExecutionPolicy Bypass -File $doctorScript | Out-Null
& powershell -ExecutionPolicy Bypass -File $ksScript kill
$lockedState = & powershell -ExecutionPolicy Bypass -File $ksScript status | ConvertFrom-Json
if ($lockedState.state -ne 'LOCKED') {
    throw "Expected LOCKED state, got $($lockedState.state)"
}

& powershell -ExecutionPolicy Bypass -File $reactivateHelper -NoPrompt
& powershell -ExecutionPolicy Bypass -File $ksScript unlock
$recoveryState = & powershell -ExecutionPolicy Bypass -File $ksScript status | ConvertFrom-Json
if ($recoveryState.state -ne 'RECOVERY') {
    throw "Expected RECOVERY state, got $($recoveryState.state)"
}

& powershell -ExecutionPolicy Bypass -File $auditScript | Out-Null
Write-Host 'Smoke tests passed.'

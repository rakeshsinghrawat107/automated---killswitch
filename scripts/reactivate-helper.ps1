param(
    [switch]$Force,
    [switch]$NoPrompt
)

$repoRoot = Split-Path -Parent $PSScriptRoot
$runtimeDir = Join-Path $repoRoot 'runtime'
$recoveryTokenPath = Join-Path $runtimeDir 'recovery_token.json'
New-Item -ItemType Directory -Path $runtimeDir -Force | Out-Null

$principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
$elevated = $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)

if (-not $elevated -and -not $Force -and -not $NoPrompt) {
    $scriptPath = $MyInvocation.MyCommand.Path
    $arguments = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $scriptPath, '-Force')
    Start-Process -FilePath 'powershell.exe' -Verb RunAs -ArgumentList $arguments -Wait
    exit $LASTEXITCODE
}

$payload = [ordered]@{
    authorized = $true
    elevated = $elevated
    approved_by = 'local-user'
    timestamp = (Get-Date).ToString('o')
}

Set-Content -Path $recoveryTokenPath -Value ($payload | ConvertTo-Json -Depth 5) -Encoding UTF8
Write-Host "Recovery token written to $recoveryTokenPath"

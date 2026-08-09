$repoRoot = Split-Path -Parent $PSScriptRoot
$runtimeDir = Join-Path $repoRoot 'runtime'
if (Test-Path $runtimeDir) {
    Remove-Item -Path $runtimeDir -Recurse -Force
}
Write-Host 'Runtime removed.'

$repoRoot = Split-Path -Parent $PSScriptRoot
$projectPath = Join-Path $repoRoot 'src/KillSwitch.Supervisor/KillSwitch.Supervisor.csproj'
$runtimeDir = Join-Path $repoRoot 'runtime'
$configDir = Join-Path $repoRoot 'config'

New-Item -ItemType Directory -Path $runtimeDir -Force | Out-Null
New-Item -ItemType Directory -Path $configDir -Force | Out-Null

$dotnetExe = 'C:\Program Files\dotnet\dotnet.exe'
if (-not (Test-Path $dotnetExe)) {
    $dotnetExe = (Get-Command dotnet -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty Source)
}

& $dotnetExe restore $projectPath
& $dotnetExe build $projectPath -c Release

Write-Host 'Installation complete.'

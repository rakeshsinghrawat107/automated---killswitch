param(
    [Parameter(ValueFromRemainingArguments = $true)]
    [string[]]$Arguments
)

$repoRoot = Split-Path -Parent $PSScriptRoot
$projectPath = Join-Path $repoRoot 'src/KillSwitch.Supervisor/KillSwitch.Supervisor.csproj'
$dotnetExe = 'C:\Program Files\dotnet\dotnet.exe'
if (-not (Test-Path $dotnetExe)) {
    $dotnetExe = (Get-Command dotnet -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty Source)
}

if (-not (Test-Path $projectPath)) {
    throw "Project not found: $projectPath"
}

& $dotnetExe run --project $projectPath -- @Arguments

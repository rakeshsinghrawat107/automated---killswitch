$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$projectPath = Join-Path $repoRoot '..\src\KillSwitch.Supervisor\KillSwitch.Supervisor.csproj'
$clientScript = Join-Path $repoRoot '..\scripts\service_client.ps1'

$dotnet = 'C:\Program Files\dotnet\dotnet.exe'
$serviceProcess = Start-Process -FilePath $dotnet -ArgumentList 'run', '--project', $projectPath, '--', 'service' -NoNewWindow -PassThru
Start-Sleep -Seconds 3

try {
    $statusJson = & powershell -ExecutionPolicy Bypass -File $clientScript -Operation status | Out-String
    $status = $statusJson | ConvertFrom-Json
    if ($status.result.supervisorState -ne 'STARTING' -and $status.result.supervisorState -ne 'READY') {
        throw "Expected STARTING or READY state, got $($status.result.supervisorState)"
    }

    Write-Host "Service responded with state: $($status.result.supervisorState)"

    $payload = '{"executable":"C:/Windows/System32/WindowsPowerShell/v1.0/powershell.exe","arguments":["-NoProfile","-ExecutionPolicy","Bypass","-Command","Write-Output \'service test\'" ] }'
    $startResponseJson = & powershell -ExecutionPolicy Bypass -File $clientScript -Operation start_process -Payload $payload | Out-String
    $startResponse = $startResponseJson | ConvertFrom-Json

    if ($startResponse.status -ne 'ok') {
        throw "Service failed to start process: $($startResponse.error)"
    }

    Write-Host "Started process PID: $($startResponse.result.processId)"

    & powershell -ExecutionPolicy Bypass -File $clientScript -Operation kill | Out-Null
    $lockedJson = & powershell -ExecutionPolicy Bypass -File $clientScript -Operation status | Out-String
    $lockedResponse = $lockedJson | ConvertFrom-Json
    if ($lockedResponse.result.supervisorState -ne 'LOCKED') {
        throw "Expected LOCKED state after kill, got $($lockedResponse.result.supervisorState)"
    }

    Write-Host 'Service smoke test passed.'
}
finally {
    if ($serviceProcess -and -not $serviceProcess.HasExited) {
        $serviceProcess | Stop-Process -Force
    }
}

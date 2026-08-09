# Agent runner script for KILL-SWITCH
# Interactive text-based agent. Writes a write-ahead action log (JSONL) before executing actions
# and appends action_result entries after execution. Supports a KILL SWITCH command which calls the
# kill_switch handler to perform reversal steps.

param()

$RepoRoot = 'D:\KILL-SWITCH'
$ActionLog = 'D:\KILL-SWITCH\.agent-action-log.jsonl'
$AuditFile  = 'D:\KILL-SWITCH\.agent-audit.log'
$SupervisorStatePath = Join-Path $RepoRoot 'runtime/supervisor_state.json'

function Compute-Hash([string]$input) {
    $bytes = [System.Text.Encoding]::UTF8.GetBytes($input)
    $sha256 = [System.Security.Cryptography.SHA256]::Create()
    $hash = $sha256.ComputeHash($bytes)
    -join ($hash | ForEach-Object { $_.ToString('x2') })
}

function Read-LastEntryHash([string]$filePath) {
    if (-not (Test-Path $filePath)) { return $null }
    $lines = Get-Content -Path $filePath -Raw -ErrorAction SilentlyContinue
    if (-not $lines) { return $null }
    $lastLine = ($lines -split "\r?\n" | Where-Object { $_ -ne '' } | Select-Object -Last 1)
    try {
        $obj = $lastLine | ConvertFrom-Json
        return $obj.entry_hash
    } catch { return $null }
}

function Write-JsonLine([string]$filePath, [hashtable]$entry) {
    $prevHash = Read-LastEntryHash $filePath
    if ($prevHash) { $entry.prev_hash = $prevHash } else { $entry.prev_hash = $null }

    # Compute entry_hash deterministically from the entry without entry_hash
    $temp = @{}
    foreach ($k in $entry.Keys) { if ($k -ne 'entry_hash') { $temp[$k] = $entry[$k] } }
    $jsonForHash = $temp | ConvertTo-Json -Depth 10
    $entry.entry_hash = Compute-Hash($jsonForHash)

    $jsonLine = $entry | ConvertTo-Json -Depth 10
    # Make single-line JSON (remove newlines)
    $jsonLine = $jsonLine -replace "\r?\n", ' '
    Add-Content -Path $filePath -Value $jsonLine -Encoding UTF8
}

function Write-Audit([string]$message, [hashtable]$meta) {
    $entry = @{
        id = [guid]::NewGuid().ToString();
        timestamp = (Get-Date).ToString('o');
        actor = 'agent';
        event = $message;
        metadata = $meta
    }
    Write-JsonLine -filePath $AuditFile -entry $entry
}

function Test-SupervisorLocked {
    if (-not (Test-Path $SupervisorStatePath)) { return $false }
    try {
        $state = Get-Content -Raw -Path $SupervisorStatePath | ConvertFrom-Json
        return ($state.CurrentState -eq 'LOCKED' -or $state.RequiresRecovery -eq $true)
    } catch {
        return $false
    }
}

# Ensure action log and audit file exist
New-Item -Path $ActionLog -ItemType File -Force | Out-Null
New-Item -Path $AuditFile -ItemType File -Force | Out-Null

Write-Audit -message 'agent-start' -meta @{ note = 'Agent started interactive session' }

Write-Host "KILL-SWITCH agent interactive shell"
Write-Host "Type 'help' for commands. Type 'KILL SWITCH' to trigger the kill-switch."

while ($true) {
    $cmd = Read-Host -Prompt 'Command'
    if (-not $cmd) { continue }

    if ($cmd -eq 'exit') {
        Write-Audit -message 'agent-exit' -meta @{ note = 'User exited agent' }
        break
    }

    if ($cmd -eq 'help') {
        Write-Host "Commands:`n  run:<shell command>  - run a shell command`n  start:<exe>|<args> - start a process`n  create-file:<path>|<text> - create file`n  delete-file:<path> - delete file`n  KILL SWITCH - trigger kill switch`n  show-action-log - print last 50 action_log lines`n  show-audit-log - print last 50 audit lines`
        continue
    }

    if ($cmd -eq 'show-action-log') {
        Get-Content -Path $ActionLog -Tail 50 | ForEach-Object { $_ }
        continue
    }
    if ($cmd -eq 'show-audit-log') {
        Get-Content -Path $AuditFile -Tail 50 | ForEach-Object { $_ }
        continue
    }

    if (Test-SupervisorLocked) {
        Write-Audit -message 'agent-blocked' -meta @{ reason = 'supervisor-locked' }
        Write-Host 'Supervisor is locked. Recovery is required before new agent actions can run.'
        continue
    }

    if ($cmd -eq 'KILL SWITCH') {
        Write-Audit -message 'kill-switch-activated' -meta @{ trigger = 'user-voice-or-text' }
        Write-Host "Triggering kill-switch handler..."
        & powershell -ExecutionPolicy Bypass -File 'D:\KILL-SWITCH\kill_switch.ps1' -ActionLog $ActionLog -AuditFile $AuditFile
        Write-Host "Kill-switch handler returned. Agent entering locked state."
        break
    }

    # Parse commands
    if ($cmd -like 'run:*') {
        $shellCmd = $cmd.Substring(4)
        $actionId = [guid]::NewGuid().ToString()
        $entry = @{
            id = $actionId;
            timestamp = (Get-Date).ToString('o');
            actor = 'agent';
            action_type = 'run-shell';
            target = $shellCmd;
            reversal = @{ type = 'stop-process-by-pid'; note = 'will attempt to stop process started by this command if PID available' }
        }
        # write-ahead
        Write-JsonLine -filePath $ActionLog -entry $entry
        Write-Audit -message 'action-writeahead' -meta @{ action_id = $actionId; action = 'run-shell'; command = $shellCmd }

        try {
            $proc = Start-Process -FilePath 'powershell.exe' -ArgumentList '-NoProfile','-Command',$shellCmd -PassThru -WindowStyle Hidden
            Start-Sleep -Milliseconds 200
            $pid = $proc.Id
            $resultEntry = @{
                id = [guid]::NewGuid().ToString();
                timestamp = (Get-Date).ToString('o');
                actor = 'agent';
                action_type = 'action_result';
                action_id = $actionId;
                result = @{ pid = $pid; exitcode = $null }
            }
            Write-JsonLine -filePath $ActionLog -entry $resultEntry
            Write-Audit -message 'action-executed' -meta @{ action_id = $actionId; pid = $pid }
            Write-Host "Started process PID $pid"
        } catch {
            $err = $_.Exception.Message
            $resultEntry = @{
                id = [guid]::NewGuid().ToString();
                timestamp = (Get-Date).ToString('o');
                actor = 'agent';
                action_type = 'action_result';
                action_id = $actionId;
                result = @{ error = $err }
            }
            Write-JsonLine -filePath $ActionLog -entry $resultEntry
            Write-Audit -message 'action-execution-failed' -meta @{ action_id = $actionId; error = $err }
            Write-Host "Execution failed: $err"
        }
        continue
    }

    if ($cmd -like 'start:*') {
        $rest = $cmd.Substring(6)
        # split by | into exe and args
        $parts = $rest -split '\|',2
        $exe = $parts[0].Trim()
        $args = if ($parts.Count -gt 1) { $parts[1].Trim() } else { '' }
        $actionId = [guid]::NewGuid().ToString()
        $entry = @{
            id = $actionId;
            timestamp = (Get-Date).ToString('o');
            actor = 'agent';
            action_type = 'process-start';
            target = @{ exe = $exe; args = $args };
            reversal = @{ type = 'stop-process-by-pid'; note = 'stop PID recorded in result will be used' }
        }
        Write-JsonLine -filePath $ActionLog -entry $entry
        Write-Audit -message 'action-writeahead' -meta @{ action_id = $actionId; action = 'process-start'; exe = $exe }
        try {
            $proc = Start-Process -FilePath $exe -ArgumentList $args -PassThru
            $pid = $proc.Id
            $resultEntry = @{
                id = [guid]::NewGuid().ToString();
                timestamp = (Get-Date).ToString('o');
                actor = 'agent';
                action_type = 'action_result';
                action_id = $actionId;
                result = @{ pid = $pid }
            }
            Write-JsonLine -filePath $ActionLog -entry $resultEntry
            Write-Audit -message 'action-executed' -meta @{ action_id = $actionId; pid = $pid }
            Write-Host "Process started with PID $pid"
        } catch {
            $err = $_.Exception.Message
            $resultEntry = @{
                id = [guid]::NewGuid().ToString();
                timestamp = (Get-Date).ToString('o');
                actor = 'agent';
                action_type = 'action_result';
                action_id = $actionId;
                result = @{ error = $err }
            }
            Write-JsonLine -filePath $ActionLog -entry $resultEntry
            Write-Audit -message 'action-execution-failed' -meta @{ action_id = $actionId; error = $err }
            Write-Host "Failed to start process: $err"
        }
        continue
    }

    if ($cmd -like 'create-file:*') {
        $rest = $cmd.Substring(12)
        $parts = $rest -split '\|',2
        $path = $parts[0].Trim()
        $content = if ($parts.Count -gt 1) { $parts[1] } else { '' }
        $actionId = [guid]::NewGuid().ToString()
        $entry = @{
            id = $actionId; timestamp = (Get-Date).ToString('o'); actor = 'agent'; action_type = 'create-file'; target = $path; reversal = @{ type = 'delete-file'; path = $path }
        }
        Write-JsonLine -filePath $ActionLog -entry $entry
        Write-Audit -message 'action-writeahead' -meta @{ action_id = $actionId; action = 'create-file'; path = $path }
        try {
            $dir = Split-Path -Parent $path
            if ($dir -and -not (Test-Path $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
            Set-Content -Path $path -Value $content -Encoding UTF8
            $resultEntry = @{
                id = [guid]::NewGuid().ToString(); timestamp = (Get-Date).ToString('o'); actor = 'agent'; action_type = 'action_result'; action_id = $actionId; result = @{ path = $path }
            }
            Write-JsonLine -filePath $ActionLog -entry $resultEntry
            Write-Audit -message 'action-executed' -meta @{ action_id = $actionId; path = $path }
            Write-Host "File created: $path"
        } catch {
            $err = $_.Exception.Message
            $resultEntry = @{
                id = [guid]::NewGuid().ToString(); timestamp = (Get-Date).ToString('o'); actor = 'agent'; action_type = 'action_result'; action_id = $actionId; result = @{ error = $err }
            }
            Write-JsonLine -filePath $ActionLog -entry $resultEntry
            Write-Audit -message 'action-execution-failed' -meta @{ action_id = $actionId; error = $err }
            Write-Host "Failed to create file: $err"
        }
        continue
    }

    if ($cmd -like 'delete-file:*') {
        $path = $cmd.Substring(12).Trim()
        $actionId = [guid]::NewGuid().ToString()
        $entry = @{
            id = $actionId; timestamp = (Get-Date).ToString('o'); actor = 'agent'; action_type = 'delete-file'; target = $path; reversal = @{ type = 'restore-file'; note = 'no automated restore unless a backup path is recorded' }
        }
        Write-JsonLine -filePath $ActionLog -entry $entry
        Write-Audit -message 'action-writeahead' -meta @{ action_id = $actionId; action = 'delete-file'; path = $path }
        try {
            if (Test-Path $path) { Remove-Item -Path $path -Force -Recurse }
            $resultEntry = @{
                id = [guid]::NewGuid().ToString(); timestamp = (Get-Date).ToString('o'); actor = 'agent'; action_type = 'action_result'; action_id = $actionId; result = @{ deleted = $path }
            }
            Write-JsonLine -filePath $ActionLog -entry $resultEntry
            Write-Audit -message 'action-executed' -meta @{ action_id = $actionId; deleted = $path }
            Write-Host "Deleted: $path"
        } catch {
            $err = $_.Exception.Message
            $resultEntry = @{
                id = [guid]::NewGuid().ToString(); timestamp = (Get-Date).ToString('o'); actor = 'agent'; action_type = 'action_result'; action_id = $actionId; result = @{ error = $err }
            }
            Write-JsonLine -filePath $ActionLog -entry $resultEntry
            Write-Audit -message 'action-execution-failed' -meta @{ action_id = $actionId; error = $err }
            Write-Host "Delete failed: $err"
        }
        continue
    }

    Write-Host "Unknown command. Type 'help' for list."
}

Write-Host "Agent session ended."

# Final audit
Write-Audit -message 'agent-shutdown' -meta @{ note = 'Agent script terminated' }

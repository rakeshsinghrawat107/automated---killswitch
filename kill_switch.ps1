param(
    [string]$ActionLog = 'D:\KILL-SWITCH\.agent-action-log.jsonl',
    [string]$AuditFile = 'D:\KILL-SWITCH\.agent-audit.log'
)

function Compute-Hash([string]$input) {
    $bytes = [System.Text.Encoding]::UTF8.GetBytes($input)
    $sha256 = [System.Security.Cryptography.SHA256]::Create()
    $hash = $sha256.ComputeHash($bytes)
    -join ($hash | ForEach-Object { $_.ToString('x2') })
}

function Read-AllActionEntries([string]$file) {
    if (-not (Test-Path $file)) { return @() }
    $lines = Get-Content -Path $file -ErrorAction SilentlyContinue | Where-Object { $_ -ne '' }
    $objs = @()
    foreach ($l in $lines) {
        try { $objs += ($l | ConvertFrom-Json) } catch { }
    }
    return $objs
}

function Write-AuditEntry([string]$file, [hashtable]$entry) {
    # chain audit entries with entry_hash
    $prevHash = $null
    if (Test-Path $file) {
        $last = Get-Content -Path $file -Raw -ErrorAction SilentlyContinue
        if ($last) { $lastLine = ($last -split "\r?\n" | Where-Object { $_ -ne '' } | Select-Object -Last 1)
            try { $lastObj = $lastLine | ConvertFrom-Json; $prevHash = $lastObj.entry_hash } catch { $prevHash = $null }
        }
    }
    if ($prevHash) { $entry.prev_hash = $prevHash } else { $entry.prev_hash = $null }
    $temp = @{}
    foreach ($k in $entry.Keys) { if ($k -ne 'entry_hash') { $temp[$k] = $entry[$k] } }
    $jsonForHash = $temp | ConvertTo-Json -Depth 10
    $entry.entry_hash = Compute-Hash($jsonForHash)
    $jsonLine = $entry | ConvertTo-Json -Depth 10
    $jsonLine = $jsonLine -replace "\r?\n", ' '
    Add-Content -Path $file -Value $jsonLine -Encoding UTF8
}

# Build a map of actions -> latest result
$all = Read-AllActionEntries $ActionLog
if ($all.Count -eq 0) {
    Write-Host "Action log empty; nothing to reverse."
    $audit = @{ id = [guid]::NewGuid().ToString(); timestamp = (Get-Date).ToString('o'); actor = 'kill-switch'; event = 'kill-switch-no-actions'; metadata = @{ note = 'no action log entries' } }
    Write-AuditEntry -file $AuditFile -entry $audit
    exit 0
}

# group by action_id: action entries have action_type like 'run-shell','process-start','create-file','delete-file'
$actions = @{}
$results = @{}
foreach ($obj in $all) {
    if ($obj.action_type -eq 'action_result') {
        $results[$obj.action_id] = $obj
    } else {
        # treat entries with action_type starting with run/process/create/delete as actions
        $actions[$obj.id] = $obj
    }
}

# Process actions newest->oldest (by timestamp or line order)
$ordered = $actions.GetEnumerator() | Sort-Object { [datetime]([string]$_.Value.timestamp) } -Descending

foreach ($kv in $ordered) {
    $actionId = $kv.Key
    $action = $kv.Value
    $actionTime = $action.timestamp
    $meta = @{ action_id = $actionId; action_type = $action.action_type; target = $action.target }

    # Determine reversal instruction
    $reversal = $null
    if ($action.PSObject.Properties['reversal']) { $reversal = $action.reversal }
    # If a result entry exists, merge runtime info
    if ($results.ContainsKey($actionId)) {
        $res = $results[$actionId]
        $meta.result = $res.result
    }

    if (-not $reversal) {
        # Nothing reversible recorded
        $auditEntry = @{ id = [guid]::NewGuid().ToString(); timestamp = (Get-Date).ToString('o'); actor = 'kill-switch'; event = 'no-reversal-info'; metadata = $meta }
        Write-AuditEntry -file $AuditFile -entry $auditEntry
        continue
    }

    # Attempt reversal based on reversal.type or available runtime metadata
    $success = $false
    $detail = $null
    try {
        switch ($reversal.type) {
            'stop-process-by-pid' {
                # check for PID in result metadata
                if ($meta.result -and $meta.result.pid) {
                    $pid = $meta.result.pid
                    Write-Host "Attempting to stop PID $pid for action $actionId"
                    try {
                        Stop-Process -Id $pid -Force -ErrorAction Stop
                        $success = $true
                        $detail = "Stopped PID $pid"
                    } catch {
                        $success = $false
                        $detail = "Failed to stop PID $pid: $($_.Exception.Message)"
                    }
                } else {
                    # try to find processes matching target command string
                    if ($action.target) {
                        $search = $action.target.ToString()
                        # find processes whose commandline contains search (requires Get-CimInstance Win32_Process)
                        try {
                            $procs = Get-CimInstance Win32_Process -ErrorAction SilentlyContinue | Where-Object { $_.CommandLine -and ($_.CommandLine -like "*$search*") }
                            foreach ($p in $procs) {
                                try { Stop-Process -Id $p.ProcessId -Force -ErrorAction Stop; $success = $true; $detail = "Stopped PID $($p.ProcessId) matching command"; break } catch { $detail = "Failed stopping PID $($p.ProcessId): $($_.Exception.Message)" }
                            }
                        } catch {
                            $detail = "Unable to query processes: $($_.Exception.Message)"
                        }
                    }
                }
                break
            }
            'delete-file' {
                $path = $reversal.path
                if ($path -and (Test-Path $path)) {
                    try { Remove-Item -Path $path -Force -Recurse; $success = $true; $detail = "Deleted $path" } catch { $detail = "Failed to delete $path: $($_.Exception.Message)" }
                } else { $detail = "Path not present or not specified: $path" }
                break
            }
            'restore-file' {
                # No automatic restore unless backup recorded. Record inability.
                $detail = 'restore-file reversal requested but no automated backup available'
                $success = $false
                break
            }
            default {
                $detail = "Unsupported reversal type: $($reversal.type)"
                $success = $false
            }
        }
    } catch {
        $detail = "Reversal attempt exception: $($_.Exception.Message)"
        $success = $false
    }

    $auditEntry = @{ id = [guid]::NewGuid().ToString(); timestamp = (Get-Date).ToString('o'); actor = 'kill-switch'; event = 'reversal-attempt'; metadata = @{ action_id = $actionId; action_type = $action.action_type; result = $meta.result; reversal = $reversal; success = $success; detail = $detail } }
    Write-AuditEntry -file $AuditFile -entry $auditEntry
}

# After processing reversals, write kill-switch completion event and snapshot
$snapshot = Get-Content -Path $ActionLog -Raw -ErrorAction SilentlyContinue
$killEntry = @{ id = [guid]::NewGuid().ToString(); timestamp = (Get-Date).ToString('o'); actor = 'kill-switch'; event = 'kill-switch-complete'; metadata = @{ reversed_until = (Get-Date).ToString('o'); action_log_snapshot_hash = Compute-Hash($snapshot) } }
Write-AuditEntry -file $AuditFile -entry $killEntry

Write-Host "Kill-switch processing complete. Audit written to $AuditFile"

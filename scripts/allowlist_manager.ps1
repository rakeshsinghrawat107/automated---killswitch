param(
    [ValidateSet('list','add','remove','validate')]
    [string]$Action = 'list',
    [string]$Id,
    [string]$Path,
    [string]$Description = '',
    [string]$Publisher = 'local',
    [switch]$Remove
)

$repoRoot = Split-Path -Parent $PSScriptRoot
$configDir = Join-Path $repoRoot 'config'
$allowlistPath = Join-Path $configDir 'allowlist.json'

if (-not (Test-Path $allowlistPath)) {
    throw "Allowlist file not found: $allowlistPath"
}

$allowlist = Get-Content -Raw -Path $allowlistPath | ConvertFrom-Json

switch ($Action) {
    'list' {
        $allowlist.entries | ConvertTo-Json -Depth 5
        break
    }
    'add' {
        if (-not $Id -or -not $Path) {
            throw 'add requires -Id and -Path.'
        }
        $existing = $allowlist.entries | Where-Object { $_.id -eq $Id }
        if ($existing) {
            throw "Entry '$Id' already exists."
        }
        $allowlist.entries += [pscustomobject]@{ id = $Id; description = $Description; path = $Path; sha256 = ''; publisher = $Publisher; allowed_args = @(); allow_wildcards = $false }
        $allowlist | ConvertTo-Json -Depth 5 | Set-Content -Path $allowlistPath -Encoding UTF8
        Write-Host "Added allowlist entry $Id"
        break
    }
    'remove' {
        if (-not $Id) {
            throw 'remove requires -Id.'
        }
        $allowlist.entries = @($allowlist.entries | Where-Object { $_.id -ne $Id })
        $allowlist | ConvertTo-Json -Depth 5 | Set-Content -Path $allowlistPath -Encoding UTF8
        Write-Host "Removed allowlist entry $Id"
        break
    }
    'validate' {
        $validation = foreach ($entry in $allowlist.entries) {
            if ($entry.path -match '[\*\?]') { "INVALID:$($entry.id)" } else { "VALID:$($entry.id)" }
        }
        $validation | ConvertTo-Json -Depth 5
        break
    }
}

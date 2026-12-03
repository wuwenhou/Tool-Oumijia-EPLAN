# WiX custom-action entry point for EPLAN Electric P8 2022.0.3.
# Invoked as an IMMEDIATE custom action: it runs in the installing user's
# context, never as SYSTEM, and never edits EPLAN settings offline. All
# registration is performed by scripts running INSIDE EPLAN (see Install-2022.ps1).
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [ValidateSet('Install', 'Repair', 'Uninstall', 'Rollback')]
    [string]$Action
)

$ErrorActionPreference = 'Stop'
trap {
    $dir = Join-Path $env:LOCALAPPDATA 'Tool Oumijia\logs'
    New-Item -ItemType Directory -Path $dir -Force | Out-Null
    Add-Content -LiteralPath (Join-Path $dir 'msi-2022.log') -Value ((Get-Date -Format o) + ' ERROR: ' + $_)
    throw
}
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$installer = Join-Path $root 'install-all'
$helper = Join-Path $installer 'Install-2022.ps1'
$discovery = Join-Path $installer 'EplanTargets.ps1'

foreach ($required in @($helper, $discovery)) {
    if (-not (Test-Path -LiteralPath $required -PathType Leaf)) {
        throw "MSI payload is incomplete; missing $required"
    }
}
. $discovery

# Never pick the first W3u. The only supported target is Electric P8 2022.0.3.
$targets = @(Get-OumijiaEplanInstallations | Where-Object {
        $_.Variant -eq 'Electric P8' -and $_.Version -eq '2022.0.3'
    })
if ($targets.Count -ne 1) {
    throw "MSI requires exactly one Electric P8 2022.0.3 target; found $($targets.Count). Other EPLAN targets are untouched."
}
$target = $targets[0]

if (@(Get-Process -ErrorAction SilentlyContinue |
        Where-Object { $_.ProcessName -match '^(EPLAN|W3u)$' }).Count -gt 0) {
    throw 'EPLAN/W3u is running. Save work and close all EPLAN instances before continuing.'
}

# Repair/reinstall: the MSI uses the same Install action for a fresh install;
# if a finalized target registration already exists, switch to the idempotent
# Repair phase instead of trying to stage over it.
$stateFile = Join-Path $env:APPDATA 'Tool Oumijia\2022-install-state.json'
if ($Action -eq 'Install' -and (Test-Path -LiteralPath $stateFile -PathType Leaf)) {
    $existing = Get-Content -LiteralPath $stateFile -Raw | ConvertFrom-Json
    if ($existing.Phase -eq 'Finalized' -and $existing.TargetW3u -eq $target.W3u) {
        $Action = 'Repair'
    }
}

function Invoke-Phase {
    param([ValidateSet('Stage', 'Finalize', 'Repair', 'Uninstall', 'Rollback')][string]$Phase)
    # Install-2022.ps1 signals failure with `throw`; calling a .ps1 with &
    # does not set $LASTEXITCODE, so never gate on it here.
    & $helper -TargetW3u $target.W3u -Phase $Phase
}

# Compensating rollback is inside Install-2022.ps1 (Stage/Rollback restore the
# backed-up STATION settings). The WiX script also schedules a rollback custom
# action for failures that happen after registration has completed.
# Uninstall is idempotent: if this target was already unregistered, succeed.
if ($Action -eq 'Uninstall' -and -not (Test-Path -LiteralPath $stateFile -PathType Leaf)) {
    $logDir = Join-Path $env:LOCALAPPDATA 'Tool Oumijia\logs'
    New-Item -ItemType Directory -Path $logDir -Force | Out-Null
    Add-Content -LiteralPath (Join-Path $logDir 'msi-ca-Uninstall.log') -Value ((Get-Date -Format o) + ' OK: no 2022 target registration to remove')
    Write-Host 'MSI-2022 Uninstall: no registration present; nothing to do.'
    return
}

switch ($Action) {
    'Install' {
        Invoke-Phase -Phase Stage
        Invoke-Phase -Phase Finalize
    }
    'Repair' {
        Invoke-Phase -Phase Repair
    }
    'Uninstall' {
        Invoke-Phase -Phase Uninstall
    }
    'Rollback' {
        Invoke-Phase -Phase Rollback
    }
}

$logDir = Join-Path $env:LOCALAPPDATA 'Tool Oumijia\logs'
New-Item -ItemType Directory -Path $logDir -Force | Out-Null
Add-Content -LiteralPath (Join-Path $logDir 'msi-2022.log') -Value ((Get-Date -Format o) + " OK: MSI-2022 $Action completed for $($target.W3u)")
Write-Host "MSI-2022 $Action completed for $($target.W3u)"

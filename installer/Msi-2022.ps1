# WiX custom-action entry point for EPLAN Electric P8 2022.0.3.
# Invoked as an IMMEDIATE custom action: it runs in the installing user's
# context, never as SYSTEM, and never edits EPLAN settings offline. All
# registration is performed by scripts running INSIDE EPLAN (see Install-2022.ps1).
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [ValidateSet('Install', 'Repair', 'Uninstall', 'Rollback', 'Commit')]
    [string]$Action,
    [Parameter(Mandatory = $true)][string]$TransactionId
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

# Install and Repair both synchronize and verify the exact current payload.
$stateFile = Join-Path $env:APPDATA 'Tool Oumijia\2022-install-state.json'
switch ($Action) {
    'Install' { & $helper -TargetW3u $target.W3u -Phase MsiSync -TransactionId $TransactionId }
    'Repair' { & $helper -TargetW3u $target.W3u -Phase MsiSync -TransactionId $TransactionId }
    'Rollback' { & $helper -TargetW3u $target.W3u -Phase MsiRollback -TransactionId $TransactionId }
    'Commit' { & $helper -TargetW3u $target.W3u -Phase MsiCommit -TransactionId $TransactionId }
    'Uninstall' {
        if (Test-Path -LiteralPath (Join-Path $env:APPDATA 'Tool Oumijia\2022-msi-transaction.json')) {
            throw 'Unresolved MSI transaction. Inspect before uninstall.'
        }
        if (Test-Path -LiteralPath $stateFile -PathType Leaf) {
            & $helper -TargetW3u $target.W3u -Phase Uninstall
        }
    }
}

$logDir = Join-Path $env:LOCALAPPDATA 'Tool Oumijia\logs'
New-Item -ItemType Directory -Path $logDir -Force | Out-Null
Add-Content -LiteralPath (Join-Path $logDir 'msi-2022.log') -Value ((Get-Date -Format o) + " OK: MSI-2022 $Action completed for $($target.W3u)")
Write-Host "MSI-2022 $Action completed for $($target.W3u)"

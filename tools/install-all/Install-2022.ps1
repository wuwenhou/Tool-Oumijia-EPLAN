# Electric P8 2022.0.3 only. Stage -> GUI UAT -> Finalize, or Rollback.
# Never copy into the shared AddIn/Portal folders used by other EPLAN versions.
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][string]$TargetW3u,
    [ValidateSet('Stage','Finalize','Repair','Uninstall','Rollback','MsiSync','MsiRollback','MsiCommit')][string]$Phase = 'Stage',
    [string]$TransactionId
)

$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
. (Join-Path $here 'EplanTargets.ps1')
$target = Select-OumijiaEplanInstallation -Installations @(Get-OumijiaEplanInstallations) -TargetW3u $TargetW3u
if ($target.Variant -ne 'Electric P8' -or $target.Version -ne '2022.0.3') {
    throw 'Refusing: 2022 payload is only for Electric P8 2022.0.3.'
}
$platform = Join-Path (Split-Path (Split-Path (Split-Path $target.W3u -Parent) -Parent) -Parent) 'Platform\2022.0.3\Bin\EPLAN.exe'
if (-not (Test-Path -LiteralPath $platform -PathType Leaf)) {
    # W3u is in <root>\Electric P8\2022.0.3\Bin, EPLAN.exe is in <root>\Platform\2022.0.3\Bin.
    $platform = Join-Path (Split-Path (Split-Path (Split-Path (Split-Path $target.W3u -Parent) -Parent) -Parent) -Parent) 'Platform\2022.0.3\Bin\EPLAN.exe'
}
if (-not (Test-Path -LiteralPath $platform -PathType Leaf)) { throw 'Missing Platform/2022.0.3 EPLAN.exe.' }
$payload = Join-Path $here 'payload\2022'
$manifestPath = Join-Path $payload 'manifest.sha256.csv'
$registerScript = Join-Path $payload 'OumijiaRegister2022.cs'
$appData = Join-Path $env:APPDATA 'Tool Oumijia'
$addinRoot = Join-Path $appData 'AddIn'
$stageDir = Join-Path $addinRoot '2022.staging'
$finalDir = Join-Path $addinRoot '2022'
$dllName = 'Oumijia.EplAddin.EDZ.dll'
$stateFile = Join-Path $appData '2022-install-state.json'
$journalPath = Join-Path $appData '2022-msi-transaction.json'
$registrationLog = Join-Path $appData 'logs\register-2022.log'
$addinLog = Join-Path $appData 'logs\addin.log'
$cfg = Join-Path (Join-Path (Join-Path (Join-Path $env:PUBLIC 'EPLAN\Settings\Electric P8') '2022.0.3') 'x64') 'Cfg'
$stationName = 'STATION.Basic.' + $env:COMPUTERNAME + '.xdb'

function Assert-Closed {
    if (@(Get-Process -ErrorAction SilentlyContinue | Where-Object { $_.ProcessName -match '^(EPLAN|W3u)$' }).Count -gt 0) {
        throw 'EPLAN/W3u is running. Save work and close all EPLAN instances before continuing.'
    }
}

function Assert-Payload {
    if (-not (Test-Path -LiteralPath $manifestPath -PathType Leaf) -or
        -not (Test-Path -LiteralPath $registerScript -PathType Leaf)) { throw '2022 payload/registration script missing.' }
    $entries = @(Import-Csv -LiteralPath $manifestPath)
    $actual = @(Get-ChildItem -LiteralPath $payload -Filter '*.dll' -File)
    if ($entries.Count -lt 4 -or $actual.Count -ne $entries.Count) { throw '2022 manifest/DLL count mismatch.' }
    foreach ($required in @($dllName,'Oumijia.EplanUi.dll','Oumijia.EdzReader.dll','SharpCompress.dll')) {
        if (@($entries | Where-Object { $_.Name -eq $required }).Count -ne 1) { throw "Missing required DLL: $required" }
    }
    foreach ($entry in $entries) {
        if ($entry.Name -notmatch '^[a-zA-Z0-9_.-]+\.dll$' -or
            $entry.Name -match '^(Oumijia\.PortalHost|Microsoft\.Web\.WebView2|WebView2Loader)' -or
            @($entries | Where-Object { $_.Name -eq $entry.Name }).Count -ne 1) { throw 'Invalid or duplicate DLL in manifest.' }
        $file = Join-Path $payload $entry.Name
        if (-not (Test-Path -LiteralPath $file -PathType Leaf) -or
            (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ne $entry.SHA256) { throw "Payload hash mismatch: $file" }
    }
    return $entries
}

function Backup-Verified {
    if (-not (Test-Path -LiteralPath $cfg -PathType Container) -or
        -not (Test-Path -LiteralPath (Join-Path $cfg $stationName) -PathType Container)) {
        throw "Missing 2022 settings: $cfg\$stationName"
    }
    $base = Join-Path $env:LOCALAPPDATA 'Tool Oumijia\backups'
    $backup = Join-Path $base ('pre-2022-' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + [Guid]::NewGuid().ToString('N').Substring(0,8))
    New-Item -ItemType Directory -Path $backup -Force | Out-Null
    $rows = New-Object System.Collections.Generic.List[object]
    foreach ($source in @(
        [pscustomobject]@{Path=$cfg; Target=(Join-Path $backup 'Cfg')},
        [pscustomobject]@{Path=$appData; Target=(Join-Path $backup 'appdata-ToolOumijia')}
    )) {
        if (-not (Test-Path -LiteralPath $source.Path -PathType Container)) { continue }
        Copy-Item -LiteralPath $source.Path -Destination $source.Target -Recurse -Force
        foreach ($item in (Get-ChildItem -LiteralPath $source.Path -File -Recurse -Force)) {
            $rel = $item.FullName.Substring($source.Path.Length).TrimStart('\')
            $copy = Join-Path $source.Target $rel
            if (-not (Test-Path -LiteralPath $copy -PathType Leaf)) { throw "Backup missing: $copy" }
            $hash = (Get-FileHash -LiteralPath $item.FullName -Algorithm SHA256).Hash
            if ($hash -ne (Get-FileHash -LiteralPath $copy -Algorithm SHA256).Hash) { throw "Backup mismatch: $copy" }
            $rows.Add([pscustomobject]@{Original=$item.FullName;Backup=$copy;SHA256=$hash})
        }
    }
    $rows | Export-Csv -LiteralPath (Join-Path $backup 'SHA256.csv') -NoTypeInformation -Encoding UTF8
    Write-Host "Backup verified: $backup ($($rows.Count) files)"
    return $backup
}

function Restore-Station {
    param([string]$Backup)
    Assert-Closed
    $snapshot = Join-Path (Join-Path $Backup 'Cfg') $stationName
    $dest = Join-Path $cfg $stationName
    if (-not (Test-Path -LiteralPath $snapshot -PathType Container) -or
        -not (Test-Path -LiteralPath (Join-Path $Backup 'SHA256.csv') -PathType Leaf)) { throw 'Backup station snapshot missing.' }
    $expected = @(Import-Csv -LiteralPath (Join-Path $Backup 'SHA256.csv') | Where-Object { $_.Backup.StartsWith($snapshot + '\', [StringComparison]::OrdinalIgnoreCase) })
    if ($expected.Count -eq 0) { throw 'No station hashes in backup.' }
    foreach ($row in $expected) {
        if ((Get-FileHash -LiteralPath $row.Backup -Algorithm SHA256).Hash -ne $row.SHA256) { throw "Corrupt backup: $($row.Backup)" }
    }
    # Replace only this target's STATION database. USER settings/credentials are never restored.
    foreach ($row in $expected) {
        $rel = $row.Backup.Substring($snapshot.Length).TrimStart('\')
        $destination = Join-Path $dest $rel
        New-Item -ItemType Directory -Path (Split-Path -Parent $destination) -Force | Out-Null
        Copy-Item -LiteralPath $row.Backup -Destination $destination -Force
        if ((Get-FileHash -LiteralPath $destination -Algorithm SHA256).Hash -ne $row.SHA256) { throw "Station restore mismatch: $destination" }
    }
    Write-Host "Station settings restored from: $Backup"
}

function Invoke-Headless {
    param([string[]]$Arguments, [string]$Log, [string[]]$Required, [switch]$AllowNonZeroExitWithMarkers)
    Assert-Closed
    $before = if (Test-Path -LiteralPath $Log) { (Get-Item -LiteralPath $Log).Length } else { 0 }
    $p = Start-Process -FilePath $target.W3u -WorkingDirectory (Split-Path -Parent $target.W3u) -ArgumentList $Arguments -PassThru
    if (-not $p.WaitForExit(180000)) { throw 'EPLAN headless timed out; leave it running for inspection.' }
    $limit = (Get-Date).AddSeconds(30)
    while ((Get-Date) -lt $limit) {
        if (@(Get-Process -ErrorAction SilentlyContinue | Where-Object { $_.ProcessName -match '^(EPLAN|W3u)$' }).Count -eq 0) { break }
        Start-Sleep -Seconds 2
    }
    Assert-Closed
    if (-not (Test-Path -LiteralPath $Log) -or (Get-Item -LiteralPath $Log).Length -le $before) {
        throw "No fresh log after EPLAN command (exit $($p.ExitCode)): $Log"
    }
    $fs = [IO.File]::Open($Log,[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::ReadWrite)
    try {
        [void]$fs.Seek($before,[IO.SeekOrigin]::Begin)
        $reader = New-Object IO.StreamReader($fs,[Text.Encoding]::UTF8)
        $fresh = $reader.ReadToEnd()
    } finally { $fs.Dispose() }
    if ($fresh -match '(?m)^.*ERROR: ' -or $fresh -match 'OnInitGui.*(error|failed)') {
        throw "EPLAN command failed: $fresh"
    }
    $missing = @($Required | Where-Object { -not $fresh.Contains($_) })
    if ($missing.Count -gt 0) {
        throw "Missing fresh marker(s) '$($missing -join "', '")': $fresh"
    }
    if ($p.ExitCode -ne 0) {
        if (-not $AllowNonZeroExitWithMarkers) {
            throw "EPLAN command failed (exit $($p.ExitCode)): $fresh"
        }
        # Headless EPLAN often exits non-zero after a successful script/registration.
        # The fresh marker plus the following Verify run are the authoritative checks.
        Write-Warning "EPLAN exit code $($p.ExitCode), but all fresh markers are present; continuing."
    }
    Write-Host "Verified fresh markers: $($Required -join ', ')"
}

function Invoke-Registration {
    param([string]$Dll, [string]$Operation)
    Invoke-Headless -Arguments @('/Auto','/Quiet','/NoSplash','/NoLicenseDialog','/NoUserRightsDialog','/NoLoadWorkspace',
        'ExecuteScript',('/ScriptFile:"' + $registerScript + '"'),('/AssemblyPath:"' + $Dll + '"'),('/Operation:' + $Operation)) `
        -Log $registrationLog -Required @( ('OK: ' + $(if($Operation -eq 'Register'){'registered'}elseif($Operation -eq 'Verify'){'verified'}else{'unregistered'}) + ' ' + $Dll) ) `
        -AllowNonZeroExitWithMarkers
}

function Invoke-SelfTest {
    param([string]$ExpectedDll)
    $markers = @('SELFTEST OK','SELFTEST ACTION XMVCCloudSolutionAction => found',
        'SELFTEST ACTION GfDialogManagerShow => found','SELFTEST ACTION MfToggleMainMenuAction => found')
    if ($ExpectedDll) {
        $version = [Reflection.AssemblyName]::GetAssemblyName($ExpectedDll).Version.ToString()
        $markers += "OnInit (version $version)"
    }
    Invoke-Headless -Arguments @('/Auto','/Quiet','/NoSplash','/NoLicenseDialog','/NoUserRightsDialog','/NoLoadWorkspace','OumijiaSelfTest') `
        -Log $addinLog -Required $markers
}


# MSI synchronization: a new package must not silently "repair" an old runtime.
# Journal persists until the MSI commit action. Backup is never deleted automatically.
function Write-JsonAtomic {
    param([string]$Path, $Value)
    $temp = $Path + '.' + [Guid]::NewGuid().ToString('N') + '.tmp'
    try {
        $Value | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $temp -Encoding UTF8
        if (Test-Path -LiteralPath $Path -PathType Leaf) {
            $previousJson = $temp + '.previous'
            [IO.File]::Replace($temp, $Path, $previousJson)
            if (Test-Path -LiteralPath $previousJson -PathType Leaf) { Remove-Item -LiteralPath $previousJson -Force -ErrorAction SilentlyContinue }
        } else {
            [IO.File]::Move($temp, $Path)
        }
    } finally {
        if (Test-Path -LiteralPath $temp -PathType Leaf) { Remove-Item -LiteralPath $temp -Force }
    }
}
function Test-RuntimePayload {
    param([string]$Directory, $Entries)
    if (-not (Test-Path -LiteralPath $Directory -PathType Container)) { return $false }
    $files = @(Get-ChildItem -LiteralPath $Directory -Filter '*.dll' -File)
    if ($files.Count -ne $Entries.Count) { return $false }
    foreach ($entry in $Entries) {
        $path = Join-Path $Directory $entry.Name
        if (-not (Test-Path -LiteralPath $path -PathType Leaf) -or
            (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $entry.SHA256) { return $false }
    }
    return $true
}
function Copy-VerifiedPayload {
    param([string]$Directory, $Entries)
    if (Test-Path -LiteralPath $Directory) { throw "Destination already exists: $Directory" }
    New-Item -ItemType Directory -Path $Directory -Force | Out-Null
    foreach ($entry in $Entries) {
        Copy-Item -LiteralPath (Join-Path $payload $entry.Name) -Destination (Join-Path $Directory $entry.Name)
    }
    if (-not (Test-RuntimePayload $Directory $Entries)) { throw "Runtime payload verification failed: $Directory" }
}
function Read-MsiJournal {
    if (-not (Test-Path -LiteralPath $journalPath -PathType Leaf)) { return $null }
    $journal = Get-Content -LiteralPath $journalPath -Raw | ConvertFrom-Json
    if ($journal.TransactionId -ne $TransactionId -or $journal.TargetW3u -ne $target.W3u) {
        throw 'Another MSI transaction requires inspection. Do not overwrite its journal.'
    }
    if ($journal.Mode -notin @('Fresh','Upgrade')) { throw 'Unexpected MSI journal mode.' }
    return $journal
}
function Undo-MsiSync {
    $journal = Read-MsiJournal
    if ($null -eq $journal) { return }
    Assert-Closed
    $backup = [string]$journal.Backup
    if (-not (Test-Path -LiteralPath (Join-Path $backup 'SHA256.csv') -PathType Leaf)) { throw 'MSI rollback backup missing.' }
    $oldRuntime = Join-Path $backup 'appdata-ToolOumijia\AddIn\2022'
    $oldState = Join-Path $backup 'appdata-ToolOumijia\2022-install-state.json'
    if ($journal.Mode -eq 'Upgrade') {
        if (-not (Test-Path -LiteralPath $oldState -PathType Leaf) -or
            -not (Test-Path -LiteralPath $oldRuntime -PathType Container)) { throw 'Previous runtime/state backup missing.' }
        $rows = @(Import-Csv -LiteralPath (Join-Path $backup 'SHA256.csv'))
        $runtimeRows = @($rows | Where-Object { $_.Backup.StartsWith($oldRuntime + '\', [StringComparison]::OrdinalIgnoreCase) })
        $stateRows = @($rows | Where-Object { $_.Backup -eq $oldState })
        $oldFiles = @(Get-ChildItem -LiteralPath $oldRuntime -File -Recurse -Force)
        if ($runtimeRows.Count -eq 0 -or $runtimeRows.Count -ne $oldFiles.Count -or $stateRows.Count -ne 1) { throw 'Runtime rollback manifest incomplete.' }
        foreach ($row in @($runtimeRows) + @($stateRows)) {
            if ((Get-FileHash -LiteralPath $row.Backup -Algorithm SHA256).Hash -ne $row.SHA256) { throw 'Runtime rollback backup hash mismatch.' }
        }
        # Prepare the previous files before touching the currently installed folder.
        $restore = Join-Path $addinRoot ('2022.restore-' + [Guid]::NewGuid().ToString('N'))
        Copy-Item -LiteralPath $oldRuntime -Destination $restore -Recurse
        foreach ($row in $runtimeRows) {
            $copy = Join-Path $restore ($row.Backup.Substring($oldRuntime.Length).TrimStart('\'))
            if ((Get-FileHash -LiteralPath $copy -Algorithm SHA256).Hash -ne $row.SHA256) { throw 'Prepared restore hash mismatch.' }
        }
        if (Test-Path -LiteralPath $finalDir) {
            Move-Item -LiteralPath $finalDir -Destination (Join-Path $addinRoot ('2022.failed-' + [Guid]::NewGuid().ToString('N')))
        }
        Move-Item -LiteralPath $restore -Destination $finalDir
        Copy-Item -LiteralPath $oldState -Destination $stateFile -Force
        if ((Get-FileHash -LiteralPath $stateFile -Algorithm SHA256).Hash -ne $stateRows[0].SHA256) { throw 'Restored state hash mismatch.' }
        Restore-Station -Backup $backup
        $previousDll = Join-Path $finalDir $dllName
        Invoke-Registration -Dll $previousDll -Operation Verify
        Invoke-SelfTest -ExpectedDll $previousDll
    } else {
        # Fresh mode was recorded only when no state or 2022 runtime existed.
        Restore-Station -Backup $backup
        if (Test-Path -LiteralPath $finalDir) {
            Move-Item -LiteralPath $finalDir -Destination (Join-Path $addinRoot ('2022.failed-' + [Guid]::NewGuid().ToString('N')))
        }
        if (Test-Path -LiteralPath $stateFile) { Remove-Item -LiteralPath $stateFile -Force }
    }
    if (Test-Path -LiteralPath $stageDir) {
        Move-Item -LiteralPath $stageDir -Destination (Join-Path $addinRoot ('2022.failed-stage-' + [Guid]::NewGuid().ToString('N')))
    }
    Remove-Item -LiteralPath $journalPath -Force
    Write-Host "MSI compensation restored previous state; backup retained: $backup"
}

if ($Phase -in @('MsiSync','MsiRollback','MsiCommit')) {
    if ($TransactionId -notmatch '^[0-9a-fA-F-]{36}
    $entries = @(Assert-Payload)
    if ((Test-Path -LiteralPath $stateFile) -or (Test-Path -LiteralPath $stageDir) -or (Test-Path -LiteralPath $finalDir)) {
        throw '2022 installation state/runtime already exists. Do not overwrite it; inspect or rollback first.'
    }
    $backup = Backup-Verified
    try {
        New-Item -ItemType Directory -Path $stageDir -Force | Out-Null
        foreach ($entry in $entries) {
            $dst = Join-Path $stageDir $entry.Name
            Copy-Item -LiteralPath (Join-Path $payload $entry.Name) -Destination $dst
            if ((Get-FileHash -LiteralPath $dst -Algorithm SHA256).Hash -ne $entry.SHA256) { throw "Stage hash mismatch: $dst" }
        }
        $dll = Join-Path $stageDir $dllName
        Invoke-Registration -Dll $dll -Operation Register
        Invoke-Registration -Dll $dll -Operation Verify
        Invoke-SelfTest
        [pscustomobject]@{ Phase='Staged';TargetW3u=$target.W3u;Backup=$backup;DllSHA256=(Get-FileHash $dll -Algorithm SHA256).Hash } |
            ConvertTo-Json | Set-Content -LiteralPath $stateFile -Encoding UTF8
        Write-Host 'STAGED: Start EPLAN 2022 GUI for ribbon/Cloud UAT. Close EPLAN before -Phase2022 Finalize.'
    } catch {
        $failure = $_
        Write-Warning "Stage failed: $failure"
        Assert-Closed
        Restore-Station -Backup $backup
        if (Test-Path -LiteralPath $stageDir) { Remove-Item -LiteralPath $stageDir -Recurse -Force }
        throw $failure
    }
    return
}

if (-not (Test-Path -LiteralPath $stateFile -PathType Leaf)) { throw 'No staged 2022 installation state.' }
$state = Get-Content -LiteralPath $stateFile -Raw | ConvertFrom-Json
if ($state.TargetW3u -ne $target.W3u -or
    -not (Test-Path -LiteralPath $state.Backup -PathType Container)) { throw 'State/target mismatch; refusing changes.' }

$stagedDll = Join-Path $stageDir $dllName
$finalDll = Join-Path $finalDir $dllName

function Get-RegisteredDll {
    if ($state.Phase -eq 'Finalized' -and (Test-Path -LiteralPath $finalDll -PathType Leaf) -and
        (Get-FileHash -LiteralPath $finalDll -Algorithm SHA256).Hash -eq $state.DllSHA256) { return $finalDll }
    if (Test-Path -LiteralPath $stagedDll -PathType Leaf) {
        if ((Get-FileHash -LiteralPath $stagedDll -Algorithm SHA256).Hash -ne $state.DllSHA256) {
            throw 'Staged DLL changed; refuse automatic changes. Inspect manually.'
        }
        return $stagedDll
    }
    return $null
}

if ($Phase -eq 'Repair') {
    $registered = Get-RegisteredDll
    if ($null -eq $registered) { throw 'No intact 2022 runtime to repair.' }
    Invoke-Registration -Dll $registered -Operation Register
    Invoke-Registration -Dll $registered -Operation Verify
    Invoke-SelfTest
    Write-Host "REPAIRED 2022 registration: $registered"
    return
}

if ($Phase -eq 'Uninstall' -or ($Phase -eq 'Rollback' -and $state.Phase -eq 'Finalized')) {
    $registered = Get-RegisteredDll
    if ($null -eq $registered) { throw 'No intact 2022 runtime to unregister; inspect manually.' }
    Invoke-Registration -Dll $registered -Operation Verify
    # The in-EPLAN Unregister operation deletes only the Oumijia module/action
    # keys it owns. No whole-STATION restore here: unrelated settings survive.
    Invoke-Registration -Dll $registered -Operation Unregister
    if (Test-Path -LiteralPath $finalDir) { Remove-Item -LiteralPath $finalDir -Recurse -Force }
    if (Test-Path -LiteralPath $stageDir) { Remove-Item -LiteralPath $stageDir -Recurse -Force }
    Remove-Item -LiteralPath $stateFile -Force
    Write-Host 'UNREGISTERED 2022 target only; shared runtime and other EPLAN targets untouched.'
    return
}

if ($state.Phase -ne 'Staged') { throw 'State is not Staged; only Repair/Uninstall/Rollback are valid now.' }

if ($Phase -eq 'Rollback') {
    if (-not (Test-Path -LiteralPath $stagedDll -PathType Leaf) -or
        (Get-FileHash -LiteralPath $stagedDll -Algorithm SHA256).Hash -ne $state.DllSHA256) {
        throw 'Staged DLL changed; refuse automatic rollback. Inspect manually.'
    }
    Invoke-Registration -Dll $stagedDll -Operation Verify
    Restore-Station -Backup $state.Backup
    if (Test-Path -LiteralPath $stageDir) { Remove-Item -LiteralPath $stageDir -Recurse -Force }
    if (Test-Path -LiteralPath $finalDir) { throw 'Final runtime exists; do not delete it automatically during staged rollback.' }
    Remove-Item -LiteralPath $stateFile -Force
    Write-Host 'ROLLED BACK 2022 STATION registration. Shared runtime and 2026 were untouched.'
    return
}

if (-not (Test-Path -LiteralPath $stagedDll -PathType Leaf) -or
    (Get-FileHash -LiteralPath $stagedDll -Algorithm SHA256).Hash -ne $state.DllSHA256 -or
    (Test-Path -LiteralPath $finalDir)) { throw 'Staged DLL hash/state mismatch or final folder already exists.' }
try {
    Invoke-Registration -Dll $stagedDll -Operation Verify
} catch {
    Write-Warning "Staged DLL is not currently registered; restoring the staged registration before finalize."
    Invoke-Registration -Dll $stagedDll -Operation Register
    Invoke-Registration -Dll $stagedDll -Operation Verify
}

# Keep 2022.staging valid while final registration runs. Moving it first made
# the STATION registration point at a missing path during the headless launch,
# so EPLAN exited non-zero even though the register script had written the new
# path. Copy first, register/verify/self-test the final copy, then remove staging.
$finalDll = Join-Path $finalDir $dllName
try {
    New-Item -ItemType Directory -Path $finalDir -Force | Out-Null
    foreach ($item in (Get-ChildItem -LiteralPath $stageDir -File -Force)) {
        Copy-Item -LiteralPath $item.FullName -Destination (Join-Path $finalDir $item.Name) -Force
    }
    if (-not (Test-Path -LiteralPath $finalDll -PathType Leaf) -or
        (Get-FileHash -LiteralPath $finalDll -Algorithm SHA256).Hash -ne $state.DllSHA256) {
        throw 'Final copy hash mismatch.'
    }
    Invoke-Registration -Dll $finalDll -Operation Register
    Invoke-Registration -Dll $finalDll -Operation Verify
    Invoke-SelfTest
    $state.Phase = 'Finalized'
    $state | ConvertTo-Json | Set-Content -LiteralPath $stateFile -Encoding UTF8
    if (Test-Path -LiteralPath $stageDir) {
        try { Remove-Item -LiteralPath $stageDir -Recurse -Force -ErrorAction Stop }
        catch { Write-Warning "Finalized, but could not remove staging folder: $stageDir" }
    }
    Write-Host "FINALIZED: $finalDll (backup: $($state.Backup))."
} catch {
    $failure = $_
    Write-Warning "Finalize failed: $failure"
    Assert-Closed
    Restore-Station -Backup $state.Backup
    if (Test-Path -LiteralPath $finalDir) { Remove-Item -LiteralPath $finalDir -Recurse -Force }
    if (Test-Path -LiteralPath $stageDir) {
        try {
            Invoke-Registration -Dll $stagedDll -Operation Register
            Invoke-Registration -Dll $stagedDll -Operation Verify
            Write-Host 'Staging restored and registered; state remains Staged.'
        } catch {
            Write-Warning 'Could not re-register the staged DLL. State remains Staged; re-run Stage from a backup if needed.'
        }
    }
    throw $failure
}
) { throw 'Missing/invalid MSI transaction identifier.' }
    if ($Phase -eq 'MsiCommit') {
        $journal = Read-MsiJournal
        if ($null -ne $journal) { Remove-Item -LiteralPath $journalPath -Force }
        return
    }
    Assert-Closed
    if ($Phase -eq 'MsiRollback') { Undo-MsiSync; return }
    if (Test-Path -LiteralPath $journalPath) { throw 'Unresolved MSI transaction; inspect the backup and journal first.' }
    $entries = @(Assert-Payload)
    $hasState = Test-Path -LiteralPath $stateFile -PathType Leaf
    $previous = $null
    $mode = 'Fresh'
    $finalDll = Join-Path $finalDir $dllName
    if (Test-Path -LiteralPath $stageDir) { throw 'Existing staging directory; inspect before MSI synchronization.' }
    if ($hasState) {
        $previous = Get-Content -LiteralPath $stateFile -Raw | ConvertFrom-Json
        if ($previous.Phase -ne 'Finalized' -or $previous.TargetW3u -ne $target.W3u -or
            -not (Test-Path -LiteralPath $previous.Backup -PathType Container) -or
            -not (Test-Path -LiteralPath $finalDll -PathType Leaf) -or
            (Get-FileHash -LiteralPath $finalDll -Algorithm SHA256).Hash -ne $previous.DllSHA256) {
            throw 'Previous installation state/runtime mismatch; refusing overwrite.'
        }
        if (Test-RuntimePayload $finalDir $entries) {
            # Genuine repair: same full payload; no file replacement or rollback deletion.
            Invoke-Registration -Dll $finalDll -Operation Register
            Invoke-Registration -Dll $finalDll -Operation Verify
            Invoke-SelfTest -ExpectedDll $finalDll
            Write-Host 'MSI repair verified: all runtime DLLs match current payload.'
            return
        }
        Invoke-Registration -Dll $finalDll -Operation Verify
        $mode = 'Upgrade'
    } elseif (Test-Path -LiteralPath $finalDir) {
        throw 'Untracked final runtime exists; refusing overwrite.'
    }
    $backup = Backup-Verified
    Write-JsonAtomic -Path $journalPath -Value ([pscustomobject]@{
        TransactionId=$TransactionId; TargetW3u=$target.W3u; Mode=$mode; Backup=$backup
    })
    try {
        Copy-VerifiedPayload -Directory $stageDir -Entries $entries
        $stageDll = Join-Path $stageDir $dllName
        Invoke-Registration -Dll $stageDll -Operation Register
        Invoke-Registration -Dll $stageDll -Operation Verify
        Invoke-SelfTest -ExpectedDll $stageDll
        # The active registration is now staging; keep it valid while replacing final.
        if ($mode -eq 'Upgrade') {
            Move-Item -LiteralPath $finalDir -Destination (Join-Path $addinRoot ('2022.previous-' + [Guid]::NewGuid().ToString('N')))
        }
        Copy-VerifiedPayload -Directory $finalDir -Entries $entries
        Invoke-Registration -Dll $finalDll -Operation Register
        Invoke-Registration -Dll $finalDll -Operation Verify
        Invoke-SelfTest -ExpectedDll $finalDll
        if (-not (Test-RuntimePayload $finalDir $entries)) { throw 'Final runtime changed after verification.' }
        $originBackup = if ($previous) { $previous.Backup } else { $backup }
        Write-JsonAtomic -Path $stateFile -Value ([pscustomobject]@{
            Phase='Finalized'; TargetW3u=$target.W3u; Backup=$originBackup;
            DllSHA256=(Get-FileHash -LiteralPath $finalDll -Algorithm SHA256).Hash;
            RuntimeVersion=[Reflection.AssemblyName]::GetAssemblyName($finalDll).Version.ToString()
        })
        Remove-Item -LiteralPath $stageDir -Recurse -Force
        Write-Host "MSI $mode verified: all runtime DLLs match payload and EPLAN loaded the expected version."
    } catch {
        $failure = $_
        try { Undo-MsiSync } catch { Write-Warning "Compensation failed: $_. Journal and backup retained." }
        throw $failure
    }
    return
}

Assert-Closed
if ($Phase -eq 'Stage') {
    $entries = @(Assert-Payload)
    if ((Test-Path -LiteralPath $stateFile) -or (Test-Path -LiteralPath $stageDir) -or (Test-Path -LiteralPath $finalDir)) {
        throw '2022 installation state/runtime already exists. Do not overwrite it; inspect or rollback first.'
    }
    $backup = Backup-Verified
    try {
        New-Item -ItemType Directory -Path $stageDir -Force | Out-Null
        foreach ($entry in $entries) {
            $dst = Join-Path $stageDir $entry.Name
            Copy-Item -LiteralPath (Join-Path $payload $entry.Name) -Destination $dst
            if ((Get-FileHash -LiteralPath $dst -Algorithm SHA256).Hash -ne $entry.SHA256) { throw "Stage hash mismatch: $dst" }
        }
        $dll = Join-Path $stageDir $dllName
        Invoke-Registration -Dll $dll -Operation Register
        Invoke-Registration -Dll $dll -Operation Verify
        Invoke-SelfTest
        [pscustomobject]@{ Phase='Staged';TargetW3u=$target.W3u;Backup=$backup;DllSHA256=(Get-FileHash $dll -Algorithm SHA256).Hash } |
            ConvertTo-Json | Set-Content -LiteralPath $stateFile -Encoding UTF8
        Write-Host 'STAGED: Start EPLAN 2022 GUI for ribbon/Cloud UAT. Close EPLAN before -Phase2022 Finalize.'
    } catch {
        $failure = $_
        Write-Warning "Stage failed: $failure"
        Assert-Closed
        Restore-Station -Backup $backup
        if (Test-Path -LiteralPath $stageDir) { Remove-Item -LiteralPath $stageDir -Recurse -Force }
        throw $failure
    }
    return
}

if (-not (Test-Path -LiteralPath $stateFile -PathType Leaf)) { throw 'No staged 2022 installation state.' }
$state = Get-Content -LiteralPath $stateFile -Raw | ConvertFrom-Json
if ($state.TargetW3u -ne $target.W3u -or
    -not (Test-Path -LiteralPath $state.Backup -PathType Container)) { throw 'State/target mismatch; refusing changes.' }

$stagedDll = Join-Path $stageDir $dllName
$finalDll = Join-Path $finalDir $dllName

function Get-RegisteredDll {
    if ($state.Phase -eq 'Finalized' -and (Test-Path -LiteralPath $finalDll -PathType Leaf) -and
        (Get-FileHash -LiteralPath $finalDll -Algorithm SHA256).Hash -eq $state.DllSHA256) { return $finalDll }
    if (Test-Path -LiteralPath $stagedDll -PathType Leaf) {
        if ((Get-FileHash -LiteralPath $stagedDll -Algorithm SHA256).Hash -ne $state.DllSHA256) {
            throw 'Staged DLL changed; refuse automatic changes. Inspect manually.'
        }
        return $stagedDll
    }
    return $null
}

if ($Phase -eq 'Repair') {
    $registered = Get-RegisteredDll
    if ($null -eq $registered) { throw 'No intact 2022 runtime to repair.' }
    Invoke-Registration -Dll $registered -Operation Register
    Invoke-Registration -Dll $registered -Operation Verify
    Invoke-SelfTest
    Write-Host "REPAIRED 2022 registration: $registered"
    return
}

if ($Phase -eq 'Uninstall' -or ($Phase -eq 'Rollback' -and $state.Phase -eq 'Finalized')) {
    $registered = Get-RegisteredDll
    if ($null -eq $registered) { throw 'No intact 2022 runtime to unregister; inspect manually.' }
    Invoke-Registration -Dll $registered -Operation Verify
    # The in-EPLAN Unregister operation deletes only the Oumijia module/action
    # keys it owns. No whole-STATION restore here: unrelated settings survive.
    Invoke-Registration -Dll $registered -Operation Unregister
    if (Test-Path -LiteralPath $finalDir) { Remove-Item -LiteralPath $finalDir -Recurse -Force }
    if (Test-Path -LiteralPath $stageDir) { Remove-Item -LiteralPath $stageDir -Recurse -Force }
    Remove-Item -LiteralPath $stateFile -Force
    Write-Host 'UNREGISTERED 2022 target only; shared runtime and other EPLAN targets untouched.'
    return
}

if ($state.Phase -ne 'Staged') { throw 'State is not Staged; only Repair/Uninstall/Rollback are valid now.' }

if ($Phase -eq 'Rollback') {
    if (-not (Test-Path -LiteralPath $stagedDll -PathType Leaf) -or
        (Get-FileHash -LiteralPath $stagedDll -Algorithm SHA256).Hash -ne $state.DllSHA256) {
        throw 'Staged DLL changed; refuse automatic rollback. Inspect manually.'
    }
    Invoke-Registration -Dll $stagedDll -Operation Verify
    Restore-Station -Backup $state.Backup
    if (Test-Path -LiteralPath $stageDir) { Remove-Item -LiteralPath $stageDir -Recurse -Force }
    if (Test-Path -LiteralPath $finalDir) { throw 'Final runtime exists; do not delete it automatically during staged rollback.' }
    Remove-Item -LiteralPath $stateFile -Force
    Write-Host 'ROLLED BACK 2022 STATION registration. Shared runtime and 2026 were untouched.'
    return
}

if (-not (Test-Path -LiteralPath $stagedDll -PathType Leaf) -or
    (Get-FileHash -LiteralPath $stagedDll -Algorithm SHA256).Hash -ne $state.DllSHA256 -or
    (Test-Path -LiteralPath $finalDir)) { throw 'Staged DLL hash/state mismatch or final folder already exists.' }
try {
    Invoke-Registration -Dll $stagedDll -Operation Verify
} catch {
    Write-Warning "Staged DLL is not currently registered; restoring the staged registration before finalize."
    Invoke-Registration -Dll $stagedDll -Operation Register
    Invoke-Registration -Dll $stagedDll -Operation Verify
}

# Keep 2022.staging valid while final registration runs. Moving it first made
# the STATION registration point at a missing path during the headless launch,
# so EPLAN exited non-zero even though the register script had written the new
# path. Copy first, register/verify/self-test the final copy, then remove staging.
$finalDll = Join-Path $finalDir $dllName
try {
    New-Item -ItemType Directory -Path $finalDir -Force | Out-Null
    foreach ($item in (Get-ChildItem -LiteralPath $stageDir -File -Force)) {
        Copy-Item -LiteralPath $item.FullName -Destination (Join-Path $finalDir $item.Name) -Force
    }
    if (-not (Test-Path -LiteralPath $finalDll -PathType Leaf) -or
        (Get-FileHash -LiteralPath $finalDll -Algorithm SHA256).Hash -ne $state.DllSHA256) {
        throw 'Final copy hash mismatch.'
    }
    Invoke-Registration -Dll $finalDll -Operation Register
    Invoke-Registration -Dll $finalDll -Operation Verify
    Invoke-SelfTest
    $state.Phase = 'Finalized'
    $state | ConvertTo-Json | Set-Content -LiteralPath $stateFile -Encoding UTF8
    if (Test-Path -LiteralPath $stageDir) {
        try { Remove-Item -LiteralPath $stageDir -Recurse -Force -ErrorAction Stop }
        catch { Write-Warning "Finalized, but could not remove staging folder: $stageDir" }
    }
    Write-Host "FINALIZED: $finalDll (backup: $($state.Backup))."
} catch {
    $failure = $_
    Write-Warning "Finalize failed: $failure"
    Assert-Closed
    Restore-Station -Backup $state.Backup
    if (Test-Path -LiteralPath $finalDir) { Remove-Item -LiteralPath $finalDir -Recurse -Force }
    if (Test-Path -LiteralPath $stageDir) {
        try {
            Invoke-Registration -Dll $stagedDll -Operation Register
            Invoke-Registration -Dll $stagedDll -Operation Verify
            Write-Host 'Staging restored and registered; state remains Staged.'
        } catch {
            Write-Warning 'Could not re-register the staged DLL. State remains Staged; re-run Stage from a backup if needed.'
        }
    }
    throw $failure
}

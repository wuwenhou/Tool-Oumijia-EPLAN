# Builds ONE self-contained, per-user WiX 5.0.2 MSI for Electric P8 2022.0.3.
# The MSI registers the add-in from INSIDE EPLAN via OumijiaRegister2022.cs,
# verifies it, and compensates on failure. No BAT step for the end user.
$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$version = '0.8.8' # MSI revision only; Tool product stays 0.8.0
$transactionId = [Guid]::NewGuid().ToString('D')
$sourceLabel = 'agent/m3-windows-runtime-adapter-harness @ fa72a06 donor d3875ef (Tool 0.8.0, assembly 0.8.0.6, M3 runtime candidate)'
$buildDir = Join-Path $root 'src\Oumijia.EplanAddIn\bin\Release\net48'
$requiredDlls = @(
    'Oumijia.EplAddin.EDZ.dll', 'Oumijia.EplanUi.dll',
    'Oumijia.EdzReader.dll', 'SharpCompress.dll',
    'Oumijia.CatalogClient.dll', 'Oumijia.CatalogRuntime.dll', 'Oumijia.OfflineLease.dll',
    'Microsoft.Data.Sqlite.dll', 'SQLitePCLRaw.batteries_v2.dll', 'SQLitePCLRaw.core.dll',
    'SQLitePCLRaw.provider.dynamic_cdecl.dll', 'BouncyCastle.Cryptography.dll'
)
foreach ($name in $requiredDlls) {
    if (-not (Test-Path -LiteralPath (Join-Path $buildDir $name) -PathType Leaf)) {
        throw "Missing $name. Build first: dotnet build src/Oumijia.EplanAddIn/Oumijia.EplanAddIn.csproj -c Release -p:EplanApiDir=`"C:\Program Files\EPLAN\Platform\2022.0.3\Bin`" -p:EplanApi2022=true"
    }
}
if (-not (Test-Path -LiteralPath (Join-Path $buildDir 'runtimes\win-x64\native\e_sqlite3.dll') -PathType Leaf)) {
    throw 'Missing native SQLite x64 runtime (runtimes\win-x64\native\e_sqlite3.dll).'
}

$work = if ($env:RUNNER_TEMP) { Join-Path $env:RUNNER_TEMP 'oumijia-msi' } else { Join-Path $env:TEMP 'oumijia-msi' }
if (Test-Path -LiteralPath $work) { Remove-Item -LiteralPath $work -Recurse -Force }
New-Item -ItemType Directory -Path $work -Force | Out-Null

function Esc([string]$s) { [Security.SecurityElement]::Escape($s) }
function Token([string]$s) {
    $sha = [Security.Cryptography.SHA256]::Create()
    try {
        return ([BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($s.ToLowerInvariant())))).Replace('-', '').Substring(0, 32)
    } finally { $sha.Dispose() }
}

foreach ($name in @('Oumijia.EplAddin.EDZ.dll','Oumijia.EplanUi.dll','Oumijia.EdzReader.dll')) {
    $actualVersion = [Reflection.AssemblyName]::GetAssemblyName((Join-Path $buildDir $name)).Version.ToString()
    if ($actualVersion -ne '0.8.0.6') { throw "Unexpected Tool assembly version: $name ($actualVersion); rebuild the candidate." }
}

# --- Payload: only freshly built DLLs, with an explicit source/hash manifest ---
$payload = Join-Path $work 'install-all\payload\2022'
New-Item -ItemType Directory -Path $payload -Force | Out-Null
$manifestRows = New-Object System.Collections.Generic.List[object]
foreach ($file in (Get-ChildItem -LiteralPath $buildDir -Filter '*.dll' -File | Sort-Object Name)) {
    $hash = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
    Copy-Item -LiteralPath $file.FullName -Destination (Join-Path $payload $file.Name) -Force
    $manifestRows.Add([pscustomobject]@{
            Name     = $file.Name
            SHA256   = $hash
            Source   = $sourceLabel
            BuiltFor = 'Electric P8 2022.0.3 / net48 / x64'
        })
}
# SQLitePCLRaw loads the native e_sqlite3.dll from runtimes\win-x64\native at runtime.
$runtimeSource = Join-Path $buildDir 'runtimes'
if (Test-Path -LiteralPath $runtimeSource -PathType Container) {
    Copy-Item -LiteralPath $runtimeSource -Destination (Join-Path $payload 'runtimes') -Recurse -Force
    foreach ($native in (Get-ChildItem -LiteralPath $runtimeSource -Recurse -File -Filter '*.dll' | Sort-Object FullName)) {
        $nativeHash = (Get-FileHash -LiteralPath $native.FullName -Algorithm SHA256).Hash
        $manifestRows.Add([pscustomobject]@{
                Name     = 'runtimes\' + $native.FullName.Substring($runtimeSource.Length).TrimStart('\').Replace('\', '/')
                SHA256   = $nativeHash
                Source   = $sourceLabel
                BuiltFor = 'Electric P8 2022.0.3 / net48 / x64 native SQLite'
            })
    }
}
$manifestRows | Export-Csv -LiteralPath (Join-Path $payload 'manifest.sha256.csv') -NoTypeInformation -Encoding UTF8

$scripts = Join-Path $work 'install-all'
New-Item -ItemType Directory -Path $scripts -Force | Out-Null
foreach ($name in @('EplanTargets.ps1', 'Install-2022.ps1')) {
    Copy-Item -LiteralPath (Join-Path $root "tools\install-all\$name") -Destination (Join-Path $scripts $name) -Force
}
foreach ($name in @('OumijiaRegister2022.cs', 'OumijiaReadReg.cs')) {
    Copy-Item -LiteralPath (Join-Path $root "tools\eplan-scripts\$name") -Destination (Join-Path $payload $name) -Force
}
foreach ($name in @('Msi-2022.ps1', 'MSI-README.txt', 'R.cmd')) {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot $name) -Destination (Join-Path $work $name) -Force
}
# Install-2022.ps1 resolves its payload relative to itself: <install-all>\payload\2022.
if (-not (Test-Path -LiteralPath (Join-Path $payload 'OumijiaRegister2022.cs') -PathType Leaf) -or
    -not (Test-Path -LiteralPath (Join-Path $payload 'manifest.sha256.csv') -PathType Leaf)) {
    throw 'Payload layout is invalid for Install-2022.ps1.'
}

# Fail the build BEFORE packing if any script in the actual MSI payload cannot parse.
foreach ($script in @(Get-ChildItem -LiteralPath $work -Filter '*.ps1' -File -Recurse)) {
    $tokens = $null
    $parseErrors = $null
    $null = [System.Management.Automation.Language.Parser]::ParseFile($script.FullName, [ref]$tokens, [ref]$parseErrors)
    if ($parseErrors.Count -gt 0) { throw ("Payload syntax errors in " + $script.Name + ": " + ($parseErrors | Out-String)) }
    Write-Host "PASS payload syntax: $($script.Name)"
}

# --- WiX authoring (deterministic component GUIDs, per-user HKCU keypaths) ---
$ids = New-Object 'System.Collections.Generic.List[string]'
function Emit([string]$path, [string]$rel, [string]$id, [string]$name) {
    $lines = New-Object 'System.Collections.Generic.List[string]'
    $lines.Add('<Directory Id="' + $id + '" Name="' + (Esc $name) + '">')
    $first = $true
    foreach ($file in (Get-ChildItem -LiteralPath $path -File | Sort-Object Name)) {
        $token = Token ('oumijia-msi-2022/' + $rel + '/' + $file.Name)
        $cid = 'C' + $token; $fid = 'F' + $token; $ids.Add($cid)
        $guid = [guid]::ParseExact((Token ('oumijia-msi-2022/component/' + $rel + '/' + $file.Name)), 'N').ToString('D')
        $lines.Add('<Component Id="' + $cid + '" Guid="' + $guid + '"><File Id="' + $fid + '" Source="' + (Esc $file.FullName) + '" />')
        $lines.Add('<RegistryValue Root="HKCU" Key="Software\Oumijia\MSI2022Candidate\Files" Name="' + $token + '" Type="integer" Value="1" KeyPath="yes" />')
        if ($first) { $lines.Add('<RemoveFolder Id="R' + $id + '" On="uninstall" />'); $first = $false }
        $lines.Add('</Component>')
    }
    foreach ($dir in (Get-ChildItem -LiteralPath $path -Directory | Sort-Object Name)) {
        $r = $rel + '/' + $dir.Name
        $lines.Add((Emit $dir.FullName $r ('D' + (Token $r)) $dir.Name))
    }
    $lines.Add('</Directory>')
    return ($lines -join [Environment]::NewLine)
}

$dirs = Emit $work '' 'INSTALLFOLDER' 'ToolOumijiaMSI2022'
$refs = ($ids | ForEach-Object { '<ComponentRef Id="' + $_ + '" />' }) -join [Environment]::NewLine
$license = [IO.File]::ReadAllText((Join-Path $root 'LICENSE')).Replace('\', '\\').Replace('{', '\{').Replace('}', '\}')
$license = $license.Replace([string][char]13, '').Replace([string][char]10, '\par ')
$rtf = Join-Path $work 'License.rtf'
[IO.File]::WriteAllText($rtf, ('{\rtf1\ansi ' + $license + '}'), [Text.Encoding]::ASCII)

$ps = '[SystemFolder]cmd.exe /c &quot;[INSTALLFOLDER]R.cmd&quot; '
$exeInstall = $ps + 'Install ' + $transactionId
$exeRepair = $ps + 'Repair ' + $transactionId
$exeUnregister = $ps + 'Uninstall ' + $transactionId
$exeRollback = $ps + 'Rollback ' + $transactionId
$exeCommit = $ps + 'Commit ' + $transactionId
$xml = @"
<Wix xmlns="http://wixtoolset.org/schemas/v4/wxs" xmlns:ui="http://wixtoolset.org/schemas/v4/wxs/ui">
 <Package Name="Tool Oumijia - EPLAN 2022.0.3 candidate" Manufacturer="Oumijia" Version="$version" Scope="perUser" UpgradeCode="3C1D6A74-0E5B-4C2F-9A77-4B5E8D6F1A02">
  <MajorUpgrade Schedule="afterInstallInitialize" DowngradeErrorMessage="A newer Tool Oumijia MSI is already installed." />
  <MediaTemplate EmbedCab="yes" />
  <Property Id="ARPURLINFOABOUT" Value="https://github.com/wuwenhou/Tool-Oumijia-EPLAN" />
  <Property Id="ARPCOMMENTS" Value="Candidate. Registers the 2022.0.3 add-in inside EPLAN; verification failures fail the install." />
  <StandardDirectory Id="LocalAppDataFolder">
$dirs
  </StandardDirectory>
  <StandardDirectory Id="ProgramMenuFolder" />
  <Feature Id="Complete" Title="Tool Oumijia 2022 payload" Level="1">
$refs
  </Feature>
  <ui:WixUI Id="WixUI_Minimal" />
  <WixVariable Id="WixUILicenseRtf" Value="$(Esc $rtf)" />

  <CustomAction Id="CA_Register2022" Directory="SystemFolder" ExeCommand="$exeInstall" Execute="deferred" Impersonate="yes" Return="check" />
  <CustomAction Id="CA_Repair2022" Directory="SystemFolder" ExeCommand="$exeRepair" Execute="deferred" Impersonate="yes" Return="check" />
  <CustomAction Id="CA_Unregister2022" Directory="SystemFolder" ExeCommand="$exeUnregister" Execute="deferred" Impersonate="yes" Return="check" />
  <CustomAction Id="CA_Rollback2022" Directory="SystemFolder" ExeCommand="$exeRollback" Execute="rollback" Impersonate="yes" Return="ignore" />

  <CustomAction Id="CA_Commit2022" Directory="SystemFolder" ExeCommand="$exeCommit" Execute="commit" Impersonate="yes" Return="ignore" />

  <InstallExecuteSequence>
   <Custom Action="CA_Unregister2022" Before="RemoveFiles" Condition="REMOVE~=&quot;ALL&quot; AND NOT UPGRADINGPRODUCTCODE" />
   <Custom Action="CA_Rollback2022" After="InstallFiles" Condition="NOT REMOVE~=&quot;ALL&quot;" />
   <Custom Action="CA_Register2022" After="CA_Rollback2022" Condition="NOT REMOVE~=&quot;ALL&quot; AND NOT Installed" />
   <Custom Action="CA_Repair2022" After="CA_Register2022" Condition="NOT REMOVE~=&quot;ALL&quot; AND Installed" />
   <Custom Action="CA_Commit2022" After="CA_Repair2022" Condition="NOT REMOVE~=&quot;ALL&quot;" />
  </InstallExecuteSequence>
 </Package>
</Wix>
"@
$wxs = Join-Path $work 'Package.wxs'
[IO.File]::WriteAllText($wxs, $xml, [Text.Encoding]::UTF8)

# --- Build ---
$outDir = Join-Path $root 'msi-output'
New-Item -ItemType Directory -Path $outDir -Force | Out-Null
$msi = Join-Path $outDir 'Tool-Oumijia-2022.0.3-M3-Runtime-Candidate.msi'
wix build $wxs -arch x64 -ext WixToolset.UI.wixext -culture en-US -out $msi
if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $msi -PathType Leaf)) { throw 'WiX build failed.' }

$msiHash = (Get-FileHash -LiteralPath $msi -Algorithm SHA256).Hash
$msiHash | Set-Content -LiteralPath ($msi + '.sha256')
[pscustomobject]@{
    Source      = $sourceLabel
    Version     = $version
    Target      = 'Electric P8 2022.0.3'
    MsiSHA256   = $msiHash
    Payload     = $manifestRows
} | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $outDir 'build-manifest.json') -Encoding UTF8
Write-Host "MSI: $msi"
Write-Host "SHA256: $msiHash"


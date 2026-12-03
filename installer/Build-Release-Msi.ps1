$ErrorActionPreference='Stop'
$work=Join-Path $env:RUNNER_TEMP 'oumijia-msi'
New-Item -ItemType Directory -Path $work | Out-Null
$zip=Join-Path $work 'release.zip'
Invoke-WebRequest -UseBasicParsing -Uri 'https://github.com/wuwenhou/Tool-Oumijia-EPLAN/releases/download/v0.5.1/Tool-Oumijia-v0.5.1.zip' -OutFile $zip
if ((Get-FileHash $zip -Algorithm SHA256).Hash -ne '55470EE8620C353070379B9C97E6118119584A16620FD8C54021688BD756FF16') { throw 'Release hash mismatch' }
$payload=Join-Path $work 'payload'
Expand-Archive -LiteralPath $zip -DestinationPath $payload
foreach($name in @('Install-Tool-Oumijia.bat','Install-Tool-Oumijia.ps1','addin\Oumijia.EplAddin.EDZ.dll','script\ToolOumijiaScript.cs')) {
 if(-not (Test-Path -LiteralPath (Join-Path $payload $name) -PathType Leaf)){throw "Missing $name"}
}
if ((Get-FileHash (Join-Path $payload 'addin\Oumijia.EplAddin.EDZ.dll') -Algorithm SHA256).Hash -ne '254F05F62CD9364A2AD0AC1397FD1B70BA26CBA1A327DBC1AEA24FD4A39C6B21') {throw 'DLL hash mismatch'}
Copy-Item (Join-Path $PSScriptRoot 'Activate-Release.bat') $payload
Copy-Item (Join-Path $PSScriptRoot 'MSI-README.txt') $payload
$ids=New-Object 'System.Collections.Generic.List[string]'
function Esc([string]$s){[Security.SecurityElement]::Escape($s)}
function Token([string]$s){
 $sha=[Security.Cryptography.SHA256]::Create()
 try{return ([BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($s.ToLowerInvariant())))).Replace('-','').Substring(0,32)}finally{$sha.Dispose()}
}
function Emit([string]$path,[string]$rel,[string]$id,[string]$name){
 $lines=New-Object 'System.Collections.Generic.List[string]'
 $lines.Add('<Directory Id="'+$id+'" Name="'+(Esc $name)+'">')
 $first=$true
 foreach($file in (Get-ChildItem -LiteralPath $path -File | Sort-Object Name)){
  $token=Token ($rel+'/'+$file.Name)
  $cid='C'+$token;$fid='F'+$token;$ids.Add($cid)
  $guid=[guid]::ParseExact((Token ('oumijia-msi051-preview/component/'+$rel+'/'+$file.Name)),'N').ToString('D')
  $lines.Add('<Component Id="'+$cid+'" Guid="'+$guid+'"><File Id="'+$fid+'" Source="'+(Esc $file.FullName)+'" />')
  $lines.Add('<RegistryValue Root="HKCU" Key="Software\Oumijia\MSI051Preview\Files" Name="'+$token+'" Type="integer" Value="1" KeyPath="yes" />')
  if($file.Name -eq 'Activate-Release.bat'){
   $lines.Add('<Shortcut Id="ActivateShortcut" Directory="ProgramMenuFolder" Name="Tool Oumijia - Activate in EPLAN (Preview)" Target="[SystemFolder]cmd.exe" Arguments="/c &quot;&quot;[INSTALLFOLDER]Activate-Release.bat&quot;&quot;" WorkingDirectory="INSTALLFOLDER" />')
  }
  if($first){$lines.Add('<RemoveFolder Id="R'+$id+'" On="uninstall" />');$first=$false}
  $lines.Add('</Component>')
 }
 foreach($dir in (Get-ChildItem -LiteralPath $path -Directory | Sort-Object Name)){
  $r=$rel+'/'+$dir.Name
  $lines.Add((Emit $dir.FullName $r ('D'+(Token $r)) $dir.Name))
 }
 $lines.Add('</Directory>')
 return ($lines -join [Environment]::NewLine)
}
$dirs=Emit $payload '' 'INSTALLFOLDER' 'Oumijia MSI 051 Preview'
$refs=($ids | ForEach-Object {'<ComponentRef Id="'+$_+'" />'}) -join [Environment]::NewLine
$license=[IO.File]::ReadAllText((Join-Path (Split-Path -Parent $PSScriptRoot) 'LICENSE')).Replace('\','\\').Replace('{','\{').Replace('}','\}')
$license=$license.Replace([string][char]13,'').Replace([string][char]10,'\par ')
$rtf=Join-Path $work 'License.rtf'
[IO.File]::WriteAllText($rtf,('{\rtf1\ansi '+$license+'}'),[Text.Encoding]::ASCII)
$xml=@"
<Wix xmlns="http://wixtoolset.org/schemas/v4/wxs" xmlns:ui="http://wixtoolset.org/schemas/v4/wxs/ui">
 <Package Name="Tool Oumijia EPLAN 0.5.1 - MSI Preview" Manufacturer="Oumijia" Version="0.5.1" Scope="perUser" UpgradeCode="77633EA2-C352-432F-97D9-91E33231394B">
  <MajorUpgrade Schedule="afterInstallInitialize" DowngradeErrorMessage="Newer MSI already installed." />
  <MediaTemplate EmbedCab="yes" />
  <StandardDirectory Id="LocalAppDataFolder">
$dirs
  </StandardDirectory>
  <StandardDirectory Id="ProgramMenuFolder" />
  <Feature Id="Complete" Title="Tool Oumijia release files" Level="1">
$refs
  </Feature>
  <ui:WixUI Id="WixUI_Minimal" />
  <WixVariable Id="WixUILicenseRtf" Value="$(Esc $rtf)" />
  <Property Id="ARPURLINFOABOUT" Value="https://github.com/wuwenhou/Tool-Oumijia-EPLAN" />
  <Property Id="ARPCOMMENTS" Value="Preview. EPLAN activation is separate. MSI removal does not unregister EPLAN." />
 </Package>
</Wix>
"@
$wxs=Join-Path $work 'Package.wxs'
[IO.File]::WriteAllText($wxs,$xml,[Text.Encoding]::UTF8)
New-Item -ItemType Directory -Path 'msi-output' -Force | Out-Null
$msi=Join-Path (Resolve-Path 'msi-output').ProviderPath 'Tool-Oumijia-Setup.msi'
wix build $wxs -arch x64 -ext WixToolset.UI.wixext -culture en-US -out $msi
if($LASTEXITCODE -ne 0 -or -not (Test-Path $msi)){throw 'WiX build failed'}
(Get-FileHash $msi -Algorithm SHA256).Hash | Set-Content ($msi+'.sha256')

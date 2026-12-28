@echo off
echo Preview only. Use a clean test VM with exactly one EPLAN Electric P8 2022.0.3 installation.
echo Existing Tool installations must not be overwritten. Close EPLAN first.
if exist "%APPDATA%\Tool Oumijia" goto blocked
powershell -NoProfile -Command "$r=@(foreach($b in @($env:ProgramFiles,[Environment]::GetEnvironmentVariable('ProgramFiles(x86)'))){if($b){Get-ChildItem -Path (Join-Path $b 'EPLAN\*\*\Bin\W3u.exe') -ErrorAction SilentlyContinue}});if($r.Count -ne 1 -or $r[0].FullName -notmatch '\\Electric P8\\2022\.0\.3\\Bin\\W3u\.exe$' -or (Get-Process EPLAN,W3u -ErrorAction SilentlyContinue)){exit 1}"
if errorlevel 1 goto blocked
choice /C YN /M "Activate legacy Tool on this clean TEST VM"
if errorlevel 2 exit /b 0
call "%~dp0Install-Tool-Oumijia.bat"
pause
exit /b
:blocked
echo Blocked: existing Tool, active EPLAN, or unsupported EPLAN configuration.
pause
exit /b 1

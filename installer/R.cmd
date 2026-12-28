@echo off
setlocal
echo TRACE START action=%~1 user=%USERNAME% temp=%TEMP% >> "C:\ProgramData\oumijia-wrapper-trace.txt" 2>nul
set "ACTION=%~1"
set "LOGDIR=%LOCALAPPDATA%\Tool Oumijia\logs"
if not exist "%LOGDIR%" mkdir "%LOGDIR%" 2>nul
set "PS=%SystemRoot%\Sysnative\WindowsPowerShell\v1.0\powershell.exe"
if not exist "%PS%" set "PS=%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe"
"%PS%" -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "%~dp0Msi-2022.ps1" -Action %ACTION% -TransactionId "%~2" >> "%LOGDIR%\msi-ca-%ACTION%-%RANDOM%.log" 2>&1
exit /b %ERRORLEVEL%

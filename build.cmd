@echo off
rem 绕过执行策略调用 build.ps1（部分机器默认 Restricted，直接双击 ps1 会被拦）
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0build.ps1" %*
if errorlevel 1 pause

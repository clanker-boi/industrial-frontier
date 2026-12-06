@echo off
rem Industrial Frontier: double-click to start Space Engineers 2 through Steam with this plugin.
rem A plugin is unsigned code that runs with your user rights. Only run it if you trust where you got it.
rem If Steam is not found automatically, run from a command prompt:
rem   launch.cmd -SteamDir "<folder that contains steam.exe>"
rem Structure adapted from Keen Software House's PrototypeEngineers launch.cmd (MIT). See NOTICE.txt.
setlocal
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0Launch-IndustrialFrontier.ps1" %*
set "IF_EXIT=%ERRORLEVEL%"
if not "%IF_EXIT%"=="0" pause
exit /b %IF_EXIT%

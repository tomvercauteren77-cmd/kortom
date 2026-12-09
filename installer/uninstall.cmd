@echo off
rem Kortom verwijderen. Je lessen in Documenten\Kortom blijven staan.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0install.ps1" -Uninstall %*
echo.
pause

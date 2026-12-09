@echo off
rem Notulist Les verwijderen. Je lessen in Documenten\Notulist Les blijven staan.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0install.ps1" -Uninstall %*
echo.
pause

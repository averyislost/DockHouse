@echo off
title Make a DockHouse release
cd /d "%~dp0"
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0tools\release\make-release.ps1" %*
echo.
pause

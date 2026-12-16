@echo off
rem Drag your Charlie Murder Xbox Live Arcade package (or the folder extracted from it) onto this file.
title Charlie Murder PS3 PKG builder
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0builder\build-pkg.ps1" -Game "%~1"
echo.
pause

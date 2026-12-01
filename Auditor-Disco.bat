@echo off
title Auditor de Disco
powershell.exe -NoProfile -STA -ExecutionPolicy Bypass -File "%~dp0AuditorDisco.ps1"
if errorlevel 1 pause

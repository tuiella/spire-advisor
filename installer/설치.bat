@echo off
chcp 65001 >nul
title SpireAdvisor
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0tools\install.ps1"
if errorlevel 1 pause

@echo off
powershell -NoProfile -Command "Start-Process -FilePath '%~dp0OptiToggle.exe' -Verb RunAs"

@echo off
setlocal
py.exe -3 -B "%~dp0scripts\verify_ux10_desktop.py" %*
set "result=%errorlevel%"
if "%~1"=="" pause
exit /b %result%

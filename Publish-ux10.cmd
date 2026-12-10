@echo off
setlocal
chcp 65001 >nul
set "release_root=%~dp0.."
set "version=1.0.2-ux.10"
echo SnapFusion %version% - publish the verified preview to GitHub
echo Checking the verified files and looking for an existing GitHub preview...
py.exe -3 -B "%~dp0scripts\publish_preview_assets.py" --version "%version%" --zip "%release_root%\SnapFusion-%version%-win-x64.zip" --installer "%release_root%\SnapFusion-%version%-win-x64-setup.exe" --notes "%~dp0docs\reports\ux10-release-notes.md" --zip-sha256 64361daa060e16e40991f2ed57ecf19dfd829bb2df4336559fc5701384e3e50d --installer-sha256 d54c9418a4d2bf063424b994131aff059df86c4482b36bd2013ba7db470c52b5
set "publish_status=%errorlevel%"
if not "%publish_status%"=="0" echo Release failed or verification was interrupted. Review the message above before retrying.
pause
exit /b %publish_status%

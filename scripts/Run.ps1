param([switch]$Build)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$env:DOTNET_CLI_HOME = Join-Path $projectRoot '.tools/dotnet-home'
$env:DOTNET_ROOT = Join-Path $projectRoot '.tools/dotnet'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
$appPath = Join-Path $projectRoot 'src/SnapFusion.App/bin/Release/net10.0-windows/SnapFusion.exe'
if ($Build -or -not (Test-Path -LiteralPath $appPath)) { & (Join-Path $PSScriptRoot 'Build.ps1') }
# User-facing application explicitly launched by this script.
Start-Process -FilePath $appPath -WorkingDirectory $projectRoot

param([string]$Configuration = 'Release')
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$env:DOTNET_CLI_HOME = Join-Path $projectRoot '.tools/dotnet-home'
$env:DOTNET_ROOT = Join-Path $projectRoot '.tools/dotnet'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
$dotnetExe = Join-Path $env:DOTNET_ROOT 'dotnet.exe'
if (-not (Test-Path -LiteralPath $dotnetExe)) { throw 'Run scripts/Bootstrap.ps1 first.' }
Push-Location $projectRoot
try {
    & $dotnetExe restore SnapFusion.slnx
    if ($LASTEXITCODE -ne 0) { throw 'Restore failed.' }
    & $dotnetExe build SnapFusion.slnx -c $Configuration --no-restore -m:1 -nr:false
    if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }
} finally { Pop-Location }

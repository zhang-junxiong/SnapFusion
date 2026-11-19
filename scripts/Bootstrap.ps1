param([string]$SdkVersion = '10.0.403')
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$env:DOTNET_CLI_HOME = Join-Path $projectRoot '.tools/dotnet-home'
$sdkDirectory = Join-Path $projectRoot '.tools/dotnet'
$sdkExe = Join-Path $sdkDirectory 'dotnet.exe'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
$env:DOTNET_ROOT = $sdkDirectory
if (Test-Path -LiteralPath $sdkExe) {
    & $sdkExe --version
    if ($LASTEXITCODE -ne 0) { throw 'Existing local SDK cannot run.' }
    return
}
$metadata = Invoke-RestMethod 'https://dotnetcli.blob.core.windows.net/dotnet/release-metadata/10.0/releases.json'
$sdk = $metadata.releases.sdks | Where-Object version -eq $SdkVersion | Select-Object -First 1
if (-not $sdk) { throw "SDK $SdkVersion not found in official metadata." }
$archive = $sdk.files | Where-Object { $_.rid -eq 'win-x64' -and $_.name -like '*.zip' } | Select-Object -First 1
if (-not $archive) { throw 'Official Windows x64 archive missing.' }
New-Item -ItemType Directory -Force -Path $sdkDirectory | Out-Null
$zipPath = Join-Path $projectRoot ".tools/dotnet-sdk-$SdkVersion.zip"
Write-Output "Downloading official SDK $SdkVersion (local only, no system PATH changes)."
Invoke-WebRequest -Uri $archive.url -OutFile $zipPath
if ((Get-FileHash -LiteralPath $zipPath -Algorithm SHA512).Hash -ne $archive.hash) { throw 'SDK SHA512 verification failed.' }
Write-Output 'SHA512 verified; extracting SDK.'
# A copied workspace may contain only part of the SDK. Restore the verified archive in place.
Expand-Archive -LiteralPath $zipPath -DestinationPath $sdkDirectory -Force
Get-Content -LiteralPath (Join-Path $sdkDirectory 'LICENSE.txt') -TotalCount 8
& $sdkExe --info
if ($LASTEXITCODE -ne 0) { throw 'SDK verification failed.' }

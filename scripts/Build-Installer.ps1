param(
    [string]$Version,
    [string]$PackageRoot,
    [string]$OutputDirectory,
    [string]$IsccPath,
    [hashtable]$Signing,
    [switch]$Force
)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot

if ([string]::IsNullOrWhiteSpace($Version)) {
    [xml]$project = Get-Content -LiteralPath (Join-Path $projectRoot 'src/SnapFusion.App/SnapFusion.App.csproj') -Raw
    $Version = [string]$project.Project.PropertyGroup.Version
}
if ($Version -notmatch '^[0-9A-Za-z][0-9A-Za-z.-]*$') { throw 'Invalid version directory name.' }

if ([string]::IsNullOrWhiteSpace($PackageRoot)) {
    $PackageRoot = Join-Path $projectRoot "artifacts/packages/SnapFusion-$Version-win-x64"
}
$PackageRoot = [IO.Path]::GetFullPath($PackageRoot)
if (-not (Test-Path -LiteralPath (Join-Path $PackageRoot 'SnapFusion.exe'))) {
    throw "Package root does not contain SnapFusion.exe: $PackageRoot"
}

if ([string]::IsNullOrWhiteSpace($OutputDirectory)) {
    $OutputDirectory = Join-Path $projectRoot 'artifacts/packages'
}
$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)
New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null

if ([string]::IsNullOrWhiteSpace($IsccPath)) {
    $candidates = @(
        $env:INNO_SETUP_ISCC,
        (Join-Path $env:LOCALAPPDATA 'Programs/Inno Setup 6/ISCC.exe'),
        (Join-Path $env:LOCALAPPDATA 'Programs/Inno Setup 7/ISCC.exe'),
        'C:\Program Files (x86)\Inno Setup 6\ISCC.exe',
        'C:\Program Files\Inno Setup 6\ISCC.exe'
    )
    $IsccPath = $candidates | Where-Object { $_ -and (Test-Path -LiteralPath $_) } | Select-Object -First 1
    if (-not $IsccPath) {
        $command = Get-Command 'ISCC.exe' -ErrorAction SilentlyContinue
        if ($command) { $IsccPath = $command.Source }
    }
}
if (-not $IsccPath -or -not (Test-Path -LiteralPath $IsccPath)) {
    throw 'Inno Setup compiler (ISCC.exe) not found. Install it with: winget install JRSoftware.InnoSetup'
}

# Inno Setup only accepts a numeric x.y.z.w file version, so map 1.0.2-ux.4 to 1.0.2.4.
$core = ($Version -split '[-+]')[0]
$numbers = @($core -split '\.' | ForEach-Object { if ($_ -match '^\d+$') { [int]$_ } else { 0 } })
while ($numbers.Count -lt 3) { $numbers += 0 }
$revision = 0
if ($Version -match '\.(\d+)$') { $revision = [int]$Matches[1] }
$versionInfo = '{0}.{1}.{2}.{3}' -f $numbers[0], $numbers[1], $numbers[2], $revision

$setupName = "SnapFusion-$Version-win-x64-setup"
$setupPath = Join-Path $OutputDirectory "$setupName.exe"
if (Test-Path -LiteralPath $setupPath) {
    if (-not $Force) { throw "Installer already exists: $setupPath (use -Force to rebuild)" }
    Remove-Item -LiteralPath $setupPath, "$setupPath.sha256" -Force -ErrorAction SilentlyContinue
}

$iconPath = Join-Path $projectRoot 'src/SnapFusion.App/Assets/SnapFusion.ico'
$scriptPath = Join-Path $projectRoot 'installer/SnapFusion.iss'
Write-Host "ISCC       : $IsccPath"
Write-Host "Payload    : $PackageRoot"
Write-Host "Version    : $Version ($versionInfo)"
Write-Host "Output     : $setupPath"

& $IsccPath "/DAppVersion=$Version" "/DPackageRoot=$PackageRoot" "/DOutputDir=$OutputDirectory" `
    "/DSetupIcon=$iconPath" "/DVersionInfoVersion=$versionInfo" '/Qp' $scriptPath
if ($LASTEXITCODE -ne 0) { throw "ISCC failed with exit code $LASTEXITCODE." }
if (-not (Test-Path -LiteralPath $setupPath)) { throw "ISCC reported success but $setupPath is missing." }

if ($Signing) {
    . (Join-Path $PSScriptRoot 'ReleaseSigning.ps1')
    Protect-SnapFusionExecutable -File $setupPath @Signing
}
$hash = (Get-FileHash -LiteralPath $setupPath -Algorithm SHA256).Hash
$size = (Get-Item -LiteralPath $setupPath).Length
# Same layout as the ZIP checksum file: "<lowercase sha256>  <file name>".
Set-Content -LiteralPath "$setupPath.sha256" -Value ("{0}  {1}" -f $hash.ToLowerInvariant(), "$setupName.exe") -Encoding ascii
Write-Host ("Installer  : {0} ({1:N0} bytes)" -f $setupPath, $size)
Write-Host "SHA256     : $hash"
[pscustomobject]@{ Path = $setupPath; Sha256 = $hash; Bytes = $size; Version = $Version }

param(
    [Parameter(Mandatory)][string]$ZipPath,
    [Parameter(Mandatory)][string]$ValidationReport,
    [Parameter(Mandatory)][string]$Version,
    [Parameter(Mandatory)]    [string]$NotesPath,
    [string]$InstallerPath,
    [string]$GhPath = 'gh',
    [switch]$Prerelease
)
$ErrorActionPreference = 'Stop'
$repository = 'zhang-junxiong/SnapFusion-Releases'
if ($Version -notmatch '^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$') { throw 'Invalid release version.' }
if ($Version.Contains('-') -and -not $Prerelease) { throw 'A preview version must use -Prerelease.' }
$zip = (Resolve-Path -LiteralPath $ZipPath).Path
$notes = (Resolve-Path -LiteralPath $NotesPath).Path
if ([IO.Path]::GetFileName($zip) -ne "SnapFusion-$Version-win-x64.zip") { throw 'Package filename does not match version.' }
$validation = Get-Content -LiteralPath $ValidationReport -Raw | ConvertFrom-Json
$sha256 = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash
if ($validation.sha256 -ne $sha256 -or $validation.zipBytes -ne (Get-Item -LiteralPath $zip).Length -or
    @($validation.probes).Count -lt 26 -or @($validation.licenses).Count -lt 39 -or @($validation.runtimeModules).Count -ne 3 -or
    @($validation.probes | Where-Object { $_.exitCode -ne 0 -or
        ($_.passed -le 0 -and $_.command -notin @('--m8-perf', '--m8-soak')) }).Count -gt 0 -or
    @($validation.licenses | Where-Object { -not $_.matches }).Count -gt 0) { throw 'Complete successful package validation is required.' }
Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive = [IO.Compression.ZipFile]::OpenRead($zip)
try {
    $names = @($archive.Entries | ForEach-Object { $_.FullName.Replace('\','/') })
    if ($names -notcontains 'SnapFusion.exe' -or $names -notcontains 'USER_GUIDE.md' -or
        @($names | Where-Object { $_ -match '(^|/)(docs|tasks|src|tests|artifacts|deliverables|\.tools|\.git)/|\.(pdb|cs|csproj|slnx|trx|log|dmp)$' }).Count -gt 0) {
        throw 'Not a public binary-only package. Build with Publish.ps1 -PublicRelease.'
    }
} finally { $archive.Dispose() }
$visibility = & $GhPath repo view $repository --json isPrivate --jq .isPrivate
if ($LASTEXITCODE -ne 0 -or $visibility -ne 'false') { throw 'Expected public download repository is unavailable.' }
$checksum = "$zip.sha256"
if (Test-Path -LiteralPath $checksum) { throw 'Checksum file exists; preserve previous release inputs.' }
[IO.File]::WriteAllText($checksum, "$($sha256.ToLowerInvariant())  $([IO.Path]::GetFileName($zip))`n")
# Optional setup.exe: the human-facing download. The ZIP stays attached because the
# in-app updater resolves its asset by the exact name SnapFusion-<version>-win-x64.zip.
$installer = $null
$installerChecksum = $null
if ($InstallerPath) {
    $installer = (Resolve-Path -LiteralPath $InstallerPath).Path
    if ([IO.Path]::GetFileName($installer) -ne "SnapFusion-$Version-win-x64-setup.exe") { throw 'Installer filename does not match version.' }
    $installerChecksum = "$installer.sha256"
    if (-not (Test-Path -LiteralPath $installerChecksum)) {
        [IO.File]::WriteAllText($installerChecksum, "$((Get-FileHash -LiteralPath $installer -Algorithm SHA256).Hash.ToLowerInvariant())  $([IO.Path]::GetFileName($installer))`n")
    }
}
$arguments = @('release', 'create', "v$Version", '--repo', $repository, '--draft', '--title', "SnapFusion $Version", '--notes-file', $notes, $zip, $checksum)
if ($installer) { $arguments += $installer, $installerChecksum }
if ($Prerelease) { $arguments += '--prerelease' }
& $GhPath @arguments
if ($LASTEXITCODE -ne 0) { throw 'Draft release creation/upload failed; no overwrite attempted.' }
& $GhPath release edit "v$Version" --repo $repository --draft=false
if ($LASTEXITCODE -ne 0) { throw 'Release remains a draft; inspect before retrying publication.' }
Write-Output "Published https://github.com/$repository/releases/tag/v$Version"

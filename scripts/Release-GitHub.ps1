param(
    [Parameter(Mandatory)][string]$ZipPath,
    [string]$ValidationReport,
    [Parameter(Mandatory)][string]$Version,
    [Parameter(Mandatory)]    [string]$NotesPath,
    [string]$InstallerPath,
    [string]$UpgradeLauncherPath,
    [string]$GhPath = 'gh',
    [switch]$Prerelease,
    [switch]$UseWindowsCredential,
    [string[]]$DeltaPath = @()
)
$ErrorActionPreference = 'Stop'
$repository = 'zhang-junxiong/SnapFusion-Releases'
if ($Version -notmatch '^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$') { throw 'Invalid release version.' }
if ($Version.Contains('-') -and -not $Prerelease) { throw 'A preview version must use -Prerelease.' }
$zip = (Resolve-Path -LiteralPath $ZipPath).Path
$notes = (Resolve-Path -LiteralPath $NotesPath).Path
if ([IO.Path]::GetFileName($zip) -ne "SnapFusion-$Version-win-x64.zip") { throw 'Package filename does not match version.' }
$sha256 = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash
if (-not $ValidationReport) {
    if (-not $UseWindowsCredential) { throw 'Provide the package validation report with -ValidationReport.' }
    $validationRoot = Join-Path (Split-Path -Parent $PSScriptRoot) 'artifacts/update-release-validation'
    $cacheFolder = Join-Path $validationRoot $sha256.ToLowerInvariant()
    $ValidationReport = Join-Path $cacheFolder 'validation.json'
    if (-not (Test-Path -LiteralPath $ValidationReport -PathType Leaf)) {
        $runDirectory = Join-Path $validationRoot ("ux-package-" + [Guid]::NewGuid().ToString('N'))
        Write-Host "Running packaged-app verification. Evidence: $runDirectory"
        & (Join-Path $PSScriptRoot 'Validate-Package.ps1') -ZipPath $zip -OutputDirectory $runDirectory -IncludeM8 -IncludeLanguages
        [void][IO.Directory]::CreateDirectory($cacheFolder)
        $completed = Join-Path $runDirectory 'validation.json'
        try {
            [IO.File]::Move($completed, $ValidationReport)
        } catch [IO.IOException] {
            if (-not [IO.File]::Exists($ValidationReport)) { throw }
        }
    }
}
$validation = Get-Content -LiteralPath $ValidationReport -Raw | ConvertFrom-Json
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
function Get-ReleaseChecksum([string]$Path, [string]$Hash) {
    $checksumPath = "$Path.sha256"
    $expected = "{0}  {1}" -f $Hash.ToLowerInvariant(), [IO.Path]::GetFileName($Path)
    if (Test-Path -LiteralPath $checksumPath) {
        if (([IO.File]::ReadAllText($checksumPath)).TrimEnd([char[]]"`r`n") -cne $expected) {
            throw "Checksum differs from release artifact: $checksumPath"
        }
    } else {
        [IO.File]::WriteAllText($checksumPath, $expected + "`n")
    }
    return $checksumPath
}

$checksum = Get-ReleaseChecksum $zip $sha256
$arguments = @('release', 'create', "v$Version", '--repo', $repository, '--draft', '--title', "SnapFusion $Version", '--notes-file', $notes, $zip, $checksum)
foreach ($asset in @(@{Path=$InstallerPath; Suffix='setup'}, @{Path=$UpgradeLauncherPath; Suffix='upgrade'})) {
    if (-not $asset.Path) { continue }
    $file = (Resolve-Path -LiteralPath $asset.Path).Path
    if ([IO.Path]::GetFileName($file) -cne "SnapFusion-$Version-win-x64-$($asset.Suffix).exe") {
        throw "Asset filename does not match the version or package type: $file"
    }
    $digest = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash
    $arguments += $file, (Get-ReleaseChecksum $file $digest)
}
$deltaArguments = @()
foreach ($item in $DeltaPath) {
    $file = (Resolve-Path -LiteralPath $item).Path
    $prefix = [regex]::Escape("SnapFusion-$Version-win-x64.from-")
    if ([IO.Path]::GetFileName($file) -cnotmatch "^${prefix}(\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?)\.sfd$") { throw 'Unexpected delta filename.' }
    $baseVersion = $Matches[1]
    $stream = [IO.File]::OpenRead($file)
    try {
        $reader = [IO.BinaryReader]::new($stream)
        if ($reader.ReadUInt32() -ne 0x31444653 -or $stream.Length -ge $validation.zipBytes) { throw 'Invalid delta container.' }
        $length = $reader.ReadInt32()
        if ($length -le 0 -or $length -gt 4194304) { throw 'Invalid delta manifest length.' }
        $header = [Text.Encoding]::UTF8.GetString($reader.ReadBytes($length)) | ConvertFrom-Json
        if ($header.From -cne $baseVersion -or $header.To -cne $Version -or
            $header.ZipHash -ne $sha256 -or $header.ZipLength -ne $validation.zipBytes) { throw 'Delta does not target this verified ZIP.' }
    } finally { $stream.Dispose() }
    $arguments += $file, (Get-ReleaseChecksum $file (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash)
    $deltaArguments += '--delta', $file
}
if ($UseWindowsCredential) {
    if (-not $Prerelease -or -not $InstallerPath -or $UpgradeLauncherPath) {
        throw 'Windows credential publishing supports a preview ZIP, installer, optional deltas and corresponding checksums.'
    }
    $publisher = Join-Path $PSScriptRoot 'publish_preview_assets.py'
    $installer = (Resolve-Path -LiteralPath $InstallerPath).Path
    & py.exe -3 -B $publisher --version $Version --notes $notes --zip $zip --installer $installer @deltaArguments
    if ($LASTEXITCODE -ne 0) { throw 'Release verification or publication did not finish. See the preceding message.' }
    return
}
$visibility = & $GhPath repo view $repository --json isPrivate --jq .isPrivate
if ($LASTEXITCODE -ne 0 -or $visibility -ne 'false') { throw 'Expected public download repository is unavailable.' }
if ($Prerelease) { $arguments += '--prerelease' }
& $GhPath @arguments
if ($LASTEXITCODE -ne 0) { throw 'Draft release creation/upload failed; no overwrite attempted.' }
& $GhPath release edit "v$Version" --repo $repository --draft=false
if ($LASTEXITCODE -ne 0) { throw 'Release remains a draft; inspect before retrying publication.' }
Write-Output "Published https://github.com/$repository/releases/tag/v$Version"

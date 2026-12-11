param(
    [Parameter(Mandatory)][string]$ZipPath,
    [string]$OutputDirectory,
    [string]$DotnetPath = 'dotnet'
)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$version = '1.0.2-ux.8'
$name = "SnapFusion-$version-win-x64"
$zip = Get-Item -LiteralPath $ZipPath
if ($zip.Name -cne "$name.zip") { throw "Expected $name.zip" }
if (-not $OutputDirectory) { $OutputDirectory = $zip.DirectoryName }
$output = [IO.Path]::GetFullPath($OutputDirectory)
[void][IO.Directory]::CreateDirectory($output)
$exe = Join-Path $output "$name-upgrade.exe"
if ((Test-Path -LiteralPath $exe) -or (Test-Path -LiteralPath "$exe.sha256")) { throw "Upgrade artifact already exists at $exe" }
$hash = (Get-FileHash -LiteralPath $zip.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
$project = Join-Path $projectRoot 'src/SnapFusion.LegacyUpgrade/SnapFusion.LegacyUpgrade.csproj'
$work = Join-Path ([IO.Path]::GetTempPath()) ('SnapFusion.LegacyUpgrade.' + [guid]::NewGuid().ToString('N'))
$stage = Join-Path $work 'bundle'
& $DotnetPath publish $project -c Release -r win-x64 --artifacts-path $work -m:1 -nr:false -o $stage "-p:TargetZipBytes=$($zip.Length)" "-p:TargetZipSha256=$hash" -p:NuGetAudit=false
if ($LASTEXITCODE -ne 0) { throw 'Legacy upgrade executable publish failed.' }
$built = Join-Path $stage "$name-upgrade.exe"
if (-not (Test-Path -LiteralPath $built)) { throw 'Expected bundled executable is missing.' }
[IO.File]::Copy($built, $exe, $false)
$exeHash = (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash.ToLowerInvariant()
[IO.File]::WriteAllText("$exe.sha256", "$exeHash  $name-upgrade.exe`n", [Text.Encoding]::ASCII)
[pscustomobject]@{ Path=$exe; Bytes=(Get-Item -LiteralPath $exe).Length; Sha256=$exeHash; BoundZipSha256=$hash }
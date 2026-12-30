param(
    [string]$Version, [switch]$PublicRelease, [switch]$Installer, [string[]]$DeltaFromVersion = @(),
    [switch]$IncludeLite, [string]$OutputDirectory,
    [string]$CertificateThumbprint, [string]$SignToolPath, [string]$TimestampUrl
)
. (Join-Path $PSScriptRoot 'ReleaseSigning.ps1')
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($Version)) {
    [xml]$project = Get-Content -LiteralPath (Join-Path $projectRoot 'src/SnapFusion.App/SnapFusion.App.csproj') -Raw
    $Version = [string]$project.Project.PropertyGroup.Version
}
if ($Version -notmatch '^[0-9A-Za-z][0-9A-Za-z.-]*$') { throw 'Invalid version directory name.' }
$env:DOTNET_CLI_HOME = Join-Path $projectRoot '.tools/dotnet-home'
$env:DOTNET_ROOT = Join-Path $projectRoot '.tools/dotnet'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
$packageName = "SnapFusion-$Version-win-x64"
if (-not $OutputDirectory) { $OutputDirectory = Join-Path $projectRoot 'artifacts/packages' }
$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)
$packageRoot = Join-Path $OutputDirectory $packageName
$signing = @{ Thumbprint=$CertificateThumbprint; SignToolPath=$SignToolPath; TimestampUrl=$TimestampUrl }
$null = Get-SnapFusionSigner $CertificateThumbprint
if ($PublicRelease -and (Test-Path -LiteralPath "$packageRoot-release")) { throw 'Release folder exists.' }
if ($IncludeLite -and ((Test-Path -LiteralPath "$packageRoot-lite") -or (Test-Path -LiteralPath "$packageRoot-lite.zip"))) { throw 'Lite package exists.' }
$assets = [Collections.Generic.List[string]]::new()
$zipPath = "$packageRoot.zip"
if ((Test-Path -LiteralPath $packageRoot) -or (Test-Path -LiteralPath $zipPath)) { throw 'Output already exists; choose a new version to preserve previous artifacts.' }
Push-Location $projectRoot
try {
    # A local preview may include changes not represented by HEAD. Do not stamp
    # the previous release's commit as the exact source of a modified binary.
    if ($PublicRelease) {
        . (Join-Path $PSScriptRoot 'ReleaseSource.ps1')
        $source = Get-SnapFusionSourceStamp $projectRoot
    }
    $metadata = @()
    if ((Test-Path -LiteralPath (Join-Path $projectRoot '.git')) -and (Get-Command git -ErrorAction SilentlyContinue)) {
        $changes = git status --porcelain -- src Directory.Build.props global.json NuGet.Config
        if ($LASTEXITCODE -eq 0 -and $changes) {
            $metadata = @('-p:IncludeSourceRevisionInInformationalVersion=false', "-p:InformationalVersion=$Version+local")
        }
    }
    function Publish-SnapFusionPayload([string]$packageRoot,[string]$contained) {
    $zipPath = "$packageRoot.zip"
    # Both apphosts share the runtime and application assemblies. The isolated workers
    # still have their own dependency directories and keep the same startup protocol.
    & (Join-Path $env:DOTNET_ROOT 'dotnet.exe') publish src/SnapFusion.Cli/SnapFusion.Cli.csproj -c Release -r win-x64 --self-contained $contained -m:1 -nr:false "-p:Version=$Version" @metadata -o $packageRoot
    if ($LASTEXITCODE -ne 0) { throw 'CLI publish failed.' }
    & (Join-Path $env:DOTNET_ROOT 'dotnet.exe') publish src/SnapFusion.App/SnapFusion.App.csproj -c Release -r win-x64 --self-contained $contained -m:1 -nr:false "-p:Version=$Version" @metadata -o $packageRoot
    if ($LASTEXITCODE -ne 0) { throw 'Publish failed.' }
    & (Join-Path $env:DOTNET_ROOT 'dotnet.exe') publish src/SnapFusion.Worker/SnapFusion.Worker.csproj -c Release -r win-x64 --self-contained $contained -m:1 -nr:false "-p:Version=$Version" @metadata -o (Join-Path $packageRoot 'worker')
    if ($LASTEXITCODE -ne 0) { throw 'Worker publish failed.' }
    & (Join-Path $env:DOTNET_ROOT 'dotnet.exe') publish src/SnapFusion.Recording.Worker/SnapFusion.Recording.Worker.csproj -c Release -r win-x64 --self-contained $contained -m:1 -nr:false "-p:Version=$Version" @metadata -o (Join-Path $packageRoot 'recorder')
    if ($LASTEXITCODE -ne 0) { throw 'Recording worker publish failed.' }
    Copy-Item -LiteralPath (Join-Path $env:DOTNET_ROOT 'LICENSE.txt') -Destination (Join-Path $packageRoot 'DOTNET-LICENSE.txt')
    Copy-Item -LiteralPath (Join-Path $env:DOTNET_ROOT 'ThirdPartyNotices.txt') -Destination (Join-Path $packageRoot 'DOTNET-ThirdPartyNotices.txt')
    Copy-Item -LiteralPath (Join-Path $projectRoot 'scripts/Measure-UpdatePerformance.ps1') -Destination (Join-Path $packageRoot 'Measure-UpdatePerformance.ps1')
    Copy-Item -LiteralPath (Join-Path $projectRoot 'scripts/Measure-DesktopCapture.ps1') -Destination (Join-Path $packageRoot 'Measure-DesktopCapture.ps1')
    Copy-Item -LiteralPath (Join-Path $projectRoot 'docs/DESKTOP_CAPTURE_TIMING.md') -Destination (Join-Path $packageRoot 'DESKTOP_CAPTURE_TIMING.md')
    if ($PublicRelease) {
        Copy-Item -LiteralPath (Join-Path $projectRoot 'docs/PUBLIC_USER_GUIDE.md') -Destination (Join-Path $packageRoot 'USER_GUIDE.md')
        # Public downloads contain the runnable application and license notices, not internal reports or debug symbols.
        $verifiedPackageRoot = [IO.Path]::GetFullPath($packageRoot) + [IO.Path]::DirectorySeparatorChar
        foreach ($symbols in Get-ChildItem -LiteralPath $packageRoot -Recurse -File -Filter '*.pdb') {
            if (-not $symbols.FullName.StartsWith($verifiedPackageRoot, [StringComparison]::OrdinalIgnoreCase)) { throw 'Symbol path escaped package root.' }
            Remove-Item -LiteralPath $symbols.FullName
        }
    } else {
    Copy-Item -LiteralPath (Join-Path $projectRoot 'docs/USER_GUIDE.md') -Destination (Join-Path $packageRoot 'USER_GUIDE.md')
    Copy-Item -LiteralPath (Join-Path $projectRoot 'docs/DEPENDENCIES.md') -Destination (Join-Path $packageRoot 'DEPENDENCIES.md')
    Copy-Item -LiteralPath (Join-Path $projectRoot 'docs') -Destination (Join-Path $packageRoot 'docs') -Recurse
    Copy-Item -LiteralPath (Join-Path $projectRoot 'tasks') -Destination (Join-Path $packageRoot 'tasks') -Recurse
    Copy-Item -LiteralPath (Join-Path $projectRoot 'examples') -Destination (Join-Path $packageRoot 'examples') -Recurse
    $rootGuide = Join-Path $packageRoot 'USER_GUIDE.md'
    $guideText = [System.IO.File]::ReadAllText($rootGuide).Replace('](reports/', '](docs/reports/').Replace('](ADR/', '](docs/ADR/').Replace('](IMPLEMENTATION_STATUS.md)', '](docs/IMPLEMENTATION_STATUS.md)').Replace('](DATA_EXTENSIONS.md)', '](docs/DATA_EXTENSIONS.md)').Replace('](CHANGELOG.md)', '](docs/CHANGELOG.md)').Replace('](RELEASE_GATES.md)', '](docs/RELEASE_GATES.md)').Replace('](../tasks/', '](tasks/')
    [System.IO.File]::WriteAllText($rootGuide, $guideText)
    $rootDependencies = Join-Path $packageRoot 'DEPENDENCIES.md'
    [System.IO.File]::WriteAllText($rootDependencies, [System.IO.File]::ReadAllText($rootDependencies).Replace('](../third_party/', '](third_party/'))
    }
    if ($PublicRelease) { Copy-Item -LiteralPath (Join-Path $projectRoot 'examples') -Destination (Join-Path $packageRoot 'examples') -Recurse }
    $dependencyLicenses = Join-Path $projectRoot 'third_party/licenses'
    if (Test-Path -LiteralPath $dependencyLicenses) {
        New-Item -ItemType Directory -Path (Join-Path $packageRoot 'third_party') | Out-Null
        Copy-Item -LiteralPath $dependencyLicenses -Destination (Join-Path $packageRoot 'third_party/licenses') -Recurse
    }
    Copy-Item -LiteralPath (Join-Path $projectRoot 'docs/LOCAL_AUTOMATION.md') -Destination (Join-Path $packageRoot 'LOCAL_AUTOMATION.md')
    if ($contained -eq 'false') {
        [IO.File]::WriteAllText((Join-Path $packageRoot 'LITE.txt'), 'Requires Microsoft .NET Desktop Runtime 10 x64. OCR models included. In-app updates install the full offline edition.')
    }
    foreach ($binary in Get-ChildItem -LiteralPath $packageRoot -Recurse -File -Filter 'SnapFusion*.exe') {
        Protect-SnapFusionExecutable -File $binary.FullName @signing
    }
    [IO.Compression.ZipFile]::CreateFromDirectory($packageRoot,$zipPath,[IO.Compression.CompressionLevel]::Optimal,$false)
    $hash = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
    [IO.File]::WriteAllText("$zipPath.sha256", "$hash  $([IO.Path]::GetFileName($zipPath))`n")
    $assets.Add($zipPath)
    }
    Publish-SnapFusionPayload $packageRoot 'true'
    if ($IncludeLite) { Publish-SnapFusionPayload "$packageRoot-lite" 'false' }
    foreach ($baseVersion in $DeltaFromVersion) {
        if ($baseVersion -notmatch '^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$') { throw 'Invalid delta source version.' }
        $baseDirectory = Join-Path $projectRoot "artifacts/packages/SnapFusion-$baseVersion-win-x64"
        $delta = Join-Path $OutputDirectory "$packageName.from-$baseVersion.sfd"
        if (-not (Test-Path -LiteralPath $baseDirectory -PathType Container)) { throw "Missing unpacked base: $baseDirectory" }
        if (Test-Path -LiteralPath "$delta.sha256") { throw 'Delta checksum already exists.' }
        & (Join-Path $env:DOTNET_ROOT 'dotnet.exe') run --project tools/SnapFusion.DeltaBuilder -c Release -- $baseVersion $baseDirectory $Version $zipPath
        if ($LASTEXITCODE -ne 0) { throw 'Delta creation or byte-for-byte ZIP verification failed.' }
        $assets.Add($delta)
        $digest = (Get-FileHash -LiteralPath $delta -Algorithm SHA256).Hash.ToLowerInvariant()
        [IO.File]::WriteAllText("$delta.sha256", "$digest  $([IO.Path]::GetFileName($delta))`n")
    }
    if ($Installer) {
        # The ZIP stays the in-app updater asset; the setup.exe is the download for people.
        & (Join-Path $PSScriptRoot 'Build-Installer.ps1') -Version $Version -PackageRoot $packageRoot -OutputDirectory $OutputDirectory -Signing $signing
        $assets.Add("$packageRoot-setup.exe")
    }
    if ($PublicRelease) {
        $dest = "$packageRoot-release"
        & (Join-Path $PSScriptRoot 'New-ReleaseInventory.ps1') -Version $Version -Assets $assets.ToArray() -Directory $dest -CertificateThumbprint $CertificateThumbprint -ExpectedInputSha256 $source.inputSha256
        & (Join-Path $PSScriptRoot 'Test-ReleaseInventory.ps1') -Directory $dest -ExpectedThumbprint $CertificateThumbprint
    }
} finally { Pop-Location }

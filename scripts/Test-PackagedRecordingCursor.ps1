#Requires -Version 7.0
param(
    [Parameter(Mandatory)][string]$Executable,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [ValidateRange(8, 64)][int]$ColdSessions = 64
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$repo = Split-Path -Parent $PSScriptRoot
$candidate = (Resolve-Path -LiteralPath $Executable).Path
if ([IO.Path]::GetFileName($candidate) -ne 'SnapFusion.exe') { throw 'Expected packaged SnapFusion.exe.' }
$package = Split-Path -Parent $candidate
$recorder = Join-Path $package 'recorder'
$recordingDll = Join-Path $recorder 'SnapFusion.Recording.dll'
foreach ($required in @((Join-Path $recorder 'SnapFusion.Recording.Worker.exe'), $recordingDll)) {
    if (-not (Test-Path -LiteralPath $required -PathType Leaf)) { throw "Packaged recorder component missing: $required" }
}
$output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
if (Test-Path -LiteralPath $output) { throw 'Use fresh evidence.' }
if ($output.StartsWith($package.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase) -or
    $package.StartsWith($output.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)) { throw 'Package and evidence must not contain one another.' }
if (Get-Process -Name SnapFusion,SnapFusion.Worker,SnapFusion.Recording.Worker,testhost -ErrorAction SilentlyContinue) { throw 'Close existing application and other native tests first.' }
$testSource = Join-Path $repo 'tests/SnapFusion.Tests.Integration/bin/Release/net10.0-windows'
$testName = 'SnapFusion.Tests.Integration.dll'
if (-not (Test-Path -LiteralPath (Join-Path $testSource $testName))) { throw 'Build the final integration tests first.' }

function Get-FileSnapshot([string]$Root) {
    @(Get-ChildItem -LiteralPath $Root -Force -Recurse -File | Sort-Object FullName | ForEach-Object {
        [pscustomobject]@{ path = [IO.Path]::GetRelativePath($Root, $_.FullName); sha256 = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash }
    })
}
function Write-FileSnapshot([object[]]$Snapshot, [string]$Path) {
    ConvertTo-Json -InputObject @($Snapshot) -Depth 4 | Set-Content -LiteralPath $Path -Encoding utf8
}
function Read-TestResult([string]$Path, [hashtable]$RequiredMethods) {
    if (-not (Test-Path -LiteralPath $Path)) { return [pscustomobject]@{ passed=$false; total=0; passedTests=0; cases=@(); failure='Missing TRX' } }
    [xml]$trx = Get-Content -LiteralPath $Path -Raw
    $counts = $trx.TestRun.ResultSummary.Counters
    $cases = @($trx.TestRun.Results.UnitTestResult | ForEach-Object { [pscustomobject]@{ name=[string]$_.testName; outcome=[string]$_.outcome } })
    $valid = [int]$counts.total -eq 3 -and [int]$counts.passed -eq 3 -and $cases.Count -eq 3 -and
        @($cases | Where-Object outcome -ne 'Passed').Count -eq 0
    foreach ($method in $RequiredMethods.Keys) {
        if (@($cases | Where-Object { $_.name.Contains($method, [StringComparison]::Ordinal) }).Count -ne $RequiredMethods[$method]) { $valid = $false }
    }
    [pscustomobject]@{ passed=$valid; total=[int]$counts.total; passedTests=[int]$counts.passed; cases=$cases; failure=$null }
}

[void][IO.Directory]::CreateDirectory($output)
$packageBefore = @(Get-FileSnapshot $package)
Write-FileSnapshot $packageBefore (Join-Path $output 'package-files-before.json')
$candidateHash = ($packageBefore | Where-Object path -eq 'SnapFusion.exe').sha256
$recordingHash = (Get-FileHash -LiteralPath $recordingDll -Algorithm SHA256).Hash
$bundle = Join-Path $output 'test-host'
$aniBundle = Join-Path $output 'ani-host'
foreach ($destination in @($bundle, $aniBundle)) {
    [void][IO.Directory]::CreateDirectory($destination)
    foreach ($entry in Get-ChildItem -LiteralPath $testSource -Force) {
        if ($entry.Name -ne 'recorder') { Copy-Item -LiteralPath $entry.FullName -Destination $destination -Recurse }
    }
    Copy-Item -LiteralPath $recorder -Destination (Join-Path $destination 'recorder') -Recurse
}
# Preserve the worker protocol host. Direct ANI tests use a second host whose root
# Recording DLL is the exact candidate worker dependency. Its current managed
# dependency closure is framework-only; the runtime helper rejects any new
# non-framework reference until that package dependency is explicitly included.
Copy-Item -LiteralPath $recordingDll -Destination (Join-Path $aniBundle 'SnapFusion.Recording.dll') -Force
$managedManifest = @([pscustomobject]@{
    packagePath='recorder/SnapFusion.Recording.dll'; hostPath='SnapFusion.Recording.dll'; sha256=$recordingHash
    dependencyScope='Framework-only managed references; runtime helper rejects unmanifested non-framework dependencies.'
})
Write-FileSnapshot $managedManifest (Join-Path $output 'packaged-managed-files.json')
if ((Get-FileHash -LiteralPath (Join-Path $aniBundle 'SnapFusion.Recording.dll')).Hash -ne $recordingHash) { throw 'ANI host does not contain the packaged Recording DLL.' }
$manifest = @(Get-FileSnapshot $recorder)
foreach ($destination in @($bundle, $aniBundle)) {
    foreach ($item in $manifest) {
        if ((Get-FileHash -LiteralPath (Join-Path $destination "recorder/$($item.path)")).Hash -ne $item.sha256) { throw 'Copied package recorder differs.' }
    }
}
Write-FileSnapshot $manifest (Join-Path $output 'packaged-recorder-files.json')
$workerBefore = @(Get-FileSnapshot $bundle)
$aniBefore = @(Get-FileSnapshot $aniBundle)
Write-FileSnapshot $workerBefore (Join-Path $output 'test-host-files-before.json')
Write-FileSnapshot $aniBefore (Join-Path $output 'ani-host-files-before.json')
$testHostHash = (Get-FileHash -LiteralPath (Join-Path $bundle $testName)).Hash
$aniTestHostHash = (Get-FileHash -LiteralPath (Join-Path $aniBundle $testName)).Hash
$filter = 'FullyQualifiedName~WindowRecordingColdWorkerSessionsKeepTheirFirstCursorPng|FullyQualifiedName~CursorOptionChangesOnlyCursorPixelsInActualRecording'
$aniFilter = 'FullyQualifiedName~WindowCursorCompositionMatchesNativeAnimationGeometry'
$environmentNames = @('DOTNET_ROOT', 'DOTNET_ROOT_X64', 'DOTNET_CLI_HOME', 'SNAPFUSION_WINDOW_CURSOR_COLD_SESSIONS',
    'SNAPFUSION_WINDOW_CURSOR_COLD_EVIDENCE', 'SNAPFUSION_CURSOR_EVIDENCE', 'SNAPFUSION_WINDOW_CURSOR_COMPOSITION_EVIDENCE',
    'SNAPFUSION_PACKAGED_RECORDING_PATH', 'SNAPFUSION_PACKAGED_RECORDING_SHA256')
$savedEnvironment = @{}
foreach ($name in $environmentNames) { $savedEnvironment[$name] = [Environment]::GetEnvironmentVariable($name, 'Process') }
$code = -1; $aniCode = -1; $runFailure = $null
$integrityErrors = [Collections.Generic.List[string]]::new()
try {
    $env:DOTNET_ROOT = Join-Path $repo '.tools/dotnet'
    $env:DOTNET_ROOT_X64 = $env:DOTNET_ROOT
    $env:DOTNET_CLI_HOME = Join-Path $repo '.tools/dotnet-home'
    $env:SNAPFUSION_WINDOW_CURSOR_COLD_SESSIONS = [string]$ColdSessions
    $env:SNAPFUSION_WINDOW_CURSOR_COLD_EVIDENCE = Join-Path $output 'first-frames'
    $env:SNAPFUSION_CURSOR_EVIDENCE = Join-Path $output 'exports'
    $env:SNAPFUSION_PACKAGED_RECORDING_PATH = $null
    $env:SNAPFUSION_PACKAGED_RECORDING_SHA256 = $null
    & (Join-Path $env:DOTNET_ROOT 'dotnet.exe') vstest (Join-Path $bundle $testName) "/TestCaseFilter:$filter" '/Logger:trx;LogFileName=package-cursor.trx' "/ResultsDirectory:$(Join-Path $output 'tests')" *> (Join-Path $output 'test.log')
    $code = $LASTEXITCODE
    $env:SNAPFUSION_WINDOW_CURSOR_COMPOSITION_EVIDENCE = Join-Path $output 'ani-geometry'
    $env:SNAPFUSION_PACKAGED_RECORDING_PATH = Join-Path $aniBundle 'SnapFusion.Recording.dll'
    $env:SNAPFUSION_PACKAGED_RECORDING_SHA256 = $recordingHash
    & (Join-Path $env:DOTNET_ROOT 'dotnet.exe') vstest (Join-Path $aniBundle $testName) "/TestCaseFilter:$aniFilter" '/Logger:trx;LogFileName=package-ani.trx' "/ResultsDirectory:$(Join-Path $output 'ani-tests')" *> (Join-Path $output 'ani-test.log')
    $aniCode = $LASTEXITCODE
} catch {
    $runFailure = $_.ToString()
} finally {
    foreach ($name in $environmentNames) { [Environment]::SetEnvironmentVariable($name, $savedEnvironment[$name], 'Process') }
    foreach ($target in @(
        @{ root=$package; before=$packageBefore; name='package' },
        @{ root=$bundle; before=$workerBefore; name='test-host' },
        @{ root=$aniBundle; before=$aniBefore; name='ani-host' }
    )) {
        try {
            $after = @(Get-FileSnapshot $target.root)
            Write-FileSnapshot $after (Join-Path $output "$($target.name)-files-after.json")
            if ((ConvertTo-Json -InputObject @($target.before) -Compress) -cne (ConvertTo-Json -InputObject $after -Compress)) {
                $integrityErrors.Add("$($target.name) file list or SHA256 changed during verification.")
            }
        } catch { $integrityErrors.Add("$($target.name) integrity verification failed: $($_.Exception.Message)") }
    }
}
$workerResult = Read-TestResult (Join-Path $output 'tests/package-cursor.trx') @{
    WindowRecordingColdWorkerSessionsKeepTheirFirstCursorPng=1; CursorOptionChangesOnlyCursorPixelsInActualRecording=2
}
$aniResult = Read-TestResult (Join-Path $output 'ani-tests/package-ani.trx') @{ WindowCursorCompositionMatchesNativeAnimationGeometry=3 }
$frames = $null
if (Test-Path -LiteralPath (Join-Path $output 'first-frames/first-frames.json')) {
    $frames = Get-Content -LiteralPath (Join-Path $output 'first-frames/first-frames.json') -Raw | ConvertFrom-Json
}
$frameArtifactsVerified = $null -ne $frames -and @($frames.observations).Count -eq $ColdSessions
foreach ($frame in @($frames.observations)) {
    if (-not $frame.Png -or [IO.Path]::GetFileName([string]$frame.Png) -cne [string]$frame.Png -or
        $frame.TimestampTicks -ne 0 -or $frame.Width -ne 320 -or $frame.Height -ne 200 -or
        $frame.CursorPixels -lt 16 -or $frame.CursorPixels -gt 4096) { $frameArtifactsVerified = $false; break }
    $framePath = Join-Path (Join-Path $output 'first-frames') $frame.Png
    if (-not (Test-Path -LiteralPath $framePath) -or (Get-FileHash -LiteralPath $framePath).Hash -ne $frame.Sha256) { $frameArtifactsVerified = $false; break }
}
$aniDetails = [Collections.Generic.List[object]]::new()
$geometryRoot = Join-Path $output 'ani-geometry'
$geometryFiles = if (Test-Path -LiteralPath $geometryRoot) { @(Get-ChildItem -LiteralPath $geometryRoot -Recurse -Filter 'geometry.json' -File) } else { @() }
$geometryVerified = $geometryFiles.Count -eq 3
$expectedTypes = @('SnapFusion.Recording.Capture.WindowCursorCapture', 'SnapFusion.Recording.Capture.WgcCapture',
    'SnapFusion.Recording.Capture.NativeCursorRaster', 'SnapFusion.Recording.Capture.AnimatedCursorFrames')
foreach ($file in $geometryFiles) {
    $detail = [ordered]@{ path=[IO.Path]::GetRelativePath($output, $file.FullName); passed=$false; case=$null; identity=$null; failure=$null }
    try {
        $geometry = Get-Content -LiteralPath $file.FullName -Raw | ConvertFrom-Json
        $detail.case = "$($geometry.differentDimensions):$($geometry.changingBackground)"
        if ($geometry.failure -or @($geometry.mismatches).Count -ne 0) { throw 'Geometry pixel assertions failed.' }
        $observations = @($geometry.observations)
        for ($session = 0; $session -lt 4; $session++) {
            $prefix = 'session-{0:D2}' -f $session
            $sessionFrames = @($observations | Where-Object { $_.phase.StartsWith($prefix, [StringComparison]::Ordinal) })
            if (@($sessionFrames | Where-Object phase -eq "$prefix-first").Count -ne 1 -or
                @($sessionFrames.animation | Sort-Object -Unique).Count -ne 2 -or
                @($sessionFrames | Where-Object { $_.handoff -or $_.animation -notin @(0,1) }).Count -ne 0) { throw 'Geometry omitted a cold first frame, animation phase or software composition.' }
        }
        if ($geometry.changingBackground -and @($geometry.observedMarkers).Count -lt 3) { throw 'Dynamic geometry omitted actual background changes.' }
        foreach ($observation in $observations) {
            if (-not $observation.filename -or [IO.Path]::GetFileName([string]$observation.filename) -cne [string]$observation.filename -or
                -not (Test-Path -LiteralPath (Join-Path $file.DirectoryName $observation.filename) -PathType Leaf)) { throw 'Missing or invalid geometry PNG artifact.' }
        }
        $identity = Get-Content -LiteralPath (Join-Path $file.DirectoryName 'loaded-assembly.json') -Raw | ConvertFrom-Json
        $detail.identity = $identity
        if (-not $identity.passed -or $identity.failure -or $identity.assemblyLocation -ine (Join-Path $aniBundle 'SnapFusion.Recording.dll') -or
            $identity.assemblySha256 -ine $recordingHash -or $identity.expectedSha256 -ine $recordingHash -or
            $identity.testAssemblyLocation -ine (Join-Path $aniBundle $testName) -or $identity.testAssemblySha256 -ine $aniTestHostHash) { throw 'Actual loaded assembly identity does not match the packaged managed manifest.' }
        $mvid = [Guid]::Empty
        if (-not [Guid]::TryParse([string]$identity.moduleVersionId, [ref]$mvid) -or $mvid -eq [Guid]::Empty -or @($identity.types).Count -ne 4) { throw 'Missing module identity or cursor implementation types.' }
        foreach ($type in $expectedTypes) {
            $matches = @($identity.types | Where-Object type -eq $type)
            if ($matches.Count -ne 1 -or -not $matches[0].sameAssembly -or $matches[0].assemblyLocation -ine $identity.assemblyLocation -or
                $matches[0].assemblySha256 -ine $recordingHash -or $matches[0].moduleVersionId -ne $identity.moduleVersionId) { throw 'Cursor implementation types did not share the verified package assembly.' }
        }
        $detail.passed = $true
    } catch { $detail.failure = $_.Exception.Message; $geometryVerified = $false }
    $aniDetails.Add([pscustomobject]$detail)
}
$caseNames = @($aniDetails.case | Sort-Object)
if ((ConvertTo-Json -InputObject $caseNames -Compress) -cne (ConvertTo-Json -InputObject @('False:False','False:True','True:False') -Compress)) { $geometryVerified = $false }
if (Test-Path -LiteralPath $geometryRoot) { Write-FileSnapshot @(Get-FileSnapshot $geometryRoot) (Join-Path $output 'ani-artifact-files.json') }
ConvertTo-Json -InputObject @($aniDetails.ToArray()) -Depth 12 | Set-Content -LiteralPath (Join-Path $output 'ani-verification.json') -Encoding utf8
$passed = -not $runFailure -and $integrityErrors.Count -eq 0 -and $code -eq 0 -and $aniCode -eq 0 -and
    $workerResult.passed -and $aniResult.passed -and $geometryVerified -and
    $frames.requestedSessions -eq $ColdSessions -and $frames.completedSessions -eq $ColdSessions -and
    $frames.stage -eq 'passed' -and -not $frames.failure -and $frameArtifactsVerified
[ordered]@{
    passed=$passed; exitCode=$code; tests=$workerResult.total; passedTests=$workerResult.passedTests
    aniExitCode=$aniCode; aniTests=$aniResult.total; aniPassedTests=$aniResult.passedTests; totalRequiredTests=6
    workerResults=$workerResult; aniResults=$aniResult; geometryVerified=$geometryVerified
    requestedColdSessions=$ColdSessions; coldSessions=$frames.completedSessions; recorderFilesVerified=$manifest.Count
    firstFrameArtifactsVerified=$frameArtifactsVerified; packageFilesVerified=$packageBefore.Count
    workerHostFilesVerified=$workerBefore.Count; aniHostFilesVerified=$aniBefore.Count
    integrityErrors=$integrityErrors.ToArray(); runFailure=$runFailure
    packageExecutable=$candidate; packageExecutableSha256=$candidateHash; packagedRecordingSha256=$recordingHash
    testHostSha256=$testHostHash; aniTestHostSha256=$aniTestHostHash
    scope="Actual packaged recorder bytes in an isolated protocol host: $ColdSessions-session first PNG plus window/region PNG, GIF and MP4 assertions. A separate ANI host loads the exact packaged Recording DLL, proves four implementation types' runtime assembly identity, and runs three geometry cases including changing background. All package files and both prepopulated test hosts are SHA256/file-list checked before and after. Fixture/test framework remains the recorded harness; this is not ordinary App UI or other-hardware coverage."
} | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $output 'report.json') -Encoding utf8
foreach ($log in @('test.log','ani-test.log')) { if (Test-Path -LiteralPath (Join-Path $output $log)) { Get-Content -LiteralPath (Join-Path $output $log) -Tail 12 } }
if (-not $passed) { throw 'Packaged cursor acceptance failed, changed input bytes or omitted required cases.' }

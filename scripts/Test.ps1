param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',
    [switch]$UnitOnly,
    [switch]$NoBuild
)

$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$env:DOTNET_CLI_HOME = Join-Path $projectRoot '.tools/dotnet-home'
$env:DOTNET_ROOT = Join-Path $projectRoot '.tools/dotnet'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:VSTEST_TELEMETRY_OPTEDIN = '0'
$env:TESTINGPLATFORM_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
$dotnetExe = Join-Path $env:DOTNET_ROOT 'dotnet.exe'
if (-not (Test-Path -LiteralPath $dotnetExe)) { throw 'Run scripts/Bootstrap.ps1 first.' }

$testProjects = @('SnapFusion.Tests.Unit')
if (-not $UnitOnly) { $testProjects += 'SnapFusion.Tests.Integration' }

Push-Location $projectRoot
try {
    foreach ($testProject in $testProjects) {
        $testArguments = @(
            'test', "tests/$testProject/$testProject.csproj",
            '--configuration', $Configuration,
            '--logger', "trx;LogFileName=$testProject.trx",
            '--results-directory', 'artifacts/test-results'
        )
        if ($NoBuild) { $testArguments += '--no-build' }
        $testArguments += @('--', 'RunConfiguration.MaxCpuCount=1', 'RunConfiguration.TreatNoTestsAsError=true')
        & $dotnetExe @testArguments
        if ($LASTEXITCODE -ne 0) { throw "$testProject failed with exit code $LASTEXITCODE." }
    }
} finally {
    Pop-Location
}

param(
    [Parameter(Mandatory = $true)][string]$Executable,
    [Parameter(Mandatory = $true)][string]$OutputDirectory,
    [switch]$NoBuild,
    [switch]$SimulateCrash,
    [switch]$PinRecovery,
    [switch]$FileOutput,
    [switch]$PinTopmost,
    [switch]$PinOpacity
)
$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$env:DOTNET_ROOT = Join-Path $repoRoot '.tools/dotnet'
$env:DOTNET_CLI_HOME = Join-Path $repoRoot '.tools/dotnet-home'
$candidatePath = (Resolve-Path -LiteralPath $Executable).Path
$resultPath = [System.IO.Path]::GetFullPath($OutputDirectory, (Get-Location).ProviderPath)
if ((Test-Path -LiteralPath $resultPath) -and (Get-ChildItem -LiteralPath $resultPath -Force | Select-Object -First 1)) {
    throw 'The output directory must be empty; earlier evidence will not be overwritten.'
}
if (-not $NoBuild) {
    & (Join-Path $env:DOTNET_ROOT 'dotnet.exe') build (Join-Path $repoRoot 'tests/SnapFusion.StartupProbe/SnapFusion.StartupProbe.csproj') -c Release -m:1 -nr:false
    if ($LASTEXITCODE -ne 0) { throw "Startup probe build failed: $LASTEXITCODE" }
}
$probePath = Join-Path $repoRoot 'tests/SnapFusion.StartupProbe/bin/Release/net10.0-windows/SnapFusion.StartupProbe.exe'
$start = [System.Diagnostics.ProcessStartInfo]::new($probePath)
$start.UseShellExecute = $false
$start.CreateNoWindow = $true
$start.WindowStyle = [System.Diagnostics.ProcessWindowStyle]::Hidden
$start.RedirectStandardOutput = $true
$start.RedirectStandardError = $true
$start.ArgumentList.Add($candidatePath)
$start.ArgumentList.Add($resultPath)
if ($SimulateCrash) { $start.ArgumentList.Add('--simulate-crash') }
if ($PinRecovery) { $start.ArgumentList.Add('--pin-recovery') }
if ($FileOutput) { $start.ArgumentList.Add('--file-output') }
if ($PinTopmost) { $start.ArgumentList.Add('--pin-topmost') }
if ($PinOpacity) { $start.ArgumentList.Add('--pin-opacity') }
[System.IO.Directory]::CreateDirectory($resultPath) | Out-Null
$probe = [System.Diagnostics.Process]::Start($start)
try {
    $timedOut = -not $probe.WaitForExit(110000)
    if ($timedOut) { $probe.Kill($true); $probe.WaitForExit() }
    $probe.StandardOutput.ReadToEnd() | Set-Content -LiteralPath (Join-Path $resultPath 'helper.stdout.log')
    $probe.StandardError.ReadToEnd() | Set-Content -LiteralPath (Join-Path $resultPath 'helper.stderr.log')
    [pscustomobject]@{ pid = $probe.Id; exitCode = $probe.ExitCode; timedOut = $timedOut; finishedUtc = [DateTimeOffset]::UtcNow.ToString('o') } |
        ConvertTo-Json | Set-Content -LiteralPath (Join-Path $resultPath 'process.json')
    if ($timedOut -or $probe.ExitCode -ne 0) { throw "Normal startup probe failed: exit=$($probe.ExitCode), timeout=$timedOut. See $resultPath" }
    Get-Content -LiteralPath (Join-Path $resultPath 'report.json') -Raw
}
finally { $probe.Dispose() }

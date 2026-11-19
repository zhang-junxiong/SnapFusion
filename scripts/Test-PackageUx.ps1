param([Parameter(Mandatory)][string]$Executable, [Parameter(Mandatory)][string]$OutputRoot)
$ErrorActionPreference = 'Stop'
$candidate = (Resolve-Path -LiteralPath $Executable).Path
$output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputRoot)
if (Test-Path -LiteralPath $output) { throw 'Use a new evidence directory.' }
New-Item -ItemType Directory -Path $output | Out-Null
$results = @()
foreach ($mode in @('visual', 'latency')) {
    $directory = Join-Path $output $mode
    $start = [Diagnostics.ProcessStartInfo]::new($candidate)
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.WindowStyle = [Diagnostics.ProcessWindowStyle]::Hidden
    $start.ArgumentList.Add($(if ($mode -eq 'visual') { '--inline-ux-probe' } else { '--inline-ux-latency' }))
    $start.ArgumentList.Add($directory)
    $process = [Diagnostics.Process]::Start($start)
    try {
        if (-not $process.WaitForExit(120000)) { throw "Owned $mode probe timed out." }
        $reportPath = Join-Path $directory 'report.json'
        $report = Get-Content -LiteralPath $reportPath -Raw | ConvertFrom-Json
        $results += [pscustomobject]@{
            Mode=$mode; ExitCode=$process.ExitCode; Passed=$report.passed
            P50=$report.p50Ms; P95=$report.p95Ms; Samples=@($report.samples).Count
            Shots=@($report.shots).Count; Checks=@($report.checks.PSObject.Properties).Count
            Failure=$report.failure; Report=$reportPath
        }
        $results | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $output 'summary.json')
        $results[-1] | ConvertTo-Json
        if ($process.ExitCode -ne 0 -or -not $report.passed) { throw "Owned $mode probe failed; evidence retained." }
    }
    finally {
        if (-not $process.HasExited) { $process.Kill($true); [void]$process.WaitForExit(5000) }
        $process.Dispose()
    }
}

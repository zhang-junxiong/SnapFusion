param(
    [Parameter(Mandatory)][string]$OutputDirectory,
    [string]$Executable = 'src/SnapFusion.App/bin/Release/net10.0-windows/SnapFusion.exe'
)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
Push-Location $projectRoot
try {
    $outputRoot = [IO.Path]::GetFullPath($OutputDirectory)
    if (Test-Path -LiteralPath $outputRoot) { throw 'Choose a new measurement directory; existing evidence is not overwritten.' }
    $app = (Resolve-Path -LiteralPath $Executable).Path
    $env:DOTNET_ROOT = Join-Path $projectRoot '.tools/dotnet'
    New-Item -ItemType Directory -Path $outputRoot | Out-Null
    foreach ($size in @(@(1920,1080),@(3840,2160),@(8000,4000))) {
        $destination = Join-Path $outputRoot "$($size[0])x$($size[1])"
        $info = [Diagnostics.ProcessStartInfo]::new($app)
        $info.UseShellExecute = $false; $info.CreateNoWindow = $true
        $info.WindowStyle = [Diagnostics.ProcessWindowStyle]::Hidden
        foreach ($argument in @('--privacy-perf',$destination,"$($size[0])","$($size[1])")) { $info.ArgumentList.Add($argument) }
        $process = [Diagnostics.Process]::Start($info)
        try {
            if (-not $process.WaitForExit(45000)) { $process.Kill($true); throw 'Owned rendering profile exceeded 45 seconds.' }
            if ($process.ExitCode -ne 0) { throw "Owned rendering profile failed: $($process.ExitCode), $destination" }
            $report = Get-Content -LiteralPath (Join-Path $destination 'report.json') -Raw | ConvertFrom-Json
            if ($report.failure -or $report.samples.Count -ne 3) { throw 'Incomplete rendering profile.' }
            [pscustomobject]@{ Size="$($size[0])x$($size[1])"; PeakPrivateMiB=[math]::Round($report.peakPrivateBytes/1MB,1); RenderMs=($report.samples.RenderMs -join ', ') }
        } finally { $process.Dispose() }
    }
} finally { Pop-Location }

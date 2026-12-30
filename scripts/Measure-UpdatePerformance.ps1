[CmdletBinding()]
param(
    [string]$Executable,
    [string]$OutputDirectory,
    [switch]$ComponentsOnly,
    [switch]$IncludeSession
)
$ErrorActionPreference = 'Stop'
if (-not $Executable) { $Executable = Join-Path $PSScriptRoot 'SnapFusion.exe' }
$exe = (Resolve-Path -LiteralPath $Executable).Path
if (-not $OutputDirectory) {
    $OutputDirectory = Join-Path ([IO.Path]::GetTempPath()) ('SnapFusion-Perf-' + [guid]::NewGuid().ToString('N'))
}
$root = [IO.Path]::GetFullPath($OutputDirectory)
if ((Test-Path -LiteralPath $root) -and @(Get-ChildItem -Force -LiteralPath $root).Count -gt 0) {
    throw '请指定新目录或空目录。'
}
[void][IO.Directory]::CreateDirectory($root)
# Some old builds treat an unknown switch as a normal application launch.
$assembly = Join-Path (Split-Path -Parent $exe) 'SnapFusion.dll'
$bytes = [IO.File]::ReadAllBytes($assembly)
$even = [Text.Encoding]::Unicode.GetString($bytes)
$odd = [Text.Encoding]::Unicode.GetString($bytes, 1, $bytes.Length - 1)
$steps = @(
    @{ Name='display'; Switch='--display-conversion'; Timeout=120 },
    @{ Name='clipboard'; Switch='--clipboard-warm'; Timeout=300 }
)
if ($IncludeSession) {
    $steps = @(@{ Name='session'; Switch='--session-perf'; Timeout=80 }, @{ Name='memory'; Switch='--capture-path'; Timeout=180 }) + $steps
}
if (-not $ComponentsOnly) {
    $steps += @{ Name='desktop'; Switch='--desktop-warm'; Timeout=390 }
}
$records = foreach ($step in $steps) {
    $dir = Join-Path $root $step.Name
    [void][IO.Directory]::CreateDirectory($dir)
    $report = Join-Path $dir 'report.json'
    if (-not ($even.Contains($step.Switch) -or $odd.Contains($step.Switch))) {
        [pscustomobject]@{ Stage=$step.Name; ExitCode=$null; Status='此版本无此诊断入口'; P50ms=$null; P95ms=$null }
        continue
    }
    $arg = if ($step.Name -eq 'clipboard') { $report } else { $dir }
    $launch = @{ FilePath=$exe; ArgumentList=($step.Switch + ' "' + $arg + '"'); PassThru=$true }
    if ($step.Name -eq 'desktop') {
        Write-Host '单屏测试：光标放蓝区。按 Ctrl+Shift+F11，待选区消失后重复，共 31 轮。'
    } else { $launch.WindowStyle = 'Hidden' }
    $proc = Start-Process @launch
    try {
        if (-not $proc.WaitForExit($step.Timeout * 1000)) {
            $proc.Kill()
            [pscustomobject]@{ Stage=$step.Name; ExitCode=$null; Status='超时'; P50ms=$null; P95ms=$null }
            continue
        }
        $code = $proc.ExitCode
        if (-not (Test-Path -LiteralPath $report)) {
            [pscustomobject]@{ Stage=$step.Name; ExitCode=$code; Status='未生成报告'; P50ms=$null; P95ms=$null }
            continue
        }
        $r = Get-Content -Raw -Encoding UTF8 -LiteralPath $report | ConvertFrom-Json
        if ($step.Name -eq 'session') {
            [pscustomobject]@{ Stage='session'; ExitCode=$code; Status="Cold ms $($r.firstFrameMs) / OCR ms $($r.ocrMs) / peak private bytes $($r.peakCombinedPrivate)"; P50ms=$null; P95ms=$null }
        } elseif ($step.Name -eq 'memory') {
            [pscustomobject]@{ Stage='memory'; ExitCode=$code; Status="Samples $($r.memory.Count) / within 200 ms $($r.measuredButtonPathWithin200Ms)"; P50ms=$r.triggerToOverlayP50Ms; P95ms=$r.triggerToOverlayP95Ms }
        } elseif ($step.Name -eq 'desktop') {
            [pscustomobject]@{ Stage='desktop'; ExitCode=$code; Status=$r.status; P50ms=$r.warmP50Ms; P95ms=$r.warmP95Ms }
        } elseif ($step.Name -eq 'display') {
            foreach ($entry in $r.measurements) {
                foreach ($variant in 'scan','known') {
                    [pscustomobject]@{ Stage="display-$($entry.width)x$($entry.height)-$variant"; ExitCode=$code;
                        Status="RGB=$($entry.pixelsMatched) alpha=$($r.alphaPreserved)";
                        P50ms=$entry.(${variant}+'P50Ms'); P95ms=$entry.(${variant}+'P95Ms') }
                }
            }
        } elseif ($r.passed) {
            foreach ($entry in $r.measurements) {
                [pscustomobject]@{ Stage="clipboard-$($entry.width)x$($entry.height)"; ExitCode=$code; Status='外部读取通过'; P50ms=$entry.p50Ms; P95ms=$entry.p95Ms }
            }
        } else {
            [pscustomobject]@{ Stage='clipboard'; ExitCode=$code; Status="$($r.failureStage) / $($r.failureType) / $($r.nativeError)"; P50ms=$null; P95ms=$null }
        }
    } finally { $proc.Dispose() }
}
$records | Format-Table -AutoSize | Out-Host
$records | Export-Csv -NoTypeInformation -Encoding UTF8 -LiteralPath (Join-Path $root 'summary.csv')
Write-Host "原始记录与汇总：$root"
if (@($records | Where-Object { $null -eq $_.ExitCode -or $_.ExitCode -ne 0 }).Count) { exit 1 }

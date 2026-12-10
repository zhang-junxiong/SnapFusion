[CmdletBinding()]
param(
    [string]$Executable,
    [ValidateRange(1,10)][int]$Trials=3,
    [string]$OutputDirectory
)
$ErrorActionPreference='Stop'
if (-not $Executable) {
    $Executable=Join-Path $PSScriptRoot 'SnapFusion.exe'
    if (-not (Test-Path -LiteralPath $Executable -PathType Leaf)) {
        throw '请指定便携包中的程序，例如：.\Measure-DesktopCapture.ps1 -Executable D:\SnapFusion\SnapFusion.exe'
    }
}
$exe=(Resolve-Path -LiteralPath $Executable).Path
if (-not $OutputDirectory) { $OutputDirectory=Join-Path ([IO.Path]::GetTempPath()) ('SnapFusion-Timing-'+[guid]::NewGuid().ToString('N')) }
$root=[IO.Path]::GetFullPath($OutputDirectory)
if (Test-Path -LiteralPath $root) { if ((Get-ChildItem -LiteralPath $root -Force | Measure-Object).Count -ne 0) { throw '请指定新的或空的结果目录。' } }
[void][IO.Directory]::CreateDirectory($root)
Write-Host "结果目录：$root"
Write-Host '仅在单屏 Windows 测试桌面使用；显示两个色块，不保存截图。每轮需亲自操作。'
$results=@()
for ($i=1; $i -le $Trials; $i++) {
    $trial=Join-Path $root ('trial-{0:D2}' -f $i)
    Write-Host "第 $i/$Trials 轮：看到蓝色窗口后，将鼠标放在蓝色部分并按 Ctrl+Shift+F11。"
    $process=Start-Process -FilePath $exe -ArgumentList ('--desktop-timing "'+$trial+'"') -PassThru
    $process.WaitForExit()
    $path=Join-Path $trial 'report.json'
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { throw "程序未生成本次报告（退出码 $($process.ExitCode)）。请使用支持 --desktop-timing 的新版 SnapFusion。" }
    $r=Get-Content -LiteralPath $path -Encoding UTF8 -Raw | ConvertFrom-Json
    Write-Host $r.status
    $results += [pscustomobject]@{Trial=$i;Status=$r.status;HotkeyToVisibleMs=$r.hotkeyDispatchToVisibleSelectionMs;ReleaseToVisibleMoveReadyMs=$r.selectionMouseUpDispatchToVisibleAndHitTestableMoveMs;LongestDragPreviewGapMs=$r.longestChangedDragPreviewIntervalMs;ChangedSamples=$r.changedDragPreviewSamples}
    if ($process.ExitCode -ne 0) { break }
}
$results | Format-Table -AutoSize | Out-Host
$complete=@($results | Where-Object {$_.Status -eq '完成'})
if ($complete.Count -gt 0) {
    $summary=[ordered]@{ValidTrials=$complete.Count;RequestedTrials=$Trials}
    foreach ($metric in @('HotkeyToVisibleMs','ReleaseToVisibleMoveReadyMs','LongestDragPreviewGapMs')) {
        [double[]]$values=@($complete | ForEach-Object {$_.$metric} | Sort-Object)
        $mid=[int][Math]::Floor($values.Count / 2)
        $median=if ($values.Count % 2) {$values[$mid]} else {($values[$mid-1]+$values[$mid])/2}
        $summary[('Median'+$metric)]=[Math]::Round($median,2)
    }
    [pscustomobject]$summary | Format-List | Out-Host
    [pscustomobject]$summary | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $root 'summary.json') -Encoding UTF8
}
$results | Export-Csv -NoTypeInformation -Encoding UTF8 -LiteralPath (Join-Path $root 'trials.csv')
Write-Host "原始 JSON 和汇总 CSV：$root。间隔指拖动时 WPF 预览位置变化；不等同于显示器物理帧。"
if ($results.Count -ne $Trials -or @($results | Where-Object {$_.Status -ne '完成'}).Count) { exit 1 }


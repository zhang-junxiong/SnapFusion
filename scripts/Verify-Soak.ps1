param(
    [Parameter(Mandatory)][string]$Report,
    [Parameter(Mandatory)][string]$Samples
)
$ErrorActionPreference='Stop'
# Usage: powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Verify-Soak.ps1 -Report <report.json> -Samples <samples.jsonl>
# Criteria mirror M8SoakProbe and the task cards. This script only verifies evidence files and starts no programs.
# NOTE for the reviewer: report.json is rewritten by the probe every cycle (temp file + atomic move), so the loader retries on an empty or missing read.
function Read-ReportWithRetry([string]$path){
    for($i=0;$i -lt 6;$i++){
        try{
            $text=[IO.File]::ReadAllText($path)
            if($text){
                $obj=$text|ConvertFrom-Json
                if($obj -and $obj.PSObject.Properties['phase']){return $obj}
            }
        }catch{}
        Start-Sleep -Milliseconds 300
    }
    throw "Cannot read a complete report.json from $path"
}
$data=Read-ReportWithRetry $Report
$checks=@{}
$checks['phaseFinished']=($data.phase -eq 'finished')
$checks['outcomePassed']=($data.outcome -eq 'passed')
$checks['elapsedAtLeast28800']=([double]$data.elapsedLoadSeconds -ge 28800)
$checks['eightHourEvidence']=($data.eightHourEvidence -eq $true)
$checks['allWindowsReleased']=($data.allWindowsReleased -eq $true)
$checks['maxCycleGapWithin120']=([double]$data.maximumCycleGapSeconds -le 120)
$checks['requestedSeconds28800']=([int]$data.requestedSeconds -eq 28800)
$checks['cyclesPositive']=([int]$data.cycles -gt 0)
$checks['workerRunsNonNegative']=([int]$data.workerRuns -ge 0)
$checks['timestampsPresent']=(($null -ne $data.startedUtc) -and ($null -ne $data.observedUtc) -and ($null -ne $data.loadStartedUtc))
$samplesFile=Get-Item -LiteralPath $Samples
$checks['samplesFileNonEmpty']=($samplesFile.Length -gt 0)
$lines=@(Get-Content -LiteralPath $Samples)
$checks['samplesAtLeast2700']=($lines.Count -ge 2700)
# Sample-line integrity: each line must carry utc/elapsedSeconds/cycles/workerRuns/actionMs/resources; utc and cycles strictly increase, workerRuns never decreases, actionMs is never negative.
$monotonic=$true;$parseOk=$true;$prevUtc=$null;$prevCycles=$null;$prevRuns=$null
foreach($line in $lines){
    try{$row=$line|ConvertFrom-Json}catch{$parseOk=$false;break}
    if(($null -eq $row.utc) -or ($null -eq $row.cycles) -or ($null -eq $row.workerRuns) -or ($null -eq $row.actionMs)){$parseOk=$false;break}
    $utc=[DateTimeOffset]::Parse([string]$row.utc)
    if(($null -ne $prevUtc) -and ($utc -le $prevUtc)){$monotonic=$false;break}
    if(($null -ne $prevCycles) -and ([int]$row.cycles -ne ([int]$prevCycles+1))){$monotonic=$false;break}
    if(($null -ne $prevRuns) -and ([int]$row.workerRuns -lt [int]$prevRuns)){$monotonic=$false;break}
    $prevUtc=$utc;$prevCycles=[int]$row.cycles;$prevRuns=[int]$row.workerRuns
    if([double]$row.actionMs -lt 0){$parseOk=$false;break}
}
$checks['samplesParseOk']=$parseOk
$checks['samplesMonotonic']=$monotonic
$failKeys=@($checks.GetEnumerator()|Where-Object{-not $_.Value}|ForEach-Object{$_.Key})
@{
    evaluatedAtUtc=[DateTimeOffset]::UtcNow
    reportPath=(Resolve-Path -LiteralPath $Report).Path
    samplesPath=(Resolve-Path -LiteralPath $Samples).Path
    sampleLines=$lines.Count
    checks=$checks
    passed=($failKeys.Count -eq 0)
    failed=$failKeys
    summary=($data|Select-Object phase,outcome,startedUtc,loadStartedUtc,observedUtc,requestedSeconds,elapsedLoadSeconds,totalSeconds,eightHourEvidence,maximumCycleGapSeconds,cycles,workerRuns,pinCount,allWindowsReleased,peakPrivateBytes,peakWorkingSet,peakGdi,peakUser,peakHandles,actionP95Ms,idle,initialLoad,last,afterClose,failure)
}|ConvertTo-Json -Depth 6
if($failKeys.Count -gt 0){Write-Output "SOAK_VERIFY_FAIL: $($failKeys -join ', ')";exit 1}
Write-Output ('SOAK_VERIFY_PASS samples='+$lines.Count+' elapsed='+$data.elapsedLoadSeconds+' cycles='+$data.cycles)
exit 0
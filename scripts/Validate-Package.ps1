param(
    [Parameter(Mandatory)][string]$ZipPath,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [switch]$IncludeM8,
    [switch]$IncludeLanguages,
    [switch]$CollectFailures
)
$ErrorActionPreference='Stop'
$projectRoot=Split-Path -Parent $PSScriptRoot
$zip=(Resolve-Path -LiteralPath $ZipPath).Path
$output=$ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
if(Test-Path -LiteralPath $output){throw 'Use a new validation directory; previous evidence is preserved.'}
New-Item -ItemType Directory -Path $output | Out-Null
$extracted=Join-Path $output 'package'
Expand-Archive -LiteralPath $zip -DestinationPath $extracted
$executable=Join-Path $extracted 'SnapFusion.exe'
$version=[Version][Diagnostics.FileVersionInfo]::GetVersionInfo($executable).FileVersion
$productVersion=[Diagnostics.FileVersionInfo]::GetVersionInfo($executable).ProductVersion
if($version -lt [Version]'0.7.0.0' -or ($IncludeM8 -and $version -lt [Version]'0.8.0.0')){throw 'This package does not advertise the required probe version.'}
if($IncludeLanguages){
    if($version -lt [Version]'0.8.0.0' -or ($version -eq [Version]'0.8.0.0' -and (($productVersion -notmatch '^0\.8\.0-rc\.(\d+)') -or [int]$Matches[1] -lt 3))){throw 'Language probes require RC3 or a later version.'}
    if(Test-Path -LiteralPath (Join-Path $extracted 'ocr/tesseract')){throw 'Native OCR assets must be scoped to the worker directory.'}
}
$m4Checks=14
if($version -gt [Version]'0.8.0.0' -or (($productVersion -match '^0\.8\.0-rc\.(\d+)') -and [int]$Matches[1] -ge 5)){$m4Checks=19}
if($version -gt [Version]'0.8.0.0' -or (($productVersion -match '^0\.8\.0-rc\.(\d+)') -and [int]$Matches[1] -ge 7)){$m4Checks=24}
if($version -gt [Version]'0.8.0.0' -or (($productVersion -match '^0\.8\.0-rc\.(\d+)') -and [int]$Matches[1] -ge 8)){$m4Checks=28}
if($version -gt [Version]'0.8.0.0' -or (($productVersion -match '^0\.8\.0-rc\.(\d+)') -and [int]$Matches[1] -ge 9)){$m4Checks=32}
if($version -gt [Version]'0.8.0.0' -or (($productVersion -match '^0\.8\.0-rc\.(\d+)') -and [int]$Matches[1] -ge 11)){$m4Checks=34}
if($version -gt [Version]'0.8.0.0' -or (($productVersion -match '^0\.8\.0-rc\.(\d+)') -and [int]$Matches[1] -ge 12)){$m4Checks=38}
if($version -gt [Version]'0.8.0.0' -or (($productVersion -match '^0\.8\.0-rc\.(\d+)') -and [int]$Matches[1] -ge 13)){$m4Checks=40}
if($version -gt [Version]'0.8.0.0' -or (($productVersion -match '^0\.8\.0-rc\.(\d+)') -and [int]$Matches[1] -ge 16)){$m4Checks=44}
if($version -gt [Version]'0.8.0.0' -or (($productVersion -match '^0\.8\.0-rc\.(\d+)') -and [int]$Matches[1] -ge 26)){$m4Checks=48}
if($version -gt [Version]'0.8.0.0' -or (($productVersion -match '^0\.8\.0-rc\.(\d+)') -and [int]$Matches[1] -ge 37)){$m4Checks=52}
if($version -gt [Version]'0.8.0.0' -or (($productVersion -match '^0\.8\.0-rc\.(\d+)') -and [int]$Matches[1] -ge 38)){$m4Checks=56}
if($version -gt [Version]'0.8.0.0' -or (($productVersion -match '^0\.8\.0-rc\.(\d+)') -and [int]$Matches[1] -ge 39)){$m4Checks=60}
if($version -gt [Version]'0.8.0.0' -or (($productVersion -match '^0\.8\.0-rc\.(\d+)') -and [int]$Matches[1] -ge 40)){$m4Checks=64}
if($version -gt [Version]'0.8.0.0' -or (($productVersion -match '^0\.8\.0-rc\.(\d+)') -and [int]$Matches[1] -ge 41)){$m4Checks=68}
if($version -gt [Version]'0.8.0.0' -or (($productVersion -match '^0\.8\.0-rc\.(\d+)') -and [int]$Matches[1] -ge 44)){$m4Checks=69}
$m6Checks=11
if($version -gt [Version]'0.8.0.0' -or (($productVersion -match '^0\.8\.0-rc\.(\d+)') -and [int]$Matches[1] -ge 47)){$m6Checks=18}
if($version -gt [Version]'0.8.0.0' -or (($productVersion -match '^0\.8\.0-rc\.(\d+)') -and [int]$Matches[1] -ge 69)){$m6Checks=21}
$m7Checks=17
if($version -gt [Version]'0.8.0.0' -or (($productVersion -match '^0\.8\.0-rc\.(\d+)') -and [int]$Matches[1] -ge 14)){$m7Checks=19}
if($version -gt [Version]'0.8.0.0' -or (($productVersion -match '^0\.8\.0-rc\.(\d+)') -and [int]$Matches[1] -ge 42)){$m7Checks=23}
if($version -gt [Version]'0.8.0.0' -or (($productVersion -match '^0\.8\.0-rc\.(\d+)') -and [int]$Matches[1] -ge 44)){$m7Checks=24}
if($version -gt [Version]'0.8.0.0' -or (($productVersion -match '^0\.8\.0-rc\.(\d+)') -and [int]$Matches[1] -ge 45)){$m7Checks=28}
$m5Checks=21
if($version -gt [Version]'0.8.0.0' -or (($productVersion -match '^0\.8\.0-rc\.(\d+)') -and [int]$Matches[1] -ge 68)){$m5Checks=29}
$entries=@(
    @{Flag='--m7-poc';Name='m7';Report='report.json';Count=$m7Checks},
    @{Flag='--m6-poc';Name='m6';Report='report.json';Count=$m6Checks},
    @{Flag='--m5-poc';Name='m5';Report='m5-probe.json';Count=$m5Checks},
    @{Flag='--m4-poc';Name='m4';Report='m4-probe.json';Count=$m4Checks},
    @{Flag='--m3-poc';Name='m3';Report='m3-probe.json';Count=10},
    @{Flag='--poc';Name='m0';Report='report.json';Count=11})
if($IncludeM8){$entries+=@(
    @{Flag='--activation-poc';Name='activation';Report='report.json';Count=5},
    @{Flag='--m8-perf';Name='performance';Report='report.json';Count=0},
    @{Flag='--m8-soak';Name='soak-smoke';Report='report.json';Count=0;Seconds=6})}
if($IncludeLanguages){
    $pinChecks=13
    if($version -gt [Version]'0.8.0.0' -or (($productVersion -match '^0\.8\.0-rc\.(\d+)') -and [int]$Matches[1] -ge 4)){$pinChecks=15}
    if($version -gt [Version]'0.8.0.0' -or (($productVersion -match '^0\.8\.0-rc\.(\d+)') -and [int]$Matches[1] -ge 10)){$pinChecks=19}
    $entries+=@(
    @{Flag='--ocr-languages-poc';Name='languages';Report='report.json';Count=17},
    @{Flag='--pin-interaction-poc';Name='pin-interaction';Report='report.json';Count=$pinChecks})}
if($IncludeM8 -and ($version -gt [Version]'0.8.0.0' -or (($productVersion -match '^0\.8\.0-rc\.(\d+)') -and [int]$Matches[1] -ge 6))){
    $entries+=@{Flag='--pin-management-poc';Name='pin-management';Report='report.json';Count=19}
}
if($IncludeM8 -and ($version -gt [Version]'0.8.0.0' -or (($productVersion -match '^0\.8\.0-rc\.(\d+)') -and [int]$Matches[1] -ge 46))){
    $buttonChecks=19
    if (($productVersion -match '^1\.0\.2-ux\.(\d+)' -and [int]$Matches[1] -ge 20) -or $version -gt [Version]'1.0.2.0') { $buttonChecks=20 }
    $entries+=@{Flag='--capture-path';Name='capture-path';Report='report.json';Count=$buttonChecks}
}
if($IncludeM8 -and ($version -gt [Version]'0.8.0.0' -or (($productVersion -match '^0\.8\.0-rc\.(\d+)') -and [int]$Matches[1] -ge 69))){
    $entries+=@{Flag='--remediation-features';Name='remediation-features';Report='report.json';Count=20}
}
if($IncludeM8 -and ($version -gt [Version]'0.8.0.0' -or (($productVersion -match '^0\.8\.0-rc\.(\d+)') -and [int]$Matches[1] -ge 76))){
    $navigationChecks=198
    if($version -gt [Version]'1.0.1.0' -or $productVersion -match '^1\.0\.1(?:\+|$)' -or
        (($productVersion -match '^1\.0\.1-ux\.(\d+)') -and [int]$Matches[1] -ge 3)) { $navigationChecks=276 }
    if ($productVersion -match '^1\.0\.2-ux\.(\d+)' -and [int]$Matches[1] -ge 21 -or $version -gt [Version]'1.0.2.0') {
        $navigationChecks=306
        $entries+=@{Flag='--workflow-layout';Name='workflow-layout';Report='report.json';Count=42}
        if ($IncludeLanguages) {
            $entries+=@{Flag='--navigation-en';Name='navigation-en';Report='report.json';Count=$navigationChecks}
            $entries+=@{Flag='--navigation-tw';Name='navigation-tw';Report='report.json';Count=$navigationChecks}
        }
    }
    $entries+=@{Flag='--navigation-layout';Name='navigation-layout';Report='report.json';Count=$navigationChecks}
}
if($IncludeM8 -and ($version -gt [Version]'0.8.0.0' -or (($productVersion -match '^0\.8\.0-rc\.(\d+)') -and [int]$Matches[1] -ge 84))){
    $interfaceChecks=88
    if($version -gt [Version]'0.8.0.0' -or (($productVersion -match '^0\.8\.0-rc\.(\d+)') -and [int]$Matches[1] -ge 85)){$interfaceChecks=96}
    $entries+=@{Flag='--interface-layout';Name='interface-layout';Report='report.json';Count=$interfaceChecks}
}
$savedRoot=$env:DOTNET_ROOT;$savedRootX64=$env:DOTNET_ROOT_X64;$savedPath=$env:PATH
if($IncludeM8 -and ($version -gt [Version]'0.8.0.0' -or (($productVersion -match '^0\.8\.0-rc\.(\d+)') -and [int]$Matches[1] -ge 18))){
    $entries+=@{Flag='--preview-perf';Name='preview-performance';Report='report.json';Count=6}
}
$probes=@();$modules=[Collections.Generic.HashSet[string]]::new()
if($IncludeM8 -and ($version -gt [Version]'0.8.0.0' -or (($productVersion -match '^0\.8\.0-rc\.(\d+)') -and [int]$Matches[1] -ge 19))){
    $outputChecks=9
    if($version -gt [Version]'0.8.0.0' -or (($productVersion -match '^0\.8\.0-rc\.(\d+)') -and [int]$Matches[1] -ge 43)){$outputChecks=13}
    $entries+=@{Flag='--output-perf';Name='output-performance';Report='report.json';Count=$outputChecks}
}
if($IncludeM8 -and ($version -gt [Version]'0.8.0.0' -or (($productVersion -match '^0\.8\.0-rc\.(\d+)') -and [int]$Matches[1] -ge 20))){
    $entries+=@{Flag='--import-perf';Name='import-performance';Report='report.json';Count=9}
}
if($IncludeM8 -and ($version -gt [Version]'0.8.0.0' -or (($productVersion -match '^0\.8\.0-rc\.(\d+)') -and [int]$Matches[1] -ge 21))){
    $capacityChecks=17
    if($version -gt [Version]'0.8.0.0' -or (($productVersion -match '^0\.8\.0-rc\.(\d+)') -and [int]$Matches[1] -ge 22)){$capacityChecks=20}
    $entries+=@{Flag='--pin-capacity';Name='pin-capacity';Report='report.json';Count=$capacityChecks}
}
if($IncludeM8 -and ($version -gt [Version]'0.8.0.0' -or (($productVersion -match '^0\.8\.0-rc\.(\d+)') -and [int]$Matches[1] -ge 23))){
    $entries+=@{Flag='--pin-wheel';Name='pin-wheel';Report='report.json';Count=10}
}
if($IncludeM8 -and ($version -gt [Version]'0.8.0.0' -or (($productVersion -match '^0\.8\.0-rc\.(\d+)') -and [int]$Matches[1] -ge 24))){
    $entries+=@{Flag='--editable-history';Name='editable-history';Report='report.json';Count=10}
}
if($IncludeM8 -and ($version -gt [Version]'0.8.0.0' -or (($productVersion -match '^0\.8\.0-rc\.(\d+)') -and [int]$Matches[1] -ge 25))){
    $layoutChecks=17
    if($version -gt [Version]'0.8.0.0' -or (($productVersion -match '^0\.8\.0-rc\.(\d+)') -and [int]$Matches[1] -ge 27)){$layoutChecks=32}
    if($version -gt [Version]'0.8.0.0' -or (($productVersion -match '^0\.8\.0-rc\.(\d+)') -and [int]$Matches[1] -ge 66)){$layoutChecks=37}
    $entries+=@{Flag='--workbench-layout';Name='workbench-layout';Report='report.json';Count=$layoutChecks}
}
if($IncludeM8 -and ($version -gt [Version]'0.8.0.0' -or (($productVersion -match '^0\.8\.0-rc\.(\d+)') -and [int]$Matches[1] -ge 28))){
    $entries+=@{Flag='--secondary-layout';Name='secondary-layout';Report='report.json';Count=20}
}
if($IncludeM8 -and ($version -gt [Version]'0.8.0.0' -or (($productVersion -match '^0\.8\.0-rc\.(\d+)') -and [int]$Matches[1] -ge 29))){
    $entries+=@{Flag='--tool-layout';Name='tool-layout';Report='report.json';Count=35}
}
if($IncludeM8 -and ($version -gt [Version]'0.8.0.0' -or (($productVersion -match '^0\.8\.0-rc\.(\d+)') -and [int]$Matches[1] -ge 30))){
    $recoveryChecks=12
    if($version -gt [Version]'0.8.0.0' -or (($productVersion -match '^0\.8\.0-rc\.(\d+)') -and [int]$Matches[1] -ge 31)){$recoveryChecks=24}
    if($version -gt [Version]'0.8.0.0' -or (($productVersion -match '^0\.8\.0-rc\.(\d+)') -and [int]$Matches[1] -ge 32)){$recoveryChecks=42}
    if($version -gt [Version]'0.8.0.0' -or (($productVersion -match '^0\.8\.0-rc\.(\d+)') -and [int]$Matches[1] -ge 33)){$recoveryChecks=54}
    if($version -gt [Version]'0.8.0.0' -or (($productVersion -match '^0\.8\.0-rc\.(\d+)') -and [int]$Matches[1] -ge 34)){$recoveryChecks=64}
    if($version -gt [Version]'0.8.0.0' -or (($productVersion -match '^0\.8\.0-rc\.(\d+)') -and [int]$Matches[1] -ge 35)){$recoveryChecks=74}
    if($version -gt [Version]'0.8.0.0' -or (($productVersion -match '^0\.8\.0-rc\.(\d+)') -and [int]$Matches[1] -ge 36)){$recoveryChecks=92}
    $entries+=@{Flag='--startup-recovery';Name='startup-recovery';Report='report.json';Count=$recoveryChecks}
}
$probeFailures=@()
try {
    $env:DOTNET_ROOT='';$env:DOTNET_ROOT_X64='';$env:PATH="$env:SystemRoot\System32;$env:SystemRoot"
    foreach($entry in $entries){
        $p=$null
        try {
        $directory=Join-Path $output $entry.Name;$reportPath=Join-Path $directory $entry.Report
        $argumentPath=$directory
        if($entry.Flag -eq '--poc'){New-Item -ItemType Directory -Path $directory | Out-Null;$argumentPath=$reportPath}
        $arguments=@($entry.Flag,('"'+$argumentPath+'"'));if($entry.Seconds){$arguments+=[string]$entry.Seconds}
        $p=Start-Process -FilePath $executable -ArgumentList $arguments -WindowStyle Hidden -PassThru
        $watch=[Diagnostics.Stopwatch]::StartNew()
        while(-not $p.WaitForExit(200)){
            if($watch.Elapsed.TotalSeconds -gt 120){$p.Kill($true);throw "Owned probe timed out: $($entry.Flag)"}
            foreach($own in @(Get-Process SnapFusion,SnapFusion.Worker,SnapFusion.Recording.Worker -ErrorAction SilentlyContinue)){
                try{
                    $modulePath=$own.MainModule.FileName
                    if($modulePath -and $modulePath.StartsWith($extracted+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)){
                        foreach($module in $own.Modules){if($module.ModuleName -eq 'coreclr.dll'){[void]$modules.Add($module.FileName)}}
                    }
                }catch [InvalidOperationException]{}catch [ComponentModel.Win32Exception]{}
            }
        }
        if($p.ExitCode -ne 0){throw "Owned probe failed: $($entry.Flag), exit $($p.ExitCode)"}
        $report=Get-Content -LiteralPath $reportPath -Raw|ConvertFrom-Json
        if($entry.Flag -eq '--capture-path' -and ($version -gt [Version]'0.8.0.0' -or
            (($productVersion -match '^0\.8\.0-rc\.(\d+)') -and [int]$Matches[1] -ge 83))){
            if($report.warmSamples -ne 30 -or $report.measuredButtonPathWithin200Ms -ne $true){
                throw 'Capture button path exceeds its 200ms presentation budget.'
            }
        }
        $passed=0;$separate=0
        if($entry.Flag -eq '--poc'){
            $passed=@($report.results|Where-Object Status -eq PASS).Count
            $separate=@($report.results|Where-Object Status -eq SEPARATE_PROBE).Count
            if(@($report.results|Where-Object {$_.Status -notin @('PASS','SEPARATE_PROBE')}).Count){throw 'Basic probe contains a non-passing check.'}
        }elseif($entry.Flag -eq '--m8-perf'){
            if($report.failure -or $report.warmSamples -ne 30 -or $report.measuredSliceWithin200Ms -ne $true){throw 'Performance report incomplete or outside its presentation limit.'}
        }elseif($entry.Flag -eq '--m8-soak'){
            if($report.outcome -ne 'passed' -or $report.eightHourEvidence -or -not $report.allWindowsReleased){throw 'Short soak report invalid.'}
        }else{
            $checks=@($report.checks.PSObject.Properties)
            if(@($checks|Where-Object {$_.Value -isnot [bool] -or -not $_.Value}).Count){throw 'Probe contains a non-passing check.'}
            $passed=$checks.Count
        }
        if($passed -lt $entry.Count){throw 'Probe has fewer checks than required.'}
        $probes+=@{command=$entry.Flag;exitCode=$p.ExitCode;passed=$passed;separateProbe=$separate;report=$reportPath;reportSha256=(Get-FileHash -LiteralPath $reportPath).Hash}
        Write-Output "$($entry.Flag): exit 0, checks $passed"
        } catch {
            if(-not $CollectFailures){throw}
            $probeFailures+=@{command=$entry.Flag;message=$_.Exception.Message;report=$reportPath}
            Write-Warning "$($entry.Flag) failed. $($_.Exception.Message)"
        } finally {
            if ($p) { if(-not $p.HasExited){$p.Kill($true);[void]$p.WaitForExit(5000)}; $p.Dispose() }
        }
    }
}finally{$env:DOTNET_ROOT=$savedRoot;$env:DOTNET_ROOT_X64=$savedRootX64;$env:PATH=$savedPath}
# PS5/.NET Framework has no [IO.Path]::GetRelativePath, so compute the relative path manually.
$rootForRelative=[IO.Path]::GetFullPath($projectRoot).TrimEnd([char]92,[char]47)
$licenses=@(Get-ChildItem -LiteralPath (Join-Path $projectRoot 'third_party/licenses') -File -Recurse|ForEach-Object{
    $full=[IO.Path]::GetFullPath($_.FullName)
    if(-not $full.StartsWith($rootForRelative+[char]92,[StringComparison]::OrdinalIgnoreCase)){throw "License path escapes project root: $full"}
    $relative=$full.Substring($rootForRelative.Length+1)
    @{path=$relative;matches=((Get-FileHash -LiteralPath $_.FullName).Hash -eq (Get-FileHash -LiteralPath (Join-Path $extracted $relative)).Hash)}
})
$result=@{timestampUtc=[DateTimeOffset]::UtcNow;version=$version.ToString();zipBytes=(Get-Item -LiteralPath $zip).Length;sha256=(Get-FileHash -LiteralPath $zip).Hash;probes=$probes;failedProbes=$probeFailures;runtimeModules=@($modules);licenses=$licenses}
$result|ConvertTo-Json -Depth 8|Set-Content -LiteralPath (Join-Path $output 'validation.json') -Encoding utf8
if($probeFailures.Count){throw "$($probeFailures.Count) package probe(s) failed. See validation.json."}
if($licenses.matches -contains $false){throw 'License file mismatch.'}
if($modules.Count -ne 3){throw 'Expected app, worker and recording worker self-contained runtimes were not observed.'}
Write-Output "Verified $($licenses.Count) license files and $($modules.Count) package runtimes. ZIP SHA256=$($result.sha256)"

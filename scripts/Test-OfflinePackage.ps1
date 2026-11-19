#Requires -Version 7.0
param(
    [Parameter(Mandatory)][string]$Executable,
    [Parameter(Mandatory)][string]$OutputDirectory
)
$ErrorActionPreference = 'Stop'
$candidate = (Resolve-Path -LiteralPath $Executable).Path
$output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
if (Test-Path -LiteralPath $output) { throw 'Use a fresh evidence directory.' }
if ([IO.Path]::GetFileName($candidate) -ne 'SnapFusion.exe') { throw 'Expected packaged SnapFusion.exe.' }
if (Get-Process -Name SnapFusion,SnapFusion.Worker,SnapFusion.Recording.Worker -ErrorAction SilentlyContinue) { throw 'Close the existing application and other native acceptance runs first.' }
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$principal = [Security.Principal.WindowsPrincipal]::new($identity)
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Application-scoped firewall verification requires an elevated Windows administrator token; no network settings changed.'
}
$initialProfiles = @(Get-NetFirewallProfile -PolicyStore ActiveStore -ErrorAction Stop)
if ((Get-Service -Name MpsSvc).Status -ne 'Running' -or $initialProfiles.Count -ne 3 -or @($initialProfiles | Where-Object { [string]$_.Enabled -ne 'True' }).Count -ne 0) {
    throw 'All existing firewall profiles must already be enabled; this script does not enable profiles or disconnect networking.'
}
$packageRoot = Split-Path -Parent $candidate
if ($output.StartsWith($packageRoot.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase) -or $packageRoot.StartsWith($output.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)) { throw 'Evidence and package directories must not contain one another.' }
$programs = @($candidate, (Join-Path $packageRoot 'worker/SnapFusion.Worker.exe'), (Join-Path $packageRoot 'recorder/SnapFusion.Recording.Worker.exe'))
foreach ($program in $programs) { if (-not (Test-Path -LiteralPath $program)) { throw "Missing packaged component: $program" } }
[void][IO.Directory]::CreateDirectory($output)
$group = 'SnapFusion.Acceptance.' + [Guid]::NewGuid().ToString('N')
$createdRules = [Collections.Generic.List[string]]::new()
$results = [Collections.Generic.List[object]]::new()
$effectiveSnapshots = [Collections.Generic.List[object]]::new()
$hashes = @($programs | ForEach-Object { [pscustomobject]@{ path = $_; sha256 = (Get-FileHash -LiteralPath $_).Hash } })
$hashes | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $output 'binaries.json') -Encoding utf8
$packageFiles = @(Get-ChildItem -LiteralPath $packageRoot -File -Recurse | Sort-Object FullName | ForEach-Object {
    [pscustomobject]@{ path = [IO.Path]::GetRelativePath($packageRoot, $_.FullName); sha256 = (Get-FileHash -LiteralPath $_.FullName).Hash }
})
$packageFiles | ConvertTo-Json -Depth 3 | Set-Content -LiteralPath (Join-Path $output 'package-files.json') -Encoding utf8
$completed = $false
$samePackage = $false
function Assert-EffectiveFirewallRules([string]$Stage) {
    # PersistentStore describes configuration, not whether GPO merging permits it.
    # ActiveStore is the resultant policy; only its EnforcementStatus is meaningful.
    # https://learn.microsoft.com/powershell/module/netsecurity/get-netfirewallrule
    # https://learn.microsoft.com/windows/win32/fwp/wmi/wfascimprov/msft-netfirewallrule
    $snapshot = [ordered]@{ stage = $Stage; utc = [DateTimeOffset]::UtcNow.ToString('o'); passed = $false; profiles = @(); rules = @(); failure = $null }
    try {
        $profiles = @(Get-NetFirewallProfile -PolicyStore ActiveStore -ErrorAction Stop)
        $snapshot.profiles = @($profiles | Select-Object Name,Enabled,AllowLocalFirewallRules)
        if ((Get-Service -Name MpsSvc).Status -ne 'Running' -or $profiles.Count -ne 3 -or @($profiles | Where-Object { [string]$_.Enabled -ne 'True' }).Count -ne 0) {
            throw 'Effective firewall profiles or service changed; outbound isolation is not proven.'
        }
        if ($createdRules.Count -ne $programs.Count) { throw 'The complete program rule set has not been created.' }
        for ($index = 0; $index -lt $createdRules.Count; $index++) {
            $rules = @(Get-NetFirewallRule -PolicyStore ActiveStore -TracePolicyStore -Name $createdRules[$index] -ErrorAction Stop)
            if ($rules.Count -ne 1) { throw 'Expected exactly one effective rule for each declared packaged executable.' }
            $rule = $rules[0]
            $applications = @($rule | Get-NetFirewallApplicationFilter -ErrorAction Stop)
            $enforcement = @($rule.EnforcementStatus | ForEach-Object { [string]$_ })
            $scopeMatches = $applications.Count -eq 1 -and $applications[0].Program -eq $programs[$index] -and
                [string]$rule.Enabled -eq 'True' -and [string]$rule.Action -eq 'Block' -and
                [string]$rule.Direction -eq 'Outbound' -and [string]$rule.Profile -eq 'Any'
            # Unknown, disabled, optimized-out or locally-disallowed rules are not
            # silently accepted as a passing isolation test, even if configuration matches.
            $fullyEnforced = $enforcement.Count -gt 0 -and @($enforcement | Where-Object { $_ -notin @('Full', '1') }).Count -eq 0
            $snapshot.rules += [ordered]@{
                name = $rule.Name; program = @($applications.Program); enabled = [string]$rule.Enabled
                action = [string]$rule.Action; direction = [string]$rule.Direction; profile = [string]$rule.Profile
                enforcementStatus = $enforcement; policyStoreSource = [string]$rule.PolicyStoreSource
                policyStoreSourceType = [string]$rule.PolicyStoreSourceType; scopeMatches = $scopeMatches; fullyEnforced = $fullyEnforced
            }
            if (-not $scopeMatches -or -not $fullyEnforced) { throw 'The exact outbound block rule is not fully enforced in ActiveStore.' }
        }
        $snapshot.passed = $true
    } catch {
        $snapshot.failure = $_.Exception.GetType().FullName
        throw
    } finally {
        $effectiveSnapshots.Add($snapshot)
        ConvertTo-Json -InputObject $effectiveSnapshots.ToArray() -Depth 8 | Set-Content -LiteralPath (Join-Path $output 'firewall-effective.json') -Encoding utf8
    }
}
try {
    for ($index = 0; $index -lt $programs.Count; $index++) {
        $name = $group + '.' + $index
        if (Get-NetFirewallRule -Name $name -ErrorAction SilentlyContinue) { throw 'Unexpected firewall rule collision.' }
        $createdRules.Add($name)
        New-NetFirewallRule -PolicyStore PersistentStore -Name $name -DisplayName $name -Group $group -Program $programs[$index] -Direction Outbound -Action Block -Profile Any -Enabled True | Out-Null
        $rule = Get-NetFirewallRule -PolicyStore PersistentStore -Name $name
        $application = $rule | Get-NetFirewallApplicationFilter
        if ([string]$rule.Enabled -ne 'True' -or [string]$rule.Action -ne 'Block' -or [string]$rule.Direction -ne 'Outbound' -or $application.Program -ne $programs[$index]) { throw 'Application firewall rule did not match its exact intended scope.' }
    }
    Assert-EffectiveFirewallRules 'before-probes'
    [ordered]@{ group = $group; ruleNames = $createdRules.ToArray(); programs = $programs
        scope = 'ActiveStore reports fully enforced outbound blocks for these three exact packaged executables before and after each probe. This is application-scoped firewall-policy verification, not physical disconnection or packet-capture evidence. Adapters, user browsers, firewall profiles and sleep settings are unchanged.'
    } | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $output 'firewall-scope.json') -Encoding utf8
    $modes = @(
        @{ Flag = '--poc'; Name = 'capture'; Report = 'report.json'; MinimumChecks = 11 },
        @{ Flag = '--m4-poc'; Name = 'offline-tools'; Report = 'm4-probe.json'; MinimumChecks = 69 },
        @{ Flag = '--ocr-languages-poc'; Name = 'ocr-languages'; Report = 'report.json'; MinimumChecks = 17 },
        @{ Flag = '--m5-poc'; Name = 'scroll'; Report = 'm5-probe.json'; MinimumChecks = 29 },
        @{ Flag = '--m6-poc'; Name = 'recording'; Report = 'report.json'; MinimumChecks = 21 },
        @{ Flag = '--m7-poc'; Name = 'compare-attachment'; Report = 'report.json'; MinimumChecks = 28 }
    )
    foreach ($mode in $modes) {
        Assert-EffectiveFirewallRules ('before-' + $mode.Name)
        $directory = Join-Path $output $mode.Name
        $argumentPath = $directory
        if ($mode.Flag -eq '--poc') { [void][IO.Directory]::CreateDirectory($directory); $argumentPath = Join-Path $directory $mode.Report }
        $start = [Diagnostics.ProcessStartInfo]::new($candidate)
        $start.UseShellExecute = $false; $start.CreateNoWindow = $true; $start.WindowStyle = [Diagnostics.ProcessWindowStyle]::Hidden
        $start.ArgumentList.Add($mode.Flag); $start.ArgumentList.Add($argumentPath)
        $process = [Diagnostics.Process]::Start($start)
        try {
            $budget = [Diagnostics.Stopwatch]::StartNew()
            while (-not $process.WaitForExit(1000)) {
                if ($budget.Elapsed.TotalSeconds -gt 120) { throw "Owned offline probe timed out: $($mode.Flag)" }
            }
            $report = Get-Content -LiteralPath (Join-Path $directory $mode.Report) -Raw | ConvertFrom-Json
            $separate = 0
            if ($mode.Flag -eq '--poc') {
                $failed = @($report.results | Where-Object { $_.Status -notin @('PASS', 'SEPARATE_PROBE') } | Select-Object -ExpandProperty Name)
                $passed = @($report.results | Where-Object Status -eq PASS).Count
                $separate = @($report.results | Where-Object Status -eq SEPARATE_PROBE).Count
            } else {
                $failed = @($report.checks.PSObject.Properties | Where-Object { $_.Value -isnot [bool] -or -not $_.Value } | Select-Object -ExpandProperty Name)
                $passed = @($report.checks.PSObject.Properties).Count
            }
            $results.Add([ordered]@{ flag = $mode.Flag; exitCode = $process.ExitCode; checks = $passed; separateProbe = $separate; failed = $failed })
            $results | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $output 'probe-results.json') -Encoding utf8
            if ($process.ExitCode -ne 0 -or $failed.Count -ne 0 -or $passed -lt $mode.MinimumChecks) { throw "Owned offline probe failed or omitted required checks: $($mode.Flag)" }
            Assert-EffectiveFirewallRules ('after-' + $mode.Name)
            Write-Output "$($mode.Flag): passed with the package's outbound connections blocked."
        } finally {
            if (-not $process.HasExited) { $process.Kill($true); [void]$process.WaitForExit(5000) }
            $process.Dispose()
        }
    }
    foreach ($item in $hashes) { if ((Get-FileHash -LiteralPath $item.path).Hash -ne $item.sha256) { throw 'Packaged binary changed during offline verification.' } }
    $currentFiles = @(Get-ChildItem -LiteralPath $packageRoot -File -Recurse | Sort-Object FullName | ForEach-Object {
        [pscustomobject]@{ path = [IO.Path]::GetRelativePath($packageRoot, $_.FullName); sha256 = (Get-FileHash -LiteralPath $_.FullName).Hash }
    })
    $samePackage = (ConvertTo-Json -InputObject $packageFiles -Compress) -ceq (ConvertTo-Json -InputObject $currentFiles -Compress)
    if (-not $samePackage) { throw 'The package file manifest changed during offline verification.' }
    $completed = $true
} finally {
    foreach ($name in $createdRules) { Remove-NetFirewallRule -PolicyStore PersistentStore -Name $name -ErrorAction Continue }
    $remaining = @(); $remainingActive = @(); $cleanupVerified = $false; $cleanupQueryFailure = $null
    try {
        if ($createdRules.Count -gt 0) {
            # Enumerating with Stop distinguishes "none remain" from a failed query.
            # Suppressing Get-NetFirewallRule errors could falsely report cleanup success.
            $remaining = @(Get-NetFirewallRule -PolicyStore PersistentStore -ErrorAction Stop | Where-Object { $_.Name -in $createdRules })
            $remainingActive = @(Get-NetFirewallRule -PolicyStore ActiveStore -ErrorAction Stop | Where-Object { $_.Name -in $createdRules })
        }
        $cleanupVerified = $true
    } catch { $cleanupQueryFailure = $_.Exception.GetType().FullName }
    [ordered]@{ completed = $completed; firewallRulesRemoved = $cleanupVerified -and $remaining.Count -eq 0 -and $remainingActive.Count -eq 0
        cleanupVerified = $cleanupVerified; cleanupQueryFailure = $cleanupQueryFailure
        remainingRuleCount = if ($cleanupVerified) { $remaining.Count } else { $null }; ruleNames = $createdRules.ToArray()
        remainingActiveRuleCount = if ($cleanupVerified) { $remainingActive.Count } else { $null }
        effectivePolicyVerified = $effectiveSnapshots.Count -gt 0 -and @($effectiveSnapshots | Where-Object { -not $_.passed }).Count -eq 0
        effectivePolicyCheckCount = $effectiveSnapshots.Count
        finishedUtc = [DateTimeOffset]::UtcNow.ToString('o'); group = $group; probes = $results.ToArray(); samePackageManifest = $samePackage
    } | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $output 'summary.json') -Encoding utf8
    if (-not $cleanupVerified -or $remaining.Count -ne 0 -or $remainingActive.Count -ne 0) { throw 'Test-owned firewall rule cleanup failed or could not be verified; exact names are recorded in summary.json.' }
}

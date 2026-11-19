#Requires -Version 7.0
param(
    [Parameter(Mandatory)][string]$Executable,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [switch]$KeepSystemAwake = $true
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$candidate = (Resolve-Path -LiteralPath $Executable).Path
$output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
if (Test-Path -LiteralPath $output) { throw 'Use a fresh evidence directory.' }
if ([IO.Path]::GetFileName($candidate) -ne 'SnapFusion.exe') { throw 'Expected the packaged SnapFusion.exe.' }
$packageRoot = Split-Path -Parent $candidate
if ($output.StartsWith($packageRoot.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase) -or $packageRoot.StartsWith($output.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)) { throw 'Evidence and package directories must not contain one another.' }
if (Get-Process -Name SnapFusion,SnapFusion.Worker,SnapFusion.Recording.Worker -ErrorAction SilentlyContinue) { throw 'Close the existing application and other native acceptance runs before starting the dedicated soak.' }
foreach ($relative in @('worker/SnapFusion.Worker.exe', 'recorder/SnapFusion.Recording.Worker.exe')) {
    if (-not (Test-Path -LiteralPath (Join-Path $packageRoot $relative))) { throw "Missing packaged component: $relative" }
}
[void][IO.Directory]::CreateDirectory($output)
$probeDirectory = Join-Path $output 'probe'
$hash = (Get-FileHash -LiteralPath $candidate -Algorithm SHA256).Hash
$packageFiles = @(Get-ChildItem -LiteralPath $packageRoot -File -Recurse | Sort-Object FullName | ForEach-Object {
    [pscustomobject]@{ path = [IO.Path]::GetRelativePath($packageRoot, $_.FullName); sha256 = (Get-FileHash -LiteralPath $_.FullName).Hash }
})
$packageFiles | ConvertTo-Json -Depth 3 | Set-Content -LiteralPath (Join-Path $output 'package-files.json') -Encoding utf8
$start = [Diagnostics.ProcessStartInfo]::new($candidate)
$start.UseShellExecute = $false
$start.CreateNoWindow = $true
$start.WindowStyle = [Diagnostics.ProcessWindowStyle]::Hidden
$start.ArgumentList.Add('--m8-soak')
$start.ArgumentList.Add($probeDirectory)
$start.ArgumentList.Add('28800')
$process = $null
$began = [DateTimeOffset]::UtcNow
$launch = $null
$lastProgress = [DateTimeOffset]::MinValue
$finished = $false
$powerLease = $null
$powerEvidence = [ordered]@{
    enabled = [bool]$KeepSystemAwake; acquired = $false; released = $false; handleClosed = $false
    requestType = 'PowerRequestSystemRequired'; acquiredUtc = $null; releasedUtc = $null
    acLineStatus = $null; acquisitionFailure = $null; clearSucceeded = $null; clearNativeError = $null
    scope = 'Only this launcher process lifetime. No power plan or display setting changes; manual sleep remains available. Modern Standby battery policy may expire the request. Sampling gaps still fail verification.'
}
try {
    if ($KeepSystemAwake) {
        try {
            if (-not ('SnapFusion.Acceptance.SoakPowerRequest' -as [type])) {
                Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace SnapFusion.Acceptance
{
    // Process-owned request, not a persisted system power configuration.
    // https://learn.microsoft.com/windows/win32/api/winbase/nf-winbase-powersetrequest
    public sealed class SoakPowerRequest : IDisposable
    {
        private readonly SafeFileHandle handle;
        private bool active;
        public bool ClearSucceeded { get; private set; }
        public int ClearNativeError { get; private set; }
        public bool HandleClosed { get { return handle.IsClosed; } }
        public int AcLineStatus { get; private set; }
        private SoakPowerRequest(SafeFileHandle value)
        {
            handle = value; active = true;
            SystemPowerStatus status;
            AcLineStatus = GetSystemPowerStatus(out status) ? status.AcLineStatus : -1;
        }
        public static SoakPowerRequest Acquire(string reason)
        {
            IntPtr text = Marshal.StringToHGlobalUni(reason);
            try
            {
                var context = new ReasonContext { Version = 0, Flags = 1,
                    Reason = new ReasonUnion { SimpleReasonString = text } };
                SafeFileHandle value = PowerCreateRequest(ref context);
                if (value.IsInvalid)
                {
                    int error = Marshal.GetLastWin32Error(); value.Dispose();
                    throw new Win32Exception(error, "PowerCreateRequest failed.");
                }
                try
                {
                    // POWER_REQUEST_TYPE.PowerRequestSystemRequired = 1.
                    if (!PowerSetRequest(value, 1)) throw new Win32Exception(Marshal.GetLastWin32Error(), "PowerSetRequest failed.");
                    return new SoakPowerRequest(value);
                }
                catch { value.Dispose(); throw; }
            }
            finally { Marshal.FreeHGlobal(text); }
        }
        public void Dispose()
        {
            if (handle.IsClosed) return;
            try
            {
                if (active)
                {
                    ClearSucceeded = PowerClearRequest(handle, 1);
                    if (!ClearSucceeded) ClearNativeError = Marshal.GetLastWin32Error();
                    active = false;
                }
            }
            finally { handle.Dispose(); }
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct DetailedReason { public IntPtr Module; public uint Id, Count; public IntPtr Strings; }
        [StructLayout(LayoutKind.Explicit)]
        private struct ReasonUnion
        {
            [FieldOffset(0)] public IntPtr SimpleReasonString;
            [FieldOffset(0)] public DetailedReason Detailed;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct ReasonContext { public uint Version, Flags; public ReasonUnion Reason; }
        [StructLayout(LayoutKind.Sequential)]
        private struct SystemPowerStatus
        {
            public byte AcLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag;
            public uint BatteryLifeTime, BatteryFullLifeTime;
        }
        [DllImport("kernel32.dll", SetLastError = true)] private static extern SafeFileHandle PowerCreateRequest(ref ReasonContext context);
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)] private static extern bool PowerSetRequest(SafeFileHandle request, int type);
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)] private static extern bool PowerClearRequest(SafeFileHandle request, int type);
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetSystemPowerStatus(out SystemPowerStatus status);
    }
}
'@
            }
            $powerLease = [SnapFusion.Acceptance.SoakPowerRequest]::Acquire('SnapFusion 8小时稳定性验收正在运行，完成后自动释放系统唤醒请求。')
            $powerEvidence.acquired = $true
            $powerEvidence.acquiredUtc = [DateTimeOffset]::UtcNow.ToString('o')
            $powerEvidence.acLineStatus = $powerLease.AcLineStatus
        } catch {
            $powerEvidence.acquisitionFailure = $_.Exception.GetBaseException().Message
            throw 'Could not acquire the process-scoped system power request; the soak process was not started.'
        }
    }
    $powerEvidence | ConvertTo-Json -Depth 3 | Set-Content -LiteralPath (Join-Path $output 'power-request.json') -Encoding utf8
    $process = [Diagnostics.Process]::Start($start)
    $launch = [ordered]@{
        executable = $candidate; executableSha256 = $hash; pid = $process.Id
        processStartTimeUtc = $process.StartTime.ToUniversalTime().ToString('o')
        startedUtc = $began.ToString('o'); requestedLoadSeconds = 28800
        probeDirectory = $probeDirectory; productVersion = [Diagnostics.FileVersionInfo]::GetVersionInfo($candidate).ProductVersion
    }
    $launch | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $output 'launch.json') -Encoding utf8
    # The native wait never blocks the orchestrating shell for over one second.
    # The temporary system power request does not change sleep/display/network settings.
    while (-not $process.WaitForExit(1000)) {
        if (([DateTimeOffset]::UtcNow - $began).TotalSeconds -gt 29100) {
            throw 'Eight-hour probe exceeded its 8h05m wall-clock budget; preserve partial evidence.'
        }
        if (([DateTimeOffset]::UtcNow - $lastProgress).TotalSeconds -ge 60) {
            $lastProgress = [DateTimeOffset]::UtcNow
            $reportPath = Join-Path $probeDirectory 'report.json'
            if (Test-Path -LiteralPath $reportPath) {
                try {
                    $progress = Get-Content -LiteralPath $reportPath -Raw | ConvertFrom-Json
                    [pscustomobject]@{ utc = $lastProgress.ToString('o'); pid = $process.Id; phase = $progress.phase
                        outcome = $progress.outcome; elapsedLoadSeconds = $progress.elapsedLoadSeconds
                        cycles = $progress.cycles; workerRuns = $progress.workerRuns; failure = $progress.failure
                    } | ConvertTo-Json -Compress | Write-Output
                } catch { Write-Output 'Waiting for the next complete atomic soak report.' }
            } else { Write-Output 'Eight-hour soak is collecting the initial idle baseline.' }
        }
    }
    $finished = $true
    $sameBinary = (Get-FileHash -LiteralPath $candidate -Algorithm SHA256).Hash -eq $hash
    $currentFiles = @(Get-ChildItem -LiteralPath $packageRoot -File -Recurse | Sort-Object FullName | ForEach-Object {
        [pscustomobject]@{ path = [IO.Path]::GetRelativePath($packageRoot, $_.FullName); sha256 = (Get-FileHash -LiteralPath $_.FullName).Hash }
    })
    $samePackage = (ConvertTo-Json -InputObject $packageFiles -Compress) -ceq (ConvertTo-Json -InputObject $currentFiles -Compress)
    [ordered]@{ finishedUtc = [DateTimeOffset]::UtcNow.ToString('o'); exitCode = $process.ExitCode
        sameExecutableHash = $sameBinary; samePackageManifest = $samePackage; launch = $launch
    } | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $output 'process.json') -Encoding utf8
    if ($process.ExitCode -ne 0 -or -not $sameBinary -or -not $samePackage) { throw 'Eight-hour process failed or the tested package changed.' }
    $verifier = Join-Path $repo 'scripts/Verify-Soak.ps1'
    # Invoke separately: Verify-Soak uses exit; its outcome must not skip this finally block.
    & (Get-Process -Id $PID).Path -NoProfile -File $verifier -Report (Join-Path $probeDirectory 'report.json') -Samples (Join-Path $probeDirectory 'samples.jsonl') *> (Join-Path $output 'verification.log')
    $verifyExit = $LASTEXITCODE
    Get-Content -LiteralPath (Join-Path $output 'verification.log')
    if ($verifyExit -ne 0) { throw 'Eight-hour evidence verification failed.' }
} finally {
    try {
        if ($null -ne $process -and -not $process.HasExited) {
            # Cancel only our own probe and let it release its windows and write a partial report.
            if (Test-Path -LiteralPath $probeDirectory) { [IO.File]::WriteAllText((Join-Path $probeDirectory 'STOP'), 'cancelled by owned launcher') }
            $cleanup = [Diagnostics.Stopwatch]::StartNew()
            while (-not $process.WaitForExit(1000) -and $cleanup.Elapsed.TotalSeconds -lt 20) { }
            if (-not $process.HasExited) { $process.Kill($true); [void]$process.WaitForExit(5000) }
        }
        if (-not $finished) {
            [ordered]@{ finishedUtc = [DateTimeOffset]::UtcNow.ToString('o'); completedNormally = $false
                exitCode = if ($null -ne $process -and $process.HasExited) { $process.ExitCode } else { $null }; launch = $launch
            } | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $output 'process.json') -Encoding utf8
        }
    } finally {
        try { if ($null -ne $process) { $process.Dispose() } }
        finally {
            if ($null -ne $powerLease) {
                try { $powerLease.Dispose() }
                finally {
                    $powerEvidence.clearSucceeded = $powerLease.ClearSucceeded
                    $powerEvidence.clearNativeError = $powerLease.ClearNativeError
                    $powerEvidence.handleClosed = $powerLease.HandleClosed
                    $powerEvidence.released = $powerLease.ClearSucceeded -and $powerLease.HandleClosed
                    $powerEvidence.releasedUtc = [DateTimeOffset]::UtcNow.ToString('o')
                    $powerEvidence | ConvertTo-Json -Depth 3 | Set-Content -LiteralPath (Join-Path $output 'power-request.json') -Encoding utf8
                }
                if (-not $powerEvidence.released) { throw 'Power request cleanup did not report both clear success and a closed handle; inspect power-request.json.' }
            } else {
                $powerEvidence | ConvertTo-Json -Depth 3 | Set-Content -LiteralPath (Join-Path $output 'power-request.json') -Encoding utf8
            }
        }
    }
}

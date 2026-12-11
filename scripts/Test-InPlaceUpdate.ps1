param([Parameter(Mandatory)][string]$HelperPath)
$ErrorActionPreference = 'Stop'
$helper = (Resolve-Path -LiteralPath $HelperPath).Path
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$qa = Join-Path ([IO.Path]::GetTempPath()) ('SnapFusion-update-qa-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $qa | Out-Null

# The temporary fixture never registers product hotkeys, opens WPF or accesses user data.
$fixture = @"
using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;
[assembly: AssemblyFileVersion("VERSION")]
class Fixture
{
    static int Main(string[] args)
    {
        string exe = Process.GetCurrentProcess().MainModule.FileName;
        string directory = Path.GetDirectoryName(exe);
        if (args.Length == 0)
        {
            if (FileVersionInfo.GetVersionInfo(exe).FileVersion == "1.0.1.0" &&
                File.Exists(Path.Combine(directory, "simulate-startup-failure")))
            {
                File.WriteAllText(Path.Combine(directory, "new-version-started"), "yes");
                return 23;
            }
            File.WriteAllLines(Path.Combine(directory, "restarted.txt"), new[] {
                FileVersionInfo.GetVersionInfo(exe).FileVersion, exe, Process.GetCurrentProcess().Id.ToString()
            });
            Thread.Sleep(5000);
            return 0;
        }
        if (args.Length == 2 && args[0] == "--worker")
        {
            using (Process owner = Process.GetProcessById(Int32.Parse(args[1])))
            {
                Console.WriteLine("HOLDING");
                if (!owner.WaitForExit(20000)) return 3;
                Thread.Sleep(1000);
                return 0;
            }
        }
        if (args.Length != 1 || args[0] != "--hold") return 2;
        Console.WriteLine("HOLDING");
        Console.ReadLine();
        return 0;
    }
}
"@

function Check([bool]$Passed, [string]$Description) {
    if (-not $Passed) { throw $Description }
}

function Start-TestProcess([string]$Exe, [string]$Arguments, [string]$Directory) {
    $info = [Diagnostics.ProcessStartInfo]::new()
    $info.FileName = $Exe
    $info.WorkingDirectory = $Directory
    $info.Arguments = $Arguments
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.RedirectStandardInput = $true
    $info.RedirectStandardOutput = $true
    return [Diagnostics.Process]::Start($info)
}

function Read-Status([Diagnostics.Process]$Process, [string]$Expected) {
    $line = $Process.StandardOutput.ReadLineAsync()
    Check ($line.Wait(15000)) "Timeout waiting for $Expected."
    Check ($line.Result -ceq $Expected) "Expected '$Expected', got '$($line.Result)'."
}

function Test-Scenario([string]$Name) {
    $target = Join-Path $qa ("便携安装 $Name")
    $stage = Join-Path $target ('.snapfusion-update-' + [guid]::NewGuid().ToString('N'))
    $payload = Join-Path $stage 'payload'
    New-Item -ItemType Directory -Path $payload -Force | Out-Null
    foreach ($item in @(@('1.0.0.0', $target), @('1.0.1.0', $payload))) {
        Copy-Item -LiteralPath (Join-Path $qa ($item[0] + '.exe')) -Destination (Join-Path $item[1] 'SnapFusion.exe')
    }
    $stagedHelper = Join-Path $stage 'SnapFusion.UpdateHelper.exe'
    Copy-Item -LiteralPath $helper -Destination $stagedHelper
    [IO.File]::WriteAllText((Join-Path $target 'early.txt'), 'original')
    [IO.File]::WriteAllText((Join-Path $payload 'early.txt'), 'upgraded')
    [IO.File]::WriteAllText((Join-Path $target 'zz-last.txt'), 'old dependency')
    [IO.File]::WriteAllText((Join-Path $payload 'zz-last.txt'), 'new dependency')
    [IO.File]::WriteAllText((Join-Path $target 'my-capture.txt'), 'keep personal file')
    [IO.File]::WriteAllText((Join-Path $payload 'new-file.txt'), 'new dependency')
    if ($Name -eq 'startup-failure') {
        [IO.File]::WriteAllText((Join-Path $target 'simulate-startup-failure'), 'yes')
    }
    $exe = Join-Path $target 'SnapFusion.exe'
    $restarted = Join-Path $target 'restarted.txt'
    $app = $null
    $worker = $null
    $lingeringChild = $null
    $success = $Name -eq 'success' -or $Name -eq 'worker-exit'
    $lock = $null
    try {
        $app = Start-TestProcess $exe '--hold' $target
        Read-Status $app 'HOLDING'
        if ($Name -eq 'worker-exit') {
            $targetWorkers = New-Item -ItemType Directory -Path (Join-Path $target 'worker')
            $payloadWorkers = New-Item -ItemType Directory -Path (Join-Path $payload 'worker')
            $workerExe = Join-Path $targetWorkers.FullName 'SnapFusion.Worker.exe'
            Copy-Item -LiteralPath (Join-Path $qa '1.0.0.0.exe') -Destination $workerExe
            Copy-Item -LiteralPath (Join-Path $qa '1.0.1.0.exe') -Destination (Join-Path $payloadWorkers.FullName 'SnapFusion.Worker.exe')
            $lingeringChild = Start-TestProcess $workerExe "--worker $($app.Id)" $targetWorkers.FullName
            Read-Status $lingeringChild 'HOLDING'
        }
        $worker = Start-TestProcess $stagedHelper "--apply $($app.Id) $($app.StartTime.ToUniversalTime().Ticks)" $stage
        Read-Status $worker 'READY'
        Check (-not $app.HasExited) 'The updater stopped the old app before approval.'
        if ($Name -eq 'cancel') {
            $worker.StandardInput.Close()
            Check ($worker.WaitForExit(15000)) 'Cancelled helper failed to exit.'
            Check (-not $app.HasExited) 'Cancelling stopped the previous application.'
        } else {
            if ($Name -eq 'rollback') {
                $lock = [IO.File]::Open((Join-Path $target 'zz-last.txt'), 'Open', 'Read', 'Read')
            }
            $worker.StandardInput.WriteLine('COMMIT')
            $worker.StandardInput.Close()
            $app.StandardInput.WriteLine('exit')
            $app.StandardInput.Close()
            Check ($app.WaitForExit(5000)) 'The fixture failed to exit.'
            Check ($worker.WaitForExit(90000)) 'Timed out waiting for update.'
            if ($lock) { $lock.Dispose(); $lock = $null }
            Check (($worker.ExitCode -eq 0) -eq ($success)) "Unexpected updater result $($worker.ExitCode)"
            $deadline = [DateTime]::UtcNow.AddSeconds(8)
            while (-not [IO.File]::Exists($restarted) -and [DateTime]::UtcNow -lt $deadline) {
                Start-Sleep -Milliseconds 50
            }
            Check ([IO.File]::Exists($restarted)) "No restart occurred in $target"
            $record = [IO.File]::ReadAllLines($restarted)
            $expected = if ($success) { '1.0.1.0' } else { '1.0.0.0' }
            Check ($record[0] -ceq $expected) "Wrong running version $($record[0])"
            Check ($record[1] -eq $exe) "Wrong restart directory $($record[1])"
            $relaunch = Get-Process -Id ([int]$record[2]) -ErrorAction SilentlyContinue
            if ($relaunch) {
                try {
                    if ($relaunch.Path -eq $exe) { Check ($relaunch.WaitForExit(9000)) 'Fixture did not exit.' }
                } finally { $relaunch.Dispose() }
            }
        }
        $expectedEarly = if ($success) { 'upgraded' } else { 'original' }
        $expectedLate = if ($success) { 'new dependency' } else { 'old dependency' }
        Check ([IO.File]::ReadAllText((Join-Path $target 'early.txt')) -ceq $expectedEarly) 'Wrong early file.'
        Check ([IO.File]::ReadAllText((Join-Path $target 'zz-last.txt')) -ceq $expectedLate) 'Wrong late file.'
        Check ([IO.File]::Exists((Join-Path $target 'new-file.txt')) -eq ($success)) 'Unexpected added dependency state.'
        Check ([IO.File]::ReadAllText((Join-Path $target 'my-capture.txt')) -ceq 'keep personal file') 'User file changed.'
        if ($Name -eq 'startup-failure') {
            Check ([IO.File]::Exists((Join-Path $target 'new-version-started'))) 'New program never ran before rollback.'
        }
        if ($lingeringChild) {
            Check ($lingeringChild.HasExited) 'Worker was still running when replacement finished.'
            Check ([Diagnostics.FileVersionInfo]::GetVersionInfo($workerExe).FileVersion -ceq '1.0.1.0') 'Worker was not upgraded.'
        }
        Write-Output "PASS $Name"
    } finally {
        if ($lock) { $lock.Dispose() }
        if ($app) {
            if (-not $app.HasExited) { $app.StandardInput.Close(); $null = $app.WaitForExit(5000) }
            $app.Dispose()
        }
        if ($lingeringChild) { $null = $lingeringChild.WaitForExit(4000); $lingeringChild.Dispose() }
        if ($worker) { $worker.Dispose() }
    }
}

try {
    foreach ($version in '1.0.0.0', '1.0.1.0') {
        $source = Join-Path $qa 'Fixture.cs'
        [IO.File]::WriteAllText($source, $fixture.Replace('VERSION', $version))
        $output = Join-Path $qa ($version + '.exe')
        & $compiler /nologo /target:exe "/out:$output" $source
        Check ($LASTEXITCODE -eq 0) 'Fixture compilation failed.'
    }
    foreach ($scenario in 'success','cancel','rollback','startup-failure','worker-exit') { Test-Scenario $scenario }
} finally {
    $tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\')
    $resolved = [IO.Path]::GetFullPath($qa)
    if ([IO.Path]::GetDirectoryName($resolved) -eq $tempRoot -and
        [IO.Path]::GetFileName($resolved) -match '^SnapFusion-update-qa-[a-f0-9]{32}$') {
        # The restarted process holds only its own executable briefly. Never stop other processes.
        $deadline = [DateTime]::UtcNow.AddSeconds(10)
        do {
            try { [IO.Directory]::Delete($resolved, $true); break }
            catch [IO.IOException] { if ([DateTime]::UtcNow -ge $deadline) { throw }; Start-Sleep -Milliseconds 200 }
            catch [UnauthorizedAccessException] { if ([DateTime]::UtcNow -ge $deadline) { throw }; Start-Sleep -Milliseconds 200 }
        } while ($true)
    }
}
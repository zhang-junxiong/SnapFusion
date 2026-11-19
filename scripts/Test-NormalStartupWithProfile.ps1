param([Parameter(Mandatory)][string]$Executable,[Parameter(Mandatory)][string]$OutputRoot)
$ErrorActionPreference='Stop'
$repo=(Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$candidate=(Resolve-Path -LiteralPath $Executable).Path
if(-not $candidate.StartsWith((Join-Path $repo 'artifacts/packages/'),[StringComparison]::OrdinalIgnoreCase)){throw 'Only the local candidate is allowed.'}
if(Get-Process SnapFusion,SnapFusion.Worker,SnapFusion.Recording.Worker -ErrorAction SilentlyContinue){throw 'Existing application must be closed first.'}
$output=$ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputRoot)
if(Test-Path -LiteralPath $output){throw 'Use fresh evidence.'}
$local=[IO.Path]::GetFullPath([Environment]::GetFolderPath('LocalApplicationData'))
$profile=[IO.Path]::GetFullPath((Join-Path $local 'SnapFusion'))
$backup=[IO.Path]::GetFullPath((Join-Path $local ('SnapFusion.GuiBaseline.'+[Guid]::NewGuid().ToString('N'))))
if([IO.Path]::GetDirectoryName($profile) -ne $local -or [IO.Path]::GetDirectoryName($backup) -ne $local){throw 'Profile paths escaped the explicit application-data parent.'}
if(Test-Path -LiteralPath $backup){throw 'Backup destination exists.'}
function Snapshot([string]$path){
 $root=Get-Item -LiteralPath $path
 if($root.Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Profile root is a reparse point.'}
 $entries=@(Get-ChildItem -LiteralPath $path -Recurse -Force)
 if(@($entries|Where-Object {$_.Attributes -band [IO.FileAttributes]::ReparsePoint}).Count){throw 'Profile contains a reparse point.'}
 @($entries|Sort-Object FullName|ForEach-Object {[pscustomobject]@{Path=[IO.Path]::GetRelativePath($path,$_.FullName);Directory=$_.PSIsContainer;SHA256=if($_.PSIsContainer){$null}else{(Get-FileHash -LiteralPath $_.FullName).Hash}}})
}
$before=@(Snapshot $profile)
$beforeJson=ConvertTo-Json -InputObject $before -Depth 4 -Compress
$log=Join-Path $profile 'logs/diagnostics.jsonl'
$logHash=(Get-FileHash -LiteralPath $log).Hash
[void][IO.Directory]::CreateDirectory($output)
$before|ConvertTo-Json -Depth 4|Set-Content (Join-Path $output 'original-profile-manifest.json')
Move-Item -LiteralPath $profile -Destination $backup
try {
 foreach($mode in @('FileOutput','PinTopmost','PinOpacity','PinRecovery','CrashRecovery')){
  if(Test-Path -LiteralPath $profile){throw 'Previous check did not archive its owned profile.'}
  $run=@{Executable=$candidate;OutputDirectory=(Join-Path $output $mode);NoBuild=$true}
  if($mode -eq 'CrashRecovery'){$run['PinRecovery']=$true;$run['SimulateCrash']=$true}else{$run[$mode]=$true}
  & (Join-Path $repo 'scripts/Test-NormalStartup.ps1') @run *> (Join-Path $output ($mode+'.log'))
  if(Test-Path -LiteralPath $profile){throw 'Owned check left a profile; preserve for inspection.'}
  Write-Output "$mode completed; owned profile archived."
 }
} finally {
 if(Test-Path -LiteralPath $profile){throw "Original profile retained at $backup. Unexpected profile at $profile; nothing overwritten."}
 Move-Item -LiteralPath $backup -Destination $profile
 $after=@(Snapshot $profile)
 $same=$beforeJson -ceq (ConvertTo-Json -InputObject $after -Depth 4 -Compress)
 @{baselineHash=$logHash;restoredHash=(Get-FileHash -LiteralPath $log).Hash;restored=$same;allEntriesVerified=$true;entryCount=$before.Count;timestampUtc=[DateTimeOffset]::UtcNow}|ConvertTo-Json|Set-Content (Join-Path $output 'original-profile-restored.json')
 if(-not $same){throw 'Restored profile manifest differs.'}
}


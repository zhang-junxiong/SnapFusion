function Get-SnapFusionSourceStamp {
    param([string]$root)
    $utf8 = [Text.UTF8Encoding]::new($false)
    $result = [ordered]@{head=$null;exactCommit=$null;modified=$null;inputSha256=$null;fileCount=0}
    if (-not (Test-Path -LiteralPath (Join-Path $root '.git')) -or -not (Get-Command git -ErrorAction SilentlyContinue)) { return $result }
    $result.head = git -C $root rev-parse HEAD
    if ($LASTEXITCODE -ne 0) { throw 'Cannot read repository revision.' }
    $result.modified = [bool](git -C $root status --porcelain --untracked-files=normal)
    if ($LASTEXITCODE -ne 0) { throw 'Cannot read working tree state.' }
    if (-not $result.modified) { $result.exactCommit = $result.head }
    # Include untracked release inputs as well. A dirty workspace never inherits HEAD as its exact revision.
    $inputs = git -C $root -c core.quotepath=false ls-files --cached --others --exclude-standard -- src tools installer scripts docs examples third_party .github Directory.Build.props global.json NuGet.Config SnapFusion.slnx
    if ($LASTEXITCODE -ne 0) { throw 'Cannot enumerate release inputs.' }
    $lines = [Collections.Generic.List[string]]::new()
    foreach ($relative in ($inputs | Sort-Object -Unique -CaseSensitive)) {
        $full = Join-Path $root $relative
        if (Test-Path -LiteralPath $full -PathType Leaf) { $lines.Add("$((Get-FileHash -LiteralPath $full -Algorithm SHA256).Hash.ToLowerInvariant())  $relative") }
    }
    $lines.Sort([StringComparer]::Ordinal)
    $result.fileCount=$lines.Count
    $result.inputSha256=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($utf8.GetBytes(($lines -join "`n")+"`n"))).ToLowerInvariant()
    return $result
}

#Requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Directory,
    [switch]$RequireSignature,
    [string]$ExpectedThumbprint
)
$ErrorActionPreference = 'Stop'
$Directory=(Resolve-Path -LiteralPath $Directory).Path
$sumFile=Join-Path $Directory 'SHA256SUMS'
$signed=Test-Path -LiteralPath "$sumFile.p7s" -PathType Leaf
if (($RequireSignature -or $ExpectedThumbprint) -and -not $signed) { throw 'A signed SHA256SUMS is required.' }
if ($signed) {
    Add-Type -AssemblyName System.Security.Cryptography.Pkcs
    $cms = [Security.Cryptography.Pkcs.SignedCms]::new([Security.Cryptography.Pkcs.ContentInfo]::new([IO.File]::ReadAllBytes($sumFile)),$true)
    $cms.Decode([IO.File]::ReadAllBytes("$sumFile.p7s"))
    $cms.CheckSignature($false)
    if ($cms.SignerInfos.Count -ne 1 -or $cms.SignerInfos[0].DigestAlgorithm.Value -ne '2.16.840.1.101.3.4.2.1') {throw 'Expected a single SHA-256 signature.'}
    $identity=$cms.SignerInfos[0].Certificate
    $eku=@($identity.Extensions | Where-Object { $_.Oid.Value -eq '2.5.29.37' } | ForEach-Object { $_.EnhancedKeyUsages.Value })
    if ('1.3.6.1.5.5.7.3.3' -notin $eku -or ($ExpectedThumbprint -and $ExpectedThumbprint -ne $identity.Thumbprint)) {throw 'Unexpected signer.'}
}
function Test-SnapFusionPublisher([string]$File,[string]$Relative) {
    $sig=Get-AuthenticodeSignature -LiteralPath $File
    if ($sig.Status.ToString() -cne $metadata.authenticode -or
        ($signed -and ($sig.SignerCertificate.Thumbprint -ne $identity.Thumbprint -or -not $sig.TimeStamperCertificate))) {throw "Unexpected Authenticode signature on $Relative"}
    $item=$executables[$Relative]
    if (-not $item -or $item.status -cne $sig.Status.ToString() -or $item.sha256 -ne (Get-FileHash -LiteralPath $File -Algorithm SHA256).Hash) {throw "Binary inventory mismatch on $Relative"}
    $executables.Remove($Relative)
}

$expected=@{}
foreach ($line in [IO.File]::ReadAllLines($sumFile)) {
    if ($line -cnotmatch '^([0-9a-f]{64})  ([A-Za-z0-9][A-Za-z0-9._-]+)$') {throw 'Malformed checksum line.'}
    $name=$Matches[2];$hash=$Matches[1]
    if ($expected.ContainsKey($name) -or $name -in @('SHA256SUMS','SHA256SUMS.p7s')) {throw 'Duplicate or self-referencing checksum.'}
    $file=Get-Item -LiteralPath (Join-Path $Directory $name)
    if ($file.Name -cne $name -or $file.PSIsContainer -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
        $hash -ne (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash) {throw "Checksum mismatch for $name"}
    $expected.Add($name,$hash)
}
foreach ($item in Get-ChildItem -LiteralPath $Directory -Force) {
    if ($item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
        ($item.Name -notin @('SHA256SUMS','SHA256SUMS.p7s') -and -not $expected.ContainsKey($item.Name))) {throw "Unexpected release entry $($item.Name)"}
}
$manifests=@($expected.Keys|Where-Object { $_ -like '*.release.json' })
if ($manifests.Count -ne 1) { throw 'Release manifest missing or ambiguous.' }
$metadata=Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $Directory $manifests[0]) | ConvertFrom-Json -AsHashtable
$stem="SnapFusion-$($metadata.version)-win-x64"
if ($metadata.schemaVersion -ne 1 -or $manifests[0] -cne "$stem.release.json" -or $metadata.version -notmatch '^[0-9A-Za-z][0-9A-Za-z.-]*$' -or
    ($metadata.source.modified -and $metadata.source.exactCommit)) {throw 'Invalid release identity.'}
if ($signed) {
    if ($metadata.checksumSignature -ne 'SHA256SUMS.p7s' -or $metadata.authenticode -ne 'Valid' -or
        $metadata.publisherThumbprint -ne $identity.Thumbprint) {throw 'Signature manifest mismatch.'}
} elseif ($metadata.checksumSignature -ne 'Unsigned' -or $metadata.authenticode -ne 'NotSigned' -or $metadata.publisherThumbprint) {
    throw 'Unsigned release must be labeled unsigned.'
}
if (-not $expected.ContainsKey("$stem.spdx.json") -or -not $expected.ContainsKey("$stem.zip")) { throw 'Missing SBOM or offline package.' }
$spdx=Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $Directory "$stem.spdx.json") | ConvertFrom-Json -AsHashtable
if ($spdx.spdxVersion -ne 'SPDX-2.3' -or $spdx.files.Count -eq 0 -or $spdx.packages.Count -lt 2) {throw 'Empty or unexpected SBOM.'}
$executables=@{}
foreach ($binary in $metadata.executables) { $executables.Add($binary.file,$binary) }
$files=@{}
foreach ($entry in $spdx.files) { $files.Add($entry.fileName,$entry) }
$seen=@{$manifests[0]=$true}
$requiredExecutables = @('SnapFusion.exe','SnapFusion.Cli.exe','SnapFusion.UpdateHelper.exe','worker/SnapFusion.Worker.exe','recorder/SnapFusion.Recording.Worker.exe')
foreach ($entry in $metadata.assets) {
    $name=$entry.name
    if (-not $expected.ContainsKey($name) -or $entry.sha256 -cne $expected[$name] -or $entry.virusTotalLookup -cne "https://www.virustotal.com/gui/file/$($entry.sha256)") { throw "Unverified asset $name" }
    $seen.Add($name,$true)
    $full=Join-Path $Directory $name
    if ($entry.bytes -ne (Get-Item -LiteralPath $full).Length) { throw "Size mismatch for $name" }
    if ($name -ceq "$stem.spdx.json") {continue}
    if (-not $expected.ContainsKey("$name.sha256") -or [IO.File]::ReadAllText("$full.sha256").Trim() -cne "$($entry.sha256)  $name") { throw "Missing or invalid individual checksum for $name" }
    $seen.Add("$name.sha256",$true)
    if ($name -eq "$stem-setup.exe") { Test-SnapFusionPublisher $full $name;continue }
    if ($name.EndsWith('.sfd') -and $name.StartsWith("$stem.from-")) {continue}
    $edition=$entry.kind
    if (-not (($edition -eq 'offline' -and $name -ceq "$stem.zip") -or ($edition -eq 'lite' -and $name -ceq "$stem-lite.zip"))) {throw "Unknown asset $name"}
    $package=@($spdx.packages | Where-Object { $_.packageFileName -ceq $name })
    if ($package.Count -ne 1 -or $package[0].checksums[0].checksumValue -cne $entry.sha256) {throw 'SPDX package identity mismatch.'}
    $zip=[IO.Compression.ZipFile]::OpenRead($full)
    try {
        $found=@{}
        foreach($z in $zip.Entries) {
            if ($z.Name.Length -eq 0) { continue }
            $relative=$z.FullName.Replace('\','/')
            $found.Add($relative,$true)
            $record=$files["./$edition/$relative"]
            $checksum=@($record.checksums|Where-Object { $_.algorithm -eq 'SHA256' })
            if ($relative -match '(^[\\/]|:|(^|/)\.\.?(/|$))' -or $checksum.Count -ne 1) {throw "Invalid SBOM path: $relative"}
            $stream=$z.Open()
            try { $digest=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)) }
            finally { $stream.Dispose() }
            if ($digest -ne $checksum[0].checksumValue) { throw "SPDX file mismatch $relative" }
            $files.Remove("./$edition/$relative")
            if ($z.Name -like 'SnapFusion*.exe') {
                $tmp=Join-Path ([IO.Path]::GetTempPath()) ("SnapFusion-verify-"+[guid]::NewGuid().ToString('N')+".exe")
                [IO.Compression.ZipFileExtensions]::ExtractToFile($z,$tmp,$false)
                try { Test-SnapFusionPublisher $tmp "$edition/$relative" }
                finally { Remove-Item -LiteralPath $tmp -Force }
            }
        }
        foreach($required in $requiredExecutables) { if (-not $found.ContainsKey($required)) {throw "Missing $required"} }
        if (($edition -eq 'offline') -ne $found.ContainsKey('coreclr.dll')) {throw 'Incorrect runtime edition.'}
        $ocr=@($metadata.ocrModels|Where-Object {$_.StartsWith("$edition/") -and $found.ContainsKey($_.Substring($edition.Length+1))})
        if ($ocr.Count -eq 0 -or -not ($ocr -match 'Chinese') -or -not ($ocr -match '\.traineddata$')) {throw 'Missing OCR model inventory.'}
    } finally { $zip.Dispose() }
}
if ($files.Count -or $executables.Count -or $seen.Count -ne $expected.Count) {throw 'Manifest contains missing or extra items.'}
[pscustomobject]@{ Version=$metadata.version; Authenticode=$metadata.authenticode; Checksums=$metadata.checksumSignature;
    VerifiedFiles=$expected.Count; PayloadFiles=$spdx.files.Count; Components=$spdx.packages.Count; Directory=$Directory }

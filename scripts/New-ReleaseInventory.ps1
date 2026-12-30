#Requires -Version 7.2
param(
    [Parameter(Mandatory)][string]$Version,
    [Parameter(Mandatory)][string[]]$Assets,
    [Parameter(Mandatory)][string]$Directory,
    [string]$ExpectedInputSha256,
    [string]$CertificateThumbprint
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'ReleaseSigning.ps1')
. (Join-Path $PSScriptRoot 'ReleaseSource.ps1')
if ($Version -notmatch '^[0-9A-Za-z][0-9A-Za-z.-]*$' -or (Test-Path -LiteralPath $Directory)) { throw 'Choose a new inventory directory and valid version.' }
$root = Split-Path -Parent $PSScriptRoot
$Directory = [IO.Path]::GetFullPath($Directory)
$null = New-Item -ItemType Directory -Path $Directory
$utf8 = [Text.UTF8Encoding]::new($false)
$stem = "SnapFusion-$Version-win-x64"
$time = [DateTime]::UtcNow.ToString('yyyy-MM-ddTHH:mm:ssZ')
$signer = Get-SnapFusionSigner $CertificateThumbprint
$authenticode = if ($signer) { 'Valid' } else { 'NotSigned' }
$records = [Collections.Generic.List[object]]::new()
$checks = [Collections.Generic.List[string]]::new()
$files = [Collections.Generic.List[object]]::new()
$components = [Collections.Generic.List[object]]::new()
$relationships = [Collections.Generic.List[object]]::new()
$executables = [Collections.Generic.List[object]]::new()
$nuget = @{}
$models = [Collections.Generic.List[string]]::new()

function Get-ContentDigest([string]$Path) {
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
}
function Add-Artifact([string]$Path,[string]$Kind) {
    $name = [IO.Path]::GetFileName($Path)
    $digest = Get-ContentDigest $Path
    $checks.Add("$digest  $name")
    $records.Add([ordered]@{name=$name;kind=$Kind;bytes=(Get-Item -LiteralPath $Path).Length;sha256=$digest
        virusTotalLookup="https://www.virustotal.com/gui/file/$digest"})
}
function Add-Relation([string]$From,[string]$Relationship,[string]$To) {
    $relationships.Add(@{spdxElementId=$From;relationshipType=$Relationship;relatedSpdxElement=$To})
}
function Add-Payload([string]$Zip,[string]$Edition) {
    $base = [IO.Path]::ChangeExtension($Zip,$null)
    $folder = [IO.Path]::GetFullPath($base)
    $packageId = "SPDXRef-Package-$Edition"
    $sha1s = [Collections.Generic.List[string]]::new()
    $componentKeys = @{}
    $archive = [IO.Compression.ZipFile]::OpenRead($Zip)
    try {
        foreach ($entry in $archive.Entries) {
            if ($entry.Name.Length -eq 0) { continue }
            $relative = $entry.FullName.Replace('\','/')
            if ($relative -match '(^[\\/]|:|(^|/)\.\.?(/|$))') { throw "Unsafe archive path $relative" }
            $disk = Join-Path $folder $relative
            if ((Get-Item -LiteralPath $disk).Length -ne $entry.Length) { throw "Archive payload size mismatch: $relative" }
            $digest = Get-ContentDigest $disk
            $sha1 = (Get-FileHash -LiteralPath $disk -Algorithm SHA1).Hash.ToLowerInvariant()
            $sha1s.Add($sha1)
            $id = 'SPDXRef-File-' + ($files.Count + 1)
            $files.Add([ordered]@{SPDXID=$id;fileName="./$Edition/$relative";licenseConcluded='NOASSERTION';copyrightText='NOASSERTION'
                checksums=@(@{algorithm='SHA1';checksumValue=$sha1},@{algorithm='SHA256';checksumValue=$digest})})
            Add-Relation $packageId 'CONTAINS' $id
            if ($entry.Name -like 'SnapFusion*.exe') {
                $sig = Get-AuthenticodeSignature -LiteralPath $disk
                if ($sig.Status.ToString() -ne $authenticode -or ($signer -and $sig.SignerCertificate.Thumbprint -ne $signer.Thumbprint)) { throw "Unexpected signature: $relative" }
                $executables.Add([ordered]@{file="$Edition/$relative";sha256=$digest;status=$sig.Status.ToString()})
            }
            if ($entry.Name -match '(\.traineddata|\.onnx|\.Models\..+\.dll)$') { $models.Add("$Edition/$relative") }
            if ($entry.Name -like '*.deps.json') {
                $deps=Get-Content -Raw -Encoding UTF8 -LiteralPath $disk | ConvertFrom-Json -AsHashtable
                foreach ($key in $deps.libraries.Keys) {
                    if ($deps.libraries[$key].type -notin @('package','runtimepack') -or $componentKeys.ContainsKey($key)) { continue }
                    $componentKeys[$key]=$true
                    if (-not $nuget.ContainsKey($key)) {
                        $label,$number = $key -split '/',2
                        if ($deps.libraries[$key].type -eq 'runtimepack') { $label=$label.Substring('runtimepack.'.Length) }
                        $depId = 'SPDXRef-Nuget-' + ($nuget.Count+1)
                        $nuget[$key]=$depId
                        $components.Add([ordered]@{SPDXID=$depId;name=$label;versionInfo=$number;filesAnalyzed=$false
                            downloadLocation='NOASSERTION';licenseDeclared='NOASSERTION';licenseConcluded='NOASSERTION';copyrightText='NOASSERTION'
                            externalRefs=@(@{referenceCategory='PACKAGE-MANAGER';referenceType='purl';referenceLocator="pkg:nuget/$label@$number"})})
                    }
                    Add-Relation $packageId 'DEPENDS_ON' $nuget[$key]
                }
            }
        }
    } finally { $archive.Dispose() }
    # SPDX 2.3 defines the package verification code using sorted SHA-1 file digests.
    # SHA-256 covers each file, each archive and the published checksums separately.
    $sha1s.Sort([StringComparer]::Ordinal)
    $verification = [Convert]::ToHexString([Security.Cryptography.SHA1]::HashData($utf8.GetBytes($sha1s -join ''))).ToLowerInvariant()
    $components.Add([ordered]@{SPDXID=$packageId;name="SnapFusion $Edition";versionInfo=$Version;filesAnalyzed=$true
        downloadLocation='NOASSERTION';licenseDeclared='NOASSERTION';licenseConcluded='NOASSERTION';copyrightText='NOASSERTION'
        packageFileName=[IO.Path]::GetFileName($Zip);packageVerificationCode=@{packageVerificationCodeValue=$verification}
        checksums=@(@{algorithm='SHA256';checksumValue=(Get-ContentDigest $Zip)})})
    Add-Relation 'SPDXRef-DOCUMENT' 'DESCRIBES' $packageId
}

foreach ($path in $Assets) {
    $name=[IO.Path]::GetFileName($path)
    if ($name -notmatch '^[a-zA-Z0-9._-]+$' -or -not $name.StartsWith($stem,[StringComparison]::Ordinal)) {throw 'Unexpected release asset.'}
    $dest=Join-Path $Directory $name
    [IO.File]::Copy($path,$dest,$false)
    $kind=switch ([IO.Path]::GetExtension($path)) {
        '.zip' {
            $edition=if ($name -eq "$stem-lite.zip") {'lite'} else {'offline'}
            Add-Payload $path $edition
            $edition
        }
        '.exe' {
            $sig=Get-AuthenticodeSignature -LiteralPath $path
            if ($sig.Status.ToString() -ne $authenticode -or ($signer -and $sig.SignerCertificate.Thumbprint -ne $signer.Thumbprint)) {throw 'Unexpected installer signature.'}
            $executables.Add([ordered]@{file=$name;sha256=(Get-ContentDigest $path);status=$sig.Status.ToString()})
            'installer'
        }
        '.sfd' {'delta'}
        default {throw 'Unsupported asset type.'}
    }
    Add-Artifact $dest $kind
    $expected="$((Get-ContentDigest $dest))  $name"
    if ([IO.File]::ReadAllText("$path.sha256").Trim() -cne $expected) {throw "Stale individual checksum for $name"}
    [IO.File]::Copy("$path.sha256","$dest.sha256",$false)
    $checks.Add("$(Get-ContentDigest "$dest.sha256")  $name.sha256")
}
$sbom = Join-Path $Directory "$stem.spdx.json"
$spdx=[ordered]@{
    spdxVersion='SPDX-2.3';dataLicense='CC0-1.0';SPDXID='SPDXRef-DOCUMENT';name="$stem software inventory"
    documentNamespace="https://github.com/zhang-junxiong/SnapFusion/spdx/$([Guid]::NewGuid())"
    creationInfo=@{created=$time;creators=@("Tool: SnapFusion-release-$Version")}
    packages=$components;files=$files;relationships=$relationships
}
[IO.File]::WriteAllText($sbom,($spdx|ConvertTo-Json -Depth 16),$utf8)
Add-Artifact $sbom 'spdx'
$source=Get-SnapFusionSourceStamp $root
if ($ExpectedInputSha256 -and $source.inputSha256 -ne $ExpectedInputSha256) { throw 'Release inputs changed during packaging. Build again from a stable source tree.' }
$ci=if ($env:GITHUB_ACTIONS -eq 'true' -and $source.exactCommit -and $env:GITHUB_SHA -eq $source.exactCommit) {
    "https://github.com/$env:GITHUB_REPOSITORY/actions/runs/$env:GITHUB_RUN_ID"
} else { $null }
$metadata=[ordered]@{
    schemaVersion=1;version=$Version;platform='win-x64';builtUtc=$time;source=$source;workflowRun=$ci
    sdkVersion=(Get-Content (Join-Path $root 'global.json') -Raw|ConvertFrom-Json).sdk.version
    authenticode=$authenticode;publisherThumbprint=$CertificateThumbprint
    checksumSignature=$(if($signer){'SHA256SUMS.p7s'}else{'Unsigned'})
    virusTotal='Digest lookup only. No file submitted, no scan verdict asserted.'
    executables=$executables;ocrModels=$models;assets=$records
}
$manifest=Join-Path $Directory "$stem.release.json"
[IO.File]::WriteAllText($manifest,($metadata|ConvertTo-Json -Depth 16),$utf8)
$checks.Add("$(Get-ContentDigest $manifest)  $stem.release.json")
$checks.Sort([StringComparer]::Ordinal)
$sumFile=Join-Path $Directory 'SHA256SUMS'
[IO.File]::WriteAllText($sumFile,($checks -join "`n")+"`n",$utf8)
Protect-SnapFusionChecksums -File $sumFile -Thumbprint $CertificateThumbprint

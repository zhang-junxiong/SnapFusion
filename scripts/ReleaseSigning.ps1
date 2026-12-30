# Private keys always stay in the current user's certificate provider.
function Get-SnapFusionSigner {
    param([string]$Thumbprint)
    if (-not $Thumbprint) { return $null }
    if ($Thumbprint -notmatch '^[a-fA-F0-9]{40}$') { throw 'Invalid code signing certificate thumbprint.' }
    $cert = Get-Item -LiteralPath "Cert:\CurrentUser\My\$Thumbprint" -ErrorAction Stop
    if (-not $cert.HasPrivateKey -or $cert.NotBefore -gt (Get-Date) -or $cert.NotAfter -lt (Get-Date) -or
        '1.3.6.1.5.5.7.3.3' -notin $cert.EnhancedKeyUsageList.ObjectId) {
        throw 'A current certificate with the Code Signing EKU and its private key is required.'
    }
    return $cert
}

function Protect-SnapFusionExecutable {
    param([Parameter(Mandatory)][string]$File,[string]$Thumbprint,[string]$SignToolPath,[string]$TimestampUrl)
    $cert = Get-SnapFusionSigner $Thumbprint
    if (-not $cert) {
        if ((Get-AuthenticodeSignature -LiteralPath $File).Status -ne 'NotSigned') {
            throw "Unexpected existing publisher signature on $File"
        }
        return
    }
    if ($TimestampUrl -notmatch '^https?://[^\s]+$') { throw 'Supply a trusted RFC 3161 timestamp URL.' }
    if (-not $SignToolPath) { $SignToolPath = (Get-Command signtool.exe -ErrorAction Stop).Source }
    & $SignToolPath sign /sha1 $cert.Thumbprint /s My /fd SHA256 /tr $TimestampUrl /td SHA256 $File
    if ($LASTEXITCODE -ne 0) { throw "Authenticode signing failed for $File" }
    & $SignToolPath verify /pa /all /tw $File
    if ($LASTEXITCODE -ne 0) { throw "SignTool verification failed for $File" }
    $sig = Get-AuthenticodeSignature -LiteralPath $File
    if ($sig.Status -ne 'Valid' -or $sig.SignerCertificate.Thumbprint -ne $cert.Thumbprint -or -not $sig.TimeStamperCertificate) {
        throw "Publisher or timestamp verification failed for $File"
    }
}

function Protect-SnapFusionChecksums {
    param([Parameter(Mandatory)][string]$File,[string]$Thumbprint)
    $cert = Get-SnapFusionSigner $Thumbprint
    if (-not $cert) { return }
    Add-Type -AssemblyName System.Security.Cryptography.Pkcs
    $content = [System.Security.Cryptography.Pkcs.ContentInfo]::new([IO.File]::ReadAllBytes($File))
    $cms = [System.Security.Cryptography.Pkcs.SignedCms]::new($content, $true)
    $signer = [System.Security.Cryptography.Pkcs.CmsSigner]::new($cert)
    $signer.IncludeOption = [Security.Cryptography.X509Certificates.X509IncludeOption]::ExcludeRoot
    $signer.DigestAlgorithm = [Security.Cryptography.Oid]::new('2.16.840.1.101.3.4.2.1')
    $cms.ComputeSignature($signer, $true)
    $cms.CheckSignature($false)
    $stream = [IO.File]::Open("$File.p7s",[IO.FileMode]::CreateNew,[IO.FileAccess]::Write)
    try { $data=$cms.Encode(); $stream.Write($data,0,$data.Length) } finally { $stream.Dispose() }
}

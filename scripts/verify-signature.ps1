param([Parameter(Mandatory)][string]$Version)
$ErrorActionPreference = 'Stop'
$dll = Get-Item -LiteralPath "$PSScriptRoot/../signed/FanControl.NzxtHub.dll"
$sig = Get-AuthenticodeSignature -LiteralPath $dll.FullName
if ($sig.Status -ne 'Valid' -or $sig.SignatureType -ne 'Authenticode') {
    throw "Invalid embedded Authenticode signature ($($sig.Status))"
}
$publisher = $sig.SignerCertificate.GetNameInfo('SimpleName', $false)
if ($publisher -ne 'SignPath Foundation') { throw "Unexpected publisher $publisher" }
if (!$sig.TimeStamperCertificate) { throw 'Missing Authenticode timestamp' }
$info = $dll.VersionInfo
if ($info.ProductName -cne 'FanControl.NzxtHub' -or $info.OriginalFilename -cne $dll.Name -or
    $info.ProductVersion -cne $Version) { throw 'Signed plugin metadata mismatch' }
Write-Host "Verified $publisher signature for $Version"

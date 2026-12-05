<#
.SYNOPSIS
Signs files with Azure Artifact Signing and checks that Windows accepts each signature.

.DESCRIPTION
Runs SignTool with the Artifact Signing plug-in (the "dlib"), which asks the signing service to sign
each file's digest. The signing key stays in Microsoft's hardware; nothing secret is on this machine.
The plug-in signs in with whatever Azure sign-in is available (in a release build, the GitHub
workflow's short-lived sign-in; locally, `az login`).

Every file is time-stamped, so its signature stays valid after the short-lived certificate expires.
After signing, each file's signature is read back; any file Windows does not report as validly signed
fails the run.

.EXAMPLE
./Invoke-CodeSigning.ps1 -File ./stage/SnoopMCP.Host.exe -MetadataPath ./metadata.json `
    -SignToolPath ./signtool.exe -DlibPath ./Azure.CodeSigning.Dlib.dll
#>
param(
    [Parameter(Mandatory)]
    [string[]]$File,

    # JSON naming the signing account: Endpoint, CodeSigningAccountName, CertificateProfileName.
    [Parameter(Mandatory)]
    [string]$MetadataPath,

    [Parameter(Mandatory)]
    [string]$SignToolPath,

    # Azure.CodeSigning.Dlib.dll from the Microsoft.ArtifactSigning.Client package.
    [Parameter(Mandatory)]
    [string]$DlibPath,

    [string]$TimestampUrl = 'http://timestamp.acs.microsoft.com',

    # Issuer of Artifact Signing's public-trust certificates ("Microsoft ID Verified CS ... CA").
    [string]$ExpectedIssuer = '*CN=Microsoft ID Verified*'
)
$ErrorActionPreference = 'Stop'

foreach ($path in @($MetadataPath, $SignToolPath, $DlibPath) + $File) {
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { throw "Signing input not found: $path" }
}

Write-Host "Signing $($File.Count) file(s) with Artifact Signing."
& $SignToolPath sign /v /fd SHA256 /tr $TimestampUrl /td SHA256 /dlib $DlibPath /dmdf $MetadataPath @File
if ($LASTEXITCODE -ne 0) { throw "SignTool failed with exit code $LASTEXITCODE." }

# When SignTool cannot load the plug-in it falls back to certificates in this machine's store, and with
# exactly one match it signs with that (seen 2026-12-05: a bad plug-in path made SignTool list this PC's
# own certificates). Require the Artifact Signing issuer so a local certificate can never pass.
$failures = @(foreach ($path in $File) {
    $signature = Get-AuthenticodeSignature -LiteralPath $path
    if ($signature.Status -ne 'Valid') {
        "$path : $($signature.Status) $($signature.StatusMessage)"
    }
    elseif ($signature.SignerCertificate.Issuer -notlike $ExpectedIssuer) {
        "$path : signed by '$($signature.SignerCertificate.Issuer)', not Artifact Signing"
    }
})
if ($failures.Count -gt 0) {
    throw "Windows does not accept these signatures:`n$($failures -join "`n")"
}

$signer = (Get-AuthenticodeSignature -LiteralPath $File[0]).SignerCertificate.Subject
Write-Host "Signed and verified $($File.Count) file(s). Signer: $signer"

$ErrorActionPreference = "Stop"
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$principal = New-Object Security.Principal.WindowsPrincipal($identity)
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw "Run this script from an elevated PowerShell prompt."
}

$certificate = Get-ChildItem Cert:\LocalMachine\My |
    Where-Object {
        $_.Subject -eq "CN=10.10.1.153" -and
        $_.HasPrivateKey -and
        $_.NotBefore -le (Get-Date) -and
        $_.NotAfter -gt (Get-Date) -and
        $_.DnsNameList.Unicode -contains "10.10.1.153" -and
        @($_.Extensions | Where-Object {
            $_.Oid.Value -eq "2.5.29.37" -and $_.Format($false).Contains("1.3.6.1.5.5.7.3.1")
        }).Count -gt 0
    } |
    Sort-Object NotAfter -Descending |
    Select-Object -First 1

if (-not $certificate) {
    $certificate = New-SelfSignedCertificate `
        -Type Custom `
        -Subject "CN=10.10.1.153" `
        -KeyAlgorithm RSA `
        -KeyLength 2048 `
        -Provider "Microsoft Software Key Storage Provider" `
        -KeyUsage DigitalSignature, KeyEncipherment `
        -CertStoreLocation "Cert:\LocalMachine\My" `
        -HashAlgorithm SHA256 `
        -KeyExportPolicy NonExportable `
        -NotAfter (Get-Date).AddYears(3) `
        -TextExtension @(
            "2.5.29.37={text}1.3.6.1.5.5.7.3.1",
            "2.5.29.17={text}IPAddress=10.10.1.153")
}

$sha256 = [Security.Cryptography.SHA256]::Create()
$pin = [BitConverter]::ToString($sha256.ComputeHash($certificate.RawData)).Replace("-", "")
[pscustomobject]@{
    Thumbprint = $certificate.Thumbprint
    Sha256Pin = $pin
    NotAfter = $certificate.NotAfter
} | Format-List

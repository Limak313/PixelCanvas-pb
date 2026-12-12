# Generate a local self-signed Authenticode certificate for testing the signing pipeline.
# NOTE: Self-signed certificates are NOT trusted by Windows SmartScreen; use a trusted CA (OV/EV) cert for public releases.
param(
    [string]$Subject = 'CN=PixelCanvas Development, O=Limak313, C=CN',
    [string]$Password = '',
    [int]$ValidYears = 3,
    [switch]$Force
)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$version = [string]([xml](Get-Content -LiteralPath (Join-Path $projectRoot 'Directory.Build.props'))).Project.PropertyGroup.Version
$signingDir = Join-Path $projectRoot '.signing'
$pfxPath = Join-Path $signingDir 'PixelCanvas-Dev.pfx'
$cerPath = Join-Path $signingDir 'PixelCanvas-Dev.cer'
$passwordPath = Join-Path $signingDir 'password.txt'

if ((Test-Path -LiteralPath $pfxPath) -and -not $Force) {
    throw "Certificate already exists: $pfxPath (pass -Force to regenerate)."
}
New-Item -ItemType Directory -Path $signingDir -Force | Out-Null

if ([string]::IsNullOrWhiteSpace($Password)) {
    $Password = ([guid]::NewGuid().ToString('N') + [guid]::NewGuid().ToString('N').Substring(0, 8))
}

$rsa = [System.Security.Cryptography.RSA]::Create(3072)
try {
    $request = [System.Security.Cryptography.X509Certificates.CertificateRequest]::new(
        $Subject,
        $rsa,
        [System.Security.Cryptography.HashAlgorithmName]::SHA256,
        [System.Security.Cryptography.RSASignaturePadding]::Pkcs1)

    $request.CertificateExtensions.Add(
        [System.Security.Cryptography.X509Certificates.X509BasicConstraintsExtension]::new($false, $false, 0, $true))
    $request.CertificateExtensions.Add(
        [System.Security.Cryptography.X509Certificates.X509KeyUsageExtension]::new(
            [System.Security.Cryptography.X509Certificates.X509KeyUsageFlags]::DigitalSignature, $true))
    $ekuOids = New-Object System.Security.Cryptography.OidCollection
    $ekuOids.Add([System.Security.Cryptography.Oid]::new('1.3.6.1.5.5.7.3.3')) | Out-Null
    $request.CertificateExtensions.Add(
        [System.Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension]::new($ekuOids, $false))

    $cert = $request.CreateSelfSigned((Get-Date).AddDays(-1), (Get-Date).AddYears($ValidYears))
    $pfxBytes = $cert.Export([System.Security.Cryptography.X509Certificates.X509ContentType]::Pfx, $Password)
    [System.IO.File]::WriteAllBytes($pfxPath, $pfxBytes)
    $cerBytes = $cert.Export([System.Security.Cryptography.X509Certificates.X509ContentType]::Cert)
    [System.IO.File]::WriteAllBytes($cerPath, $cerBytes)
} finally {
    $rsa.Dispose()
}

Set-Content -LiteralPath $passwordPath -Value $Password -Encoding ascii
$acl = Get-Acl -LiteralPath $passwordPath
$acl.SetAccessRuleProtection($true, $false)
$rule = New-Object System.Security.AccessControl.FileSystemAccessRule(
    [System.Security.Principal.WindowsIdentity]::GetCurrent().Name,
    'FullControl', 'Allow')
$acl.SetAccessRule($rule)
Set-Acl -LiteralPath $passwordPath -AclObject $acl

Write-Host 'Self-signed development certificate created.'
Write-Host "  Subject   : $($cert.Subject)"
Write-Host "  Thumbprint: $($cert.Thumbprint)"
Write-Host "  Expires   : $($cert.NotAfter.ToString('yyyy-MM-dd'))"
Write-Host "  PFX       : $pfxPath"
Write-Host "  CER       : $cerPath"
Write-Host "  Password  : $passwordPath (local only; gitignored)"
Write-Host ''
Write-Host 'Example signing command:'
Write-Host "  .\build\installer\build-installer.ps1 -PackageRoot PixelCanvas-Agent-$version-win-x64 -Rid win-x64 ``"
Write-Host "    -SignPfxPath '$pfxPath' -SignPfxPassword (Get-Content '$passwordPath' -Raw).Trim() -NoTimestamp"

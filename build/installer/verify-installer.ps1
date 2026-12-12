# Verify installer version metadata, Authenticode signature consistency, SHA-256 sidecar,
# and (on matching host architecture) silent install/uninstall + App Paths / Uninstall registry lifecycle.
param(
    [string]$SetupPath = '',
    [ValidateSet('win-x64', 'win-arm64')]
    [string]$Rid = 'win-x64',
    [switch]$SkipInstall,
    [switch]$KeepInstall,
    [switch]$RequireSignature
)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$version = [string]([xml](Get-Content -LiteralPath (Join-Path $projectRoot 'Directory.Build.props'))).Project.PropertyGroup.Version
if ([string]::IsNullOrWhiteSpace($SetupPath)) { $SetupPath = Join-Path $projectRoot "PixelCanvas-$version-$Rid-setup.exe" }
$SetupPath = (Resolve-Path -LiteralPath $SetupPath).Path

function Assert($condition, $message) {
    if (-not $condition) { throw $message }
}

$info = (Get-Item -LiteralPath $SetupPath).VersionInfo
Write-Host ("Installer: {0} ({1:N1} MB)" -f $SetupPath, ((Get-Item $SetupPath).Length / 1MB))
$productName = ([string]$info.ProductName).Trim()
$companyName = ([string]$info.CompanyName).Trim()
$productVersion = ([string]$info.ProductVersion).Trim()
$fileDescription = ([string]$info.FileDescription).Trim()
Write-Host ("Metadata: File={0} Product={1} Company={2} Desc={3}" -f $info.FileVersion, $productVersion, $companyName, $fileDescription)
Assert ($productName -eq 'PixelCanvas') "Unexpected ProductName: $productName"
Assert ($companyName -eq 'Limak313') "Unexpected CompanyName: $companyName"
Assert ($productVersion -eq $version) "Unexpected ProductVersion: $productVersion"
Assert ($fileDescription -eq "PixelCanvas $version Setup") "Unexpected FileDescription: $fileDescription"

$signature = Get-AuthenticodeSignature -LiteralPath $SetupPath
Write-Host "Authenticode: $($signature.Status)"
$signerThumbprint = $null
if ($null -ne $signature.SignerCertificate) { $signerThumbprint = $signature.SignerCertificate.Thumbprint }
if ($RequireSignature) {
    Assert ($signature.Status -eq 'Valid') "Signature verification failed: $($signature.Status)"
    Assert ($null -ne $signerThumbprint) 'Installer has no signer certificate.'
}

$checksumPath = "$SetupPath.sha256"
if (Test-Path -LiteralPath $checksumPath) {
    $expected = (Get-Content -LiteralPath $checksumPath -Raw).Trim().Split(' ')[0]
    $actual = (Get-FileHash -Algorithm SHA256 -LiteralPath $SetupPath).Hash.ToLowerInvariant()
    Assert ($expected -eq $actual) 'SHA-256 checksum mismatch.'
    Write-Host "SHA-256: $actual"
} else {
    Write-Warning 'No .sha256 sidecar found; skipping checksum check.'
}

if ($SkipInstall) {
    Write-Host 'Skipped silent install/uninstall lifecycle check.'
    return
}

$hostArch = $env:PROCESSOR_ARCHITECTURE
if ($Rid -eq 'win-arm64' -and $hostArch -ne 'ARM64') {
    Write-Warning "Host architecture is $hostArch; skipping arm64 silent install/uninstall."
    return
}

$installDir = Join-Path $env:TEMP ("pc-installer-verify-" + [guid]::NewGuid().ToString('N'))
$logPath = Join-Path $env:TEMP ("pc-installer-verify-" + [guid]::NewGuid().ToString('N') + '.log')
$installed = $false
$assocExtKey = 'HKCU:\Software\Classes\.pxproj'
$previousDefault = (Get-ItemProperty -LiteralPath $assocExtKey -ErrorAction SilentlyContinue).'(default)'
$openWithKey = Join-Path $assocExtKey 'OpenWithProgids'
try {
    Write-Host "Silent install to temp dir: $installDir"
    $installArgs = @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', "/DIR=$installDir", "/LOG=$logPath")
    $process = Start-Process -FilePath $SetupPath -ArgumentList $installArgs -Wait -PassThru
    Assert ($process.ExitCode -eq 0) "Installer exit code: $($process.ExitCode); log: $logPath"
    $installed = $true

    foreach ($relative in @('app\PixelCanvas.exe', 'server\PixelCanvas.Mcp.exe', 'README.md', 'MCP.md', 'unins000.exe')) {
        Assert (Test-Path -LiteralPath (Join-Path $installDir $relative)) "Missing installed file: $relative"
    }

    $appSignature = Get-AuthenticodeSignature -LiteralPath (Join-Path $installDir 'app\PixelCanvas.exe')
    $serverSignature = Get-AuthenticodeSignature -LiteralPath (Join-Path $installDir 'server\PixelCanvas.Mcp.exe')
    Write-Host "Installed signatures: app=$($appSignature.Status), mcp=$($serverSignature.Status)"
    if ($null -ne $signerThumbprint) {
        Assert ($null -ne $appSignature.SignerCertificate) 'Installed PixelCanvas.exe is not signed.'
        Assert ($null -ne $serverSignature.SignerCertificate) 'Installed PixelCanvas.Mcp.exe is not signed.'
        Assert ($appSignature.SignerCertificate.Thumbprint -eq $signerThumbprint) 'App signer does not match installer signer.'
        Assert ($serverSignature.SignerCertificate.Thumbprint -eq $signerThumbprint) 'MCP signer does not match installer signer.'
    }
    if ($RequireSignature) {
        Assert ($appSignature.Status -eq 'Valid') "Installed app signature invalid: $($appSignature.Status)"
        Assert ($serverSignature.Status -eq 'Valid') "Installed MCP signature invalid: $($serverSignature.Status)"
    }

    $appPathKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\App Paths\PixelCanvas.exe'
    $appPath = (Get-ItemProperty -LiteralPath $appPathKey -ErrorAction SilentlyContinue).'(default)'
    Assert ($appPath -eq (Join-Path $installDir 'app\PixelCanvas.exe')) "App Paths does not point to install dir: $appPath"

    $assocProgId = (Get-ItemProperty -LiteralPath $assocExtKey -ErrorAction SilentlyContinue).'(default)'
    Assert ($assocProgId -eq $previousDefault) '.pxproj default changed during install.'
    Assert ((Get-Item -LiteralPath $openWithKey).GetValueNames() -contains 'PixelCanvas.Project') 'Missing Open With entry.'

    $assocCmdKey = 'HKCU:\Software\Classes\PixelCanvas.Project\shell\open\command'
    $assocCmd = (Get-ItemProperty -LiteralPath $assocCmdKey -ErrorAction SilentlyContinue).'(default)'
    $expectedCmd = "`"$(Join-Path $installDir 'app\PixelCanvas.exe')`" `"%1`""
    Assert ($assocCmd -eq $expectedCmd) "Unexpected .pxproj open command: $assocCmd"

    $uninstallKey = Get-ChildItem 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall' -ErrorAction SilentlyContinue |
        ForEach-Object { Get-ItemProperty $_.PSPath -ErrorAction SilentlyContinue } |
        Where-Object { $_.DisplayName -eq 'PixelCanvas' -and $_.UninstallString -like "*$installDir*" } |
        Select-Object -First 1
    Assert ($null -ne $uninstallKey) 'Uninstall registry entry missing or path mismatch.'

    $uninstaller = Join-Path $installDir 'unins000.exe'
    Write-Host 'Silent uninstall...'
    $uninstallArgs = @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART')
    $uninstallProcess = Start-Process -FilePath $uninstaller -ArgumentList $uninstallArgs -Wait -PassThru
    Assert ($uninstallProcess.ExitCode -eq 0) "Uninstaller exit code: $($uninstallProcess.ExitCode)"

    $deadline = (Get-Date).AddSeconds(30)
    while ((Get-Date) -lt $deadline -and (Test-Path -LiteralPath (Join-Path $installDir 'app\PixelCanvas.exe'))) {
        Start-Sleep -Milliseconds 500
    }
    Assert (-not (Test-Path -LiteralPath (Join-Path $installDir 'app\PixelCanvas.exe'))) 'app\PixelCanvas.exe still exists after uninstall.'
    Assert (-not (Test-Path -LiteralPath $appPathKey)) 'App Paths registry key still exists after uninstall.'
    Assert (-not (Test-Path -LiteralPath 'HKCU:\Software\Classes\PixelCanvas.Project')) 'PixelCanvas.Project ProgID key still exists after uninstall.'
    Assert ((Get-ItemProperty -LiteralPath $assocExtKey -ErrorAction SilentlyContinue).'(default)' -eq $previousDefault) '.pxproj default changed during uninstall.'
    if (Test-Path -LiteralPath $openWithKey) {
        Assert ((Get-Item -LiteralPath $openWithKey).GetValueNames() -notcontains 'PixelCanvas.Project') 'Open With entry still exists.'
        $remaining = Get-Item -LiteralPath $openWithKey
        Assert ($remaining.ValueCount -gt 0 -or $remaining.SubKeyCount -gt 0) 'Empty OpenWithProgids key left after uninstall.'
    }
    Write-Host 'Installer lifecycle verification passed.'
} finally {
    if ($installed -and -not $KeepInstall -and (Test-Path -LiteralPath (Join-Path $installDir 'unins000.exe'))) {
        try { Start-Process -FilePath (Join-Path $installDir 'unins000.exe') -ArgumentList @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART') -Wait | Out-Null } catch { }
    }
    if (-not $KeepInstall -and (Test-Path -LiteralPath $installDir)) {
        Remove-Item -LiteralPath $installDir -Recurse -Force -ErrorAction SilentlyContinue
    }
    if (Test-Path -LiteralPath $logPath) { Write-Host "Install log: $logPath" }
}

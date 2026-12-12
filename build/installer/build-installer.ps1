# Build a self-contained Windows installer (.exe) using Inno Setup 6 and write its .sha256 sidecar.
# Supports optional Authenticode signing via PFX file, Base64 secret, or certificate thumbprint.
param(
    [string]$PackageRoot = '',
    [string]$OutputPath = '',
    [ValidateSet('win-x64', 'win-arm64')]
    [string]$Rid = 'win-x64',
    [switch]$KeepPackage,
    [string]$SignPfxPath = '',
    [string]$SignPfxPassword = '',
    [string]$SignThumbprint = '',
    [string]$TimestampUrl = '',
    [switch]$NoTimestamp,
    [switch]$RequireSignature
)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$buildDir = Join-Path $PSScriptRoot '_build'
$tempBase = 'pc-installer-payload'

[xml]$props = Get-Content -LiteralPath (Join-Path $projectRoot 'Directory.Build.props')
$version = [string]$props.Project.PropertyGroup.Version
if ([string]::IsNullOrWhiteSpace($version)) { throw 'Directory.Build.props does not define Version.' }
if ([string]::IsNullOrWhiteSpace($OutputPath)) { $OutputPath = Join-Path $projectRoot "PixelCanvas-$version-$Rid-setup.exe" }
if (-not [System.IO.Path]::IsPathRooted($OutputPath)) { $OutputPath = Join-Path $projectRoot $OutputPath }
$targetArch = if ($Rid -eq 'win-arm64') { 'arm64' } else { 'x64compatible' }
$versionInfoVersion = if (($version.Split('.').Count) -eq 3) { "$version.0" } else { $version }
if ([string]::IsNullOrWhiteSpace($TimestampUrl)) { $TimestampUrl = 'http://timestamp.digicert.com' }
if ([string]::IsNullOrWhiteSpace($SignPfxPath)) { $SignPfxPath = $env:PIXELCANVAS_SIGN_PFX }
if ([string]::IsNullOrWhiteSpace($SignPfxPassword)) { $SignPfxPassword = $env:PIXELCANVAS_SIGN_PFX_PASSWORD }
if ([string]::IsNullOrWhiteSpace($SignThumbprint)) { $SignThumbprint = $env:PIXELCANVAS_SIGN_THUMBPRINT }

$cleanup = [System.Collections.Generic.List[string]]::new()

function Find-Iscc {
    foreach ($path in @(
        (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe'),
        (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'),
        (Join-Path $env:ProgramFiles 'Inno Setup 6\ISCC.exe'))) {
        if (Test-Path -LiteralPath $path) { return $path }
    }
    $cmd = Get-Command iscc.exe -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    throw 'Inno Setup 6 (ISCC.exe) not found. Install it first (e.g., winget install JRSoftware.InnoSetup or choco install innosetup).'
}

function Find-SignTool {
    $cmd = Get-Command signtool.exe -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    $kits = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\bin'
    if (Test-Path -LiteralPath $kits) {
        $candidate = Get-ChildItem -LiteralPath $kits -Directory |
            Sort-Object Name -Descending |
            ForEach-Object { Join-Path $_.FullName 'x64\signtool.exe' } |
            Where-Object { Test-Path -LiteralPath $_ } |
            Select-Object -First 1
        if ($candidate) { return $candidate }
    }
    return $null
}

function Invoke-SignFile {
    param([string]$Path, [string]$SignToolPath, [string]$PfxPath, [string]$PfxPassword, [string]$Thumbprint)
    if (-not (Test-Path -LiteralPath $Path)) { throw "File to sign not found: $Path" }
    $signArgs = @('sign', '/fd', 'SHA256')
    if (-not [string]::IsNullOrWhiteSpace($PfxPath)) {
        $signArgs += @('/f', (Resolve-Path -LiteralPath $PfxPath).Path)
        if (-not [string]::IsNullOrWhiteSpace($PfxPassword)) { $signArgs += @('/p', $PfxPassword) }
    } elseif (-not [string]::IsNullOrWhiteSpace($Thumbprint)) {
        $signArgs += @('/sha1', $Thumbprint)
    } else {
        throw 'No signing certificate supplied.'
    }
    if (-not $NoTimestamp) { $signArgs += @('/tr', $TimestampUrl, '/td', 'SHA256') }
    $signArgs += $Path
    & $SignToolPath @signArgs
    if ($LASTEXITCODE -ne 0) { throw "signtool failed for: $Path" }
    $sig = Get-AuthenticodeSignature -LiteralPath $Path
    if ($null -eq $sig.SignerCertificate) { throw "No signer certificate present after signing: $Path" }
    if ($RequireSignature -and $sig.Status -ne 'Valid') {
        throw "Signature validation failed for $Path ($($sig.Status))."
    }
    Write-Host "Signed: $([System.IO.Path]::GetFileName($Path)) ($($sig.Status))"
}

try {
    if ([string]::IsNullOrWhiteSpace($SignPfxPath) -and -not [string]::IsNullOrWhiteSpace($env:PIXELCANVAS_SIGN_PFX_BASE64)) {
        $pfxBytes = [Convert]::FromBase64String($env:PIXELCANVAS_SIGN_PFX_BASE64)
        $SignPfxPath = Join-Path $env:TEMP ("pixelcanvas-sign-" + [guid]::NewGuid().ToString('N') + '.pfx')
        [System.IO.File]::WriteAllBytes($SignPfxPath, $pfxBytes)
        $cleanup.Add($SignPfxPath)
    }

    $signingEnabled = (-not [string]::IsNullOrWhiteSpace($SignPfxPath)) -or (-not [string]::IsNullOrWhiteSpace($SignThumbprint))
    if ($RequireSignature -and -not $signingEnabled) {
        throw '-RequireSignature is set, but no PFX, thumbprint, or PIXELCANVAS_SIGN_PFX_BASE64 was provided.'
    }

    if ([string]::IsNullOrWhiteSpace($PackageRoot)) {
        foreach ($path in @((Join-Path $projectRoot $tempBase), (Join-Path $projectRoot "$tempBase.zip"), (Join-Path $projectRoot "$tempBase-build"))) {
            if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path -Recurse -Force }
        }
        & (Join-Path $projectRoot 'build\package-mcp.ps1') -Mode Bundle -PackageName $tempBase -Rid $Rid -NoPlugin
        if ($LASTEXITCODE -ne 0) { throw 'Failed to generate self-contained bundle payload.' }
        $PackageRoot = Join-Path $projectRoot $tempBase
        if (-not $KeepPackage) {
            foreach ($tempPath in @($PackageRoot, (Join-Path $projectRoot "$tempBase.zip"), (Join-Path $projectRoot "$tempBase-build"))) {
                $cleanup.Add($tempPath)
            }
        }
    }

    if (-not [System.IO.Path]::IsPathRooted($PackageRoot)) { $PackageRoot = Join-Path $projectRoot $PackageRoot }
    if (-not (Test-Path -LiteralPath $PackageRoot)) { throw "Package directory not found: $PackageRoot" }
    $PackageRoot = (Resolve-Path -LiteralPath $PackageRoot).Path

    $requiredFiles = @('app\PixelCanvas.exe', 'server\PixelCanvas.Mcp.exe', 'README.md', 'MCP.md')
    foreach ($relative in $requiredFiles) {
        if (-not (Test-Path -LiteralPath (Join-Path $PackageRoot $relative))) { throw "Package missing required file: $relative" }
    }

    New-Item -ItemType Directory -Path $buildDir -Force | Out-Null
    $issPath = Join-Path $buildDir 'PixelCanvas.iss'
    $outDir = Split-Path -Parent $OutputPath
    $outBase = [System.IO.Path]::GetFileNameWithoutExtension($OutputPath)

    $signTool = $null
    if ($signingEnabled) {
        $signTool = Find-SignTool
        if (-not $signTool) {
            if ($RequireSignature) { throw 'signtool.exe not found; cannot sign installer.' }
            Write-Warning 'signtool.exe not found; skipping Authenticode signing.'
            $signingEnabled = $false
        }
    }

    $iscc = Find-Iscc
    $chineseIsl = Join-Path (Split-Path -Parent $iscc) 'Languages\ChineseSimplified.isl'
    $hasChinese = Test-Path -LiteralPath $chineseIsl
    if (-not $hasChinese) { Write-Warning 'Inno Setup ChineseSimplified.isl missing; installer UI will be English-only.' }

    $languageBlock = if ($hasChinese) {
@'
Name: "chinesesimplified"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"
'@
    } else {
        'Name: "english"; MessagesFile: "compiler:Default.isl"'
    }

    $customLines = @(
        '[CustomMessages]',
        'english.McpDocs=Open MCP guide',
        'english.Readme=Open README',
        'english.AppPath=PixelCanvas application',
        'english.ProjectFileType=PixelCanvas Project'
    )
    if ($hasChinese) {
        $customLines += @(
            'chinesesimplified.McpDocs=打开 MCP 说明',
            'chinesesimplified.Readme=打开说明文档',
            'chinesesimplified.AppPath=PixelCanvas 程序',
            'chinesesimplified.ProjectFileType=PixelCanvas 工程'
        )
    }
    $customMessages = $customLines -join "`r`n"

    $iss = @"
; Generated by build\installer\build-installer.ps1 - do not edit by hand.
[Setup]
AppId={{8F3A1C2E-4B7E-4C1D-9B2F-6D5A7E8C9F01}
AppName=PixelCanvas
AppVerName=PixelCanvas $version
AppVersion=$version
AppPublisher=Limak313
AppPublisherURL=https://github.com/Limak313/PixelCanvas-pb
AppSupportURL=https://github.com/Limak313/PixelCanvas-pb
AppComments=PixelCanvas pixel art editor and local MCP server
AppReadmeFile={app}\README.md
VersionInfoVersion=$versionInfoVersion
VersionInfoCompany=Limak313
VersionInfoDescription=PixelCanvas $version Setup
VersionInfoProductName=PixelCanvas
VersionInfoProductVersion=$version
VersionInfoCopyright=Copyright (C) 2026 Limak313
MinVersion=10.0
DefaultDirName={localappdata}\Programs\PixelCanvas
DefaultGroupName=PixelCanvas
DisableProgramGroupPage=yes
AllowNoIcons=yes
PrivilegesRequired=lowest
UsePreviousAppDir=yes
UsePreviousLanguage=yes
UsePreviousTasks=yes
OutputDir=$outDir
OutputBaseFilename=$outBase
SetupIconFile=$projectRoot\src\PixelCanvas\Assets\pixelcanvas.ico
UninstallDisplayIcon={app}\app\PixelCanvas.exe
UninstallDisplayName=PixelCanvas
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=$targetArch
ArchitecturesInstallIn64BitMode=$targetArch
LicenseFile=$projectRoot\LICENSE
SetupMutex=PixelCanvasSetup
AppMutex=PixelCanvas.Running
CloseApplications=yes
CloseApplicationsFilter=PixelCanvas.exe,PixelCanvas.Mcp.exe
RestartApplications=no
SetupLogging=yes
ChangesAssociations=yes

[Languages]
$languageBlock

$customMessages

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "$PackageRoot\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\PixelCanvas"; Filename: "{app}\app\PixelCanvas.exe"; WorkingDir: "{app}\app"
Name: "{group}\{cm:McpDocs}"; Filename: "{app}\MCP.md"
Name: "{group}\{cm:Readme}"; Filename: "{app}\README.md"
Name: "{group}\{cm:UninstallProgram,PixelCanvas}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\PixelCanvas"; Filename: "{app}\app\PixelCanvas.exe"; WorkingDir: "{app}\app"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\App Paths\PixelCanvas.exe"; ValueType: string; ValueName: ""; ValueData: "{app}\app\PixelCanvas.exe"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\.pxproj\OpenWithProgids"; ValueType: string; ValueName: "PixelCanvas.Project"; ValueData: ""; Flags: uninsdeletevalue uninsdeletekeyifempty
Root: HKCU; Subkey: "Software\Classes\PixelCanvas.Project"; ValueType: string; ValueName: ""; ValueData: "{cm:ProjectFileType}"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\PixelCanvas.Project\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: "{app}\app\PixelCanvas.exe,0"
Root: HKCU; Subkey: "Software\Classes\PixelCanvas.Project\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\app\PixelCanvas.exe"" ""%1"""

[Run]
Filename: "{app}\app\PixelCanvas.exe"; Description: "{cm:LaunchProgram,PixelCanvas}"; Flags: nowait postinstall skipifsilent

[Code]
// Retire only unchanged scripts distributed with 1.0.47, after the replacements exist.
procedure RetireLegacyScript(Name, ExpectedHash: String);
var
  Path: String;
begin
  Path := ExpandConstant('{app}\') + Name;
  if not FileExists(Path) then exit;
  try
    if CompareText(GetSHA256OfFile(Path), ExpectedHash) <> 0 then
      Log('Keeping customized script: ' + Path)
    else if not DeleteFile(Path) then
      Log('Cannot remove legacy script: ' + Path);
  except
    Log('Cannot verify legacy script: ' + Path);
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then begin
    RetireLegacyScript('启动画布.cmd', '97931F84A9C62CCC95D4083F798362D8C5835557D598F7365A95135A1A2F719B');
    RetireLegacyScript('生成客户端配置.ps1', '15EA7ADC745C613A35360855FCED367C19471A542ECA1F4332763D6E6A78C13C');
  end;
end;
"@
    Set-Content -LiteralPath $issPath -Value $iss -Encoding utf8

    if ($signingEnabled) {
        $payloadExes = @(Get-ChildItem -LiteralPath $PackageRoot -Recurse -File |
            Where-Object { $_.Extension -ieq '.exe' } |
            Sort-Object FullName)
        if ($payloadExes.Count -lt 2) { throw "Expected at least 2 executables in payload, found $($payloadExes.Count)." }
        Write-Host "Signing payload executables: $($payloadExes.Count)"
        foreach ($payloadExe in $payloadExes) {
            Invoke-SignFile -Path $payloadExe.FullName -SignToolPath $signTool -PfxPath $SignPfxPath -PfxPassword $SignPfxPassword -Thumbprint $SignThumbprint
        }
    }

    & $iscc $issPath
    if ($LASTEXITCODE -ne 0) { throw 'Inno Setup compilation failed.' }
    if (-not (Test-Path -LiteralPath $OutputPath)) { throw "Expected installer was not created: $OutputPath" }

    if ($signingEnabled) {
        Invoke-SignFile -Path $OutputPath -SignToolPath $signTool -PfxPath $SignPfxPath -PfxPassword $SignPfxPassword -Thumbprint $SignThumbprint
    }

    $signature = Get-AuthenticodeSignature -LiteralPath $OutputPath
    $signatureStatus = [string]$signature.Status
    if ($RequireSignature -and $signatureStatus -ne 'Valid') {
        throw "Installer signature verification failed: $signatureStatus"
    }
    if ($signatureStatus -eq 'Valid') {
        Write-Host "Installer signature valid: $($signature.SignerCertificate.Subject)"
    } elseif ($null -ne $signature.SignerCertificate) {
        Write-Warning "Installer signed with untrusted chain ($signatureStatus): $($signature.SignerCertificate.Subject)"
    } else {
        Write-Warning "Installer is unsigned ($signatureStatus); configure PIXELCANVAS_SIGN_PFX for signed public distribution."
    }

    $hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $OutputPath).Hash.ToLowerInvariant()
    $checksumPath = "$OutputPath.sha256"
    Set-Content -LiteralPath $checksumPath -Value "$hash  $([System.IO.Path]::GetFileName($OutputPath))" -Encoding ascii

    $setup = Get-Item -LiteralPath $OutputPath
    Write-Host ("Generated installer: {0} ({1:N1} MB, self-contained)" -f $setup.FullName, ($setup.Length / 1MB))
    Write-Host "SHA-256: $hash"
} finally {
    foreach ($path in $cleanup) {
        if (-not [string]::IsNullOrWhiteSpace($path) -and (Test-Path -LiteralPath $path)) {
            Remove-Item -LiteralPath $path -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}

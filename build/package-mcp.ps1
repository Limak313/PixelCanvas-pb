# Package PixelCanvas portable deployment bundles (Slim / Bundle) and/or the Agent plugin archive.
# Version is read from Directory.Build.props so app, MCP server, and plugin manifests stay aligned.
param(
    [string]$PackageName = '',
    [ValidateSet('Slim', 'Bundle', 'All')]
    [string]$Mode = 'Slim',
    [ValidateSet('win-x64', 'win-arm64')]
    [string]$Rid = 'win-x64',
    [switch]$NoPlugin,
    [switch]$PluginOnly
)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot

[xml]$props = Get-Content -LiteralPath (Join-Path $projectRoot 'Directory.Build.props')
$version = [string]$props.Project.PropertyGroup.Version
if ([string]::IsNullOrWhiteSpace($version)) { throw 'Directory.Build.props does not define Version.' }

$modes = if ($Mode -eq 'All') { @('Slim', 'Bundle') } else { @($Mode) }

function Resolve-PackageBase([string]$mode) {
    if (-not [string]::IsNullOrWhiteSpace($PackageName)) {
        return $(if ($modes.Count -gt 1) { "$PackageName-$($mode.ToLower())" } else { $PackageName })
    }
    switch ($mode) {
        'Slim'   { "PixelCanvas-$version-$Rid-slim" }
        'Bundle' { "PixelCanvas-Agent-$version-$Rid" }
        default  { throw "Unknown package mode: $mode" }
    }
}

$appProject = Join-Path $projectRoot 'src\PixelCanvas\PixelCanvas.csproj'
$serverProject = Join-Path $projectRoot 'src\PixelCanvas.Mcp\PixelCanvas.Mcp.csproj'
$appFiles = @('Microsoft.ML.OnnxRuntime.dll', 'System.Numerics.Tensors.dll', 'PixelCanvas.exe', 'PixelCanvas.dll', 'PixelCanvas.deps.json', 'PixelCanvas.runtimeconfig.json', 'PixelCanvas.Core.dll')
$serverFiles = @('PixelCanvas.Mcp.exe', 'PixelCanvas.Mcp.dll', 'PixelCanvas.Mcp.deps.json', 'PixelCanvas.Mcp.runtimeconfig.json', 'PixelCanvas.Core.dll', 'PixelCanvas.exe', 'PixelCanvas.dll', 'PixelCanvas.deps.json', 'PixelCanvas.runtimeconfig.json')

Add-Type -AssemblyName System.IO.Compression.FileSystem

# ---------- Agent plugin zip (staged outside Git-tracked tree so no binaries enter Git) ----------
function New-PluginPackage {
    $pluginBuildRoot = Join-Path $projectRoot '.plugin-build'
    $pluginStageRoot = Join-Path $projectRoot '.plugin-stage'
    $templateRoot = Join-Path $PSScriptRoot 'plugin'
    $templatePlugin = Join-Path $templateRoot 'plugins\pixelcanvas-desktop'
    if (-not (Test-Path -LiteralPath $templatePlugin)) {
        throw "Plugin template directory not found: $templatePlugin"
    }

    if (Test-Path -LiteralPath $pluginStageRoot) { Remove-Item -LiteralPath $pluginStageRoot -Recurse -Force }
    dotnet build $appProject -c Release --artifacts-path $pluginBuildRoot --no-incremental
    if ($LASTEXITCODE -ne 0) { throw 'Desktop app build for plugin failed.' }
    dotnet build $serverProject -c Release --artifacts-path $pluginBuildRoot --no-incremental
    if ($LASTEXITCODE -ne 0) { throw 'MCP server build for plugin failed.' }

    $short = 'v' + ($version -replace '\.', '')
    $stagedMarketplaceDir = Join-Path $pluginStageRoot '.agents\plugins'
    $stagedPluginDir = Join-Path $pluginStageRoot "plugins\pixelcanvas-desktop-$short"
    New-Item -ItemType Directory -Path $stagedMarketplaceDir, $stagedPluginDir -Force | Out-Null

    # Copy plugin template (manifests & skills) into versioned staging folder
    Copy-Item -Path (Join-Path $templatePlugin '*') -Destination $stagedPluginDir -Recurse -Force
    $codexDir = Join-Path $templatePlugin '.codex-plugin'
    if (Test-Path -LiteralPath $codexDir) {
        Copy-Item -LiteralPath $codexDir -Destination $stagedPluginDir -Recurse -Force
    }
    $dotMcp = Join-Path $templatePlugin '.mcp.json'
    if (Test-Path -LiteralPath $dotMcp) {
        Copy-Item -LiteralPath $dotMcp -Destination $stagedPluginDir -Force
    }

    # Stamp unified version into marketplace.json and both plugin.json files
    $marketplacePath = Join-Path $templateRoot '.agents\plugins\marketplace.json'
    $marketplace = Get-Content -LiteralPath $marketplacePath -Raw -Encoding UTF8 | ConvertFrom-Json
    foreach ($entry in $marketplace.plugins) {
        if ($entry.name -eq 'pixelcanvas-desktop') {
            $entry.source.path = "./plugins/pixelcanvas-desktop-$short"
        }
    }
    [IO.File]::WriteAllText(
        (Join-Path $stagedMarketplaceDir 'marketplace.json'),
        ($marketplace | ConvertTo-Json -Depth 10) + "`n",
        [Text.UTF8Encoding]::new($false))

    foreach ($manifestRel in @('plugin.json', '.codex-plugin\plugin.json')) {
        $manifestPath = Join-Path $stagedPluginDir $manifestRel
        if (Test-Path -LiteralPath $manifestPath) {
            $manifest = Get-Content -LiteralPath $manifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
            $manifest.version = $version
            [IO.File]::WriteAllText(
                $manifestPath,
                ($manifest | ConvertTo-Json -Depth 10) + "`n",
                [Text.UTF8Encoding]::new($false))
        }
    }

    # Inject freshly built Release binaries into staged plugin
    $pluginApp = Join-Path $stagedPluginDir 'app'
    $pluginServer = Join-Path $stagedPluginDir 'server'
    New-Item -ItemType Directory -Path $pluginApp, $pluginServer -Force | Out-Null
    foreach ($arch in @('win-x64','win-arm64')) {
        $native = "runtimes\$arch\native"
        $target = New-Item -ItemType Directory -Force -Path (Join-Path $pluginApp $native)
        Copy-Item -Path (Join-Path $pluginBuildRoot "bin\PixelCanvas\release\$native\*.dll") -Destination $target.FullName -Force
    }
    foreach ($name in $appFiles) {
        Copy-Item -LiteralPath (Join-Path $pluginBuildRoot "bin\PixelCanvas\release\$name") -Destination $pluginApp -Force
    }
    Copy-Item -LiteralPath (Join-Path $projectRoot 'src\PixelCanvas\Assets\pixelcanvas.ico') -Destination $pluginApp -Force
    foreach ($name in $serverFiles) {
        $src = Join-Path $pluginBuildRoot "bin\PixelCanvas.Mcp\release\$name"
        if (Test-Path -LiteralPath $src) { Copy-Item -LiteralPath $src -Destination $pluginServer -Force }
    }

    $pluginZip = Join-Path $projectRoot "pixelcanvas-plugin-$version.zip"
    if (Test-Path -LiteralPath $pluginZip) { Remove-Item -LiteralPath $pluginZip -Force }
    [System.IO.Compression.ZipFile]::CreateFromDirectory($pluginStageRoot, $pluginZip, [System.IO.Compression.CompressionLevel]::Optimal, $false)
    $zipMb = (Get-Item -LiteralPath $pluginZip).Length / 1MB
    Write-Host ("Generated plugin archive: {0} ({1:N1} MB, version {2})" -f $pluginZip, $zipMb, $version)
}

if (-not $NoPlugin) {
    New-PluginPackage
}

if ($PluginOnly) {
    Write-Host 'Plugin packaging finished; skipped portable deployment packages.'
    return
}

# ---------- Slim: framework-dependent single-file exe (requires .NET 10 Desktop Runtime) ----------
function New-SlimPackage([string]$base) {
    $buildRoot = Join-Path $projectRoot "$base-build"
    $packageRoot = Join-Path $projectRoot $base
    $zipPath = Join-Path $projectRoot "$base.zip"
    foreach ($path in @($packageRoot, $zipPath, $buildRoot)) {
        if (Test-Path -LiteralPath $path) { throw "Target already exists; remove it or pass -PackageName: $path" }
    }

    $appDir = Join-Path $buildRoot 'app'
    $serverDir = Join-Path $buildRoot 'server'
    dotnet publish $appProject -c Release -r $Rid -p:PublishSingleFile=true --self-contained false -p:DebugType=none -o $appDir
    if ($LASTEXITCODE -ne 0) { throw 'Desktop app publish failed.' }
    dotnet publish $serverProject -c Release -r $Rid -p:PublishSingleFile=true --self-contained false -p:DebugType=none -o $serverDir
    if ($LASTEXITCODE -ne 0) { throw 'MCP server publish failed.' }

    New-Item -ItemType Directory -Path (Join-Path $packageRoot 'app'), (Join-Path $packageRoot 'server') -Force | Out-Null
    Copy-Item -LiteralPath (Join-Path $appDir 'PixelCanvas.exe') -Destination (Join-Path $packageRoot 'app')
    Copy-Item -LiteralPath (Join-Path $projectRoot 'src\PixelCanvas\Assets\pixelcanvas.ico') -Destination (Join-Path $packageRoot 'app')
    Copy-Item -LiteralPath (Join-Path $serverDir 'PixelCanvas.Mcp.exe') -Destination (Join-Path $packageRoot 'server')
    Copy-Item -LiteralPath (Join-Path $appDir 'PixelCanvas.exe') -Destination (Join-Path $packageRoot 'server')
    Copy-Item -Path (Join-Path $PSScriptRoot 'deploy\*') -Destination $packageRoot -Recurse
    Move-Item -LiteralPath (Join-Path $packageRoot 'README.md') -Destination (Join-Path $packageRoot 'DEPLOYMENT-README.md')
    Copy-Item -LiteralPath (Join-Path $projectRoot 'README.md'), (Join-Path $projectRoot 'docs\MCP.md') -Destination $packageRoot

    [System.IO.Compression.ZipFile]::CreateFromDirectory($packageRoot, $zipPath, [System.IO.Compression.CompressionLevel]::Optimal, $true)
    Write-Host "Generated Slim package: $zipPath"
}

# ---------- Bundle: self-contained single-file exe (no .NET install needed) ----------
function New-BundlePackage([string]$base) {
    $buildRoot = Join-Path $projectRoot "$base-build"
    $packageRoot = Join-Path $projectRoot $base
    $zipPath = Join-Path $projectRoot "$base.zip"
    foreach ($path in @($packageRoot, $zipPath, $buildRoot)) {
        if (Test-Path -LiteralPath $path) { throw "Target already exists; remove it or pass -PackageName: $path" }
    }

    $appOut = Join-Path $buildRoot 'app'
    $serverOut = Join-Path $buildRoot 'server'
    dotnet publish $appProject -c Release -r $Rid --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none -o $appOut
    if ($LASTEXITCODE -ne 0) { throw 'Desktop app self-contained publish failed.' }
    dotnet publish $serverProject -c Release -r $Rid --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none -o $serverOut
    if ($LASTEXITCODE -ne 0) { throw 'MCP server self-contained publish failed.' }

    New-Item -ItemType Directory -Path (Join-Path $packageRoot 'app'), (Join-Path $packageRoot 'server'), (Join-Path $packageRoot 'runtime') -Force | Out-Null
    Copy-Item -LiteralPath (Join-Path $appOut 'PixelCanvas.exe') -Destination (Join-Path $packageRoot 'app')
    Copy-Item -LiteralPath (Join-Path $projectRoot 'src\PixelCanvas\Assets\pixelcanvas.ico') -Destination (Join-Path $packageRoot 'app') -Force
    Copy-Item -LiteralPath (Join-Path $serverOut 'PixelCanvas.Mcp.exe') -Destination (Join-Path $packageRoot 'server')
    $dotnetRoot = Split-Path -Parent (Get-Command dotnet.exe -ErrorAction Stop).Source
    foreach ($name in @('LICENSE.txt', 'ThirdPartyNotices.txt')) {
        $licenseFile = Join-Path $dotnetRoot $name
        if (Test-Path -LiteralPath $licenseFile) {
            Copy-Item -LiteralPath $licenseFile -Destination (Join-Path $packageRoot 'runtime')
        }
    }
    Copy-Item -Path (Join-Path $PSScriptRoot 'deploy\*') -Destination $packageRoot -Recurse
    Move-Item -LiteralPath (Join-Path $packageRoot 'README.md') -Destination (Join-Path $packageRoot 'DEPLOYMENT-README.md')
    Copy-Item -LiteralPath (Join-Path $projectRoot 'README.md'), (Join-Path $projectRoot 'docs\MCP.md') -Destination $packageRoot

    [System.IO.Compression.ZipFile]::CreateFromDirectory($packageRoot, $zipPath, [System.IO.Compression.CompressionLevel]::Optimal, $true)
    Write-Host "Generated Bundle package: $zipPath ($Rid)"
}

foreach ($mode in $modes) {
    $base = Resolve-PackageBase $mode
    if ($base -notmatch '^[A-Za-z0-9][A-Za-z0-9._-]*$') { throw 'PackageName must be a simple file name.' }
    switch ($mode) {
        'Slim'   { New-SlimPackage $base }
        'Bundle' { New-BundlePackage $base }
    }

    $zipPath = Join-Path $projectRoot "$base.zip"
    $zipMb = (Get-Item -LiteralPath $zipPath).Length / 1MB
    $packageRoot = Join-Path $projectRoot $base
    $fileCount = @(Get-ChildItem -LiteralPath $packageRoot -Recurse -File).Count
    Write-Host ("  {0}: {1:N1} MB / {2} files (unpacked {3:N1} MB)" -f $mode, $zipMb, $fileCount, ((Get-ChildItem -LiteralPath $packageRoot -Recurse -File | Measure-Object Length -Sum).Sum / 1MB))
}

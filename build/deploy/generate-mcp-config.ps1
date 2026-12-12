$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$runtime = Join-Path $root 'runtime\dotnet.exe'
$serverDll = Join-Path $root 'server\PixelCanvas.Mcp.dll'
$serverExe = Join-Path $root 'server\PixelCanvas.Mcp.exe'
# Both Slim and Bundle packages launch server\PixelCanvas.Mcp.exe directly.
if (Test-Path -LiteralPath $runtime -PathType Leaf) {
    if (-not (Test-Path -LiteralPath $serverDll -PathType Leaf)) { throw 'Deployment package incomplete: keep runtime, server, and app folders together.' }
    $command = $runtime
    $serverArgs = @($serverDll)
} elseif (Test-Path -LiteralPath $serverExe -PathType Leaf) {
    $command = $serverExe
    $serverArgs = @()
} else {
    throw 'Deployment package incomplete: missing server\PixelCanvas.Mcp.exe.'
}
$output = Join-Path $root 'output'
New-Item -ItemType Directory -Path $output -Force | Out-Null
$config = @{
    mcpServers = @{
        pixelcanvas = @{
            command = $command
            args = $serverArgs
            env = @{ PIXELCANVAS_OUTPUT_DIR = $output }
        }
    }
}
$target = Join-Path $root 'mcp-config.json'
if (Test-Path -LiteralPath $target) { throw "Config file already exists: $target. Back it up or delete it before regenerating." }
$json = $config | ConvertTo-Json -Depth 8
[IO.File]::WriteAllText($target, $json, [Text.UTF8Encoding]::new($false))
Write-Host "Generated MCP client config: $target"
Write-Host 'Merge the pixelcanvas entry into your MCP client configuration and restart the client.'

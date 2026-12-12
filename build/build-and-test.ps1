# Build PixelCanvas in Release mode and run the full headless test suite (Core + Windows).
# Pass -Ui to also run the InteractiveUI tests (requires an active interactive desktop session).
# Pass -Coverage to collect Cobertura coverage and generate an HTML report when reportgenerator is installed.
# Usage: powershell -NoProfile -ExecutionPolicy Bypass -File .\build\build-and-test.ps1 [-Ui] [-Coverage]
param(
    [switch]$Ui,
    [switch]$Coverage
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$solution = Join-Path $root 'PixelCanvas.slnx'
$uiTestProj = Join-Path $root 'tests\PixelCanvas.Tests\PixelCanvas.Tests.csproj'
$coverageDir = Join-Path $root 'coverage'

Write-Host '==> Restore & Release build (PixelCanvas.slnx)' -ForegroundColor Cyan
dotnet build $solution -c Release --nologo -warnaserror
if ($LASTEXITCODE -ne 0) { throw 'Solution build failed.' }

if ($Coverage) {
    if (Test-Path -LiteralPath $coverageDir) { Remove-Item -LiteralPath $coverageDir -Recurse -Force }
    Write-Host '==> Run headless tests (Core + Windows) with coverage' -ForegroundColor Cyan
    dotnet test $solution -c Release --no-build --nologo --filter 'Category!=InteractiveUI' --collect:'XPlat Code Coverage' --results-directory $coverageDir
    if ($LASTEXITCODE -ne 0) { throw 'Headless tests failed.' }

    $xmlFiles = @(Get-ChildItem $coverageDir -Recurse -Filter 'coverage.cobertura.xml')
    if ($xmlFiles.Count -gt 0) {
        if (Get-Command reportgenerator -ErrorAction SilentlyContinue) {
            $reports = ($xmlFiles | ForEach-Object { $_.FullName }) -join ';'
            $reportDir = Join-Path $coverageDir 'report'
            reportgenerator "-reports:$reports" "-targetdir:$reportDir" '-reporttypes:Html;Cobertura' | Out-Null
            $merged = Join-Path $reportDir 'Cobertura.xml'
            $summaryXml = if (Test-Path -LiteralPath $merged) { Get-Item -LiteralPath $merged } else { $xmlFiles[0] }
            [xml]$cov = Get-Content -LiteralPath $summaryXml.FullName
            $line = [math]::Round([double]$cov.coverage.'line-rate' * 100, 1)
            $branch = [math]::Round([double]$cov.coverage.'branch-rate' * 100, 1)
            Write-Host ("Coverage: lines {0}% ({1}/{2}), branches {3}%" -f $line, $cov.coverage.'lines-covered', $cov.coverage.'lines-valid', $branch) -ForegroundColor Green
            Write-Host "HTML report: $(Join-Path $reportDir 'index.html')" -ForegroundColor Green
        } else {
            Write-Host "Collected $($xmlFiles.Count) Cobertura file(s) under $coverageDir (install dotnet-reportgenerator-globaltool to merge & render HTML)." -ForegroundColor Yellow
        }
    }
} else {
    Write-Host '==> Run headless tests (Core + Windows, excluding InteractiveUI)' -ForegroundColor Cyan
    dotnet test $solution -c Release --no-build --nologo --filter 'Category!=InteractiveUI'
    if ($LASTEXITCODE -ne 0) { throw 'Headless tests failed.' }
}

if ($Ui) {
    if (-not [Environment]::UserInteractive) {
        throw 'Current session is non-interactive (UserInteractive=false); InteractiveUI tests require an interactive desktop session.'
    }
    Write-Host '==> Run InteractiveUI smoke tests' -ForegroundColor Cyan
    dotnet test $uiTestProj -c Release --no-build --nologo --filter 'Category=InteractiveUI'
    if ($LASTEXITCODE -ne 0) { throw 'InteractiveUI tests failed.' }
}

Write-Host 'All builds and tests passed.' -ForegroundColor Green

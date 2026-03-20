# PowerShell script to build and run tests

Write-Host "╔═══════════════════════════════════════════════════════════════╗" -ForegroundColor Cyan
Write-Host "║    TuesPechkin - Build and Test Threading Improvements       ║" -ForegroundColor Cyan
Write-Host "╚═══════════════════════════════════════════════════════════════╝" -ForegroundColor Cyan
Write-Host ""

# Change to script directory
$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
Set-Location $scriptDir

# Step 1: Restore NuGet packages
Write-Host "[1/4] Restoring NuGet packages..." -ForegroundColor Yellow
& nuget restore TuesPechkin.sln 2>&1 | Out-Null
if ($LASTEXITCODE -ne 0) {
    Write-Host "❌ NuGet restore failed" -ForegroundColor Red
    Read-Host "Press Enter to exit"
    exit 1
}
Write-Host "✓ NuGet packages restored" -ForegroundColor Green
Write-Host ""

# Step 2: Build solution
Write-Host "[2/4] Building solution..." -ForegroundColor Yellow
& msbuild TuesPechkin.sln /p:Configuration=Debug /verbosity:minimal /nologo
if ($LASTEXITCODE -ne 0) {
    Write-Host "❌ Build failed" -ForegroundColor Red
    Read-Host "Press Enter to exit"
    exit 1
}
Write-Host "✓ Solution built successfully" -ForegroundColor Green
Write-Host ""

# Step 3: Run tests
Write-Host "[3/4] Running unit tests..." -ForegroundColor Yellow
Write-Host ""

# Check if vstest.console.exe exists
$vstestPath = "vstest.console.exe"
if (-not (Get-Command $vstestPath -ErrorAction SilentlyContinue)) {
    # Try common locations
    $vstestPaths = @(
        "${env:ProgramFiles}\Microsoft Visual Studio\2022\Enterprise\Common7\IDE\CommonExtensions\Microsoft\TestWindow\vstest.console.exe",
        "${env:ProgramFiles}\Microsoft Visual Studio\2022\Professional\Common7\IDE\CommonExtensions\Microsoft\TestWindow\vstest.console.exe",
        "${env:ProgramFiles}\Microsoft Visual Studio\2022\Community\Common7\IDE\CommonExtensions\Microsoft\TestWindow\vstest.console.exe",
        "${env:ProgramFiles(x86)}\Microsoft Visual Studio\2019\Enterprise\Common7\IDE\CommonExtensions\Microsoft\TestWindow\vstest.console.exe",
        "${env:ProgramFiles(x86)}\Microsoft Visual Studio\2019\Professional\Common7\IDE\CommonExtensions\Microsoft\TestWindow\vstest.console.exe",
        "${env:ProgramFiles(x86)}\Microsoft Visual Studio\2019\Community\Common7\IDE\CommonExtensions\Microsoft\TestWindow\vstest.console.exe"
    )

    foreach ($path in $vstestPaths) {
        if (Test-Path $path) {
            $vstestPath = $path
            break
        }
    }
}

if (Test-Path "TuesPechkin.Tests\bin\Debug\TuesPechkin.Tests.dll") {
    & $vstestPath "TuesPechkin.Tests\bin\Debug\TuesPechkin.Tests.dll" /logger:console

    if ($LASTEXITCODE -ne 0) {
        Write-Host ""
        Write-Host "⚠️  Some tests failed (check output above)" -ForegroundColor Yellow
    } else {
        Write-Host ""
        Write-Host "✓ All tests passed!" -ForegroundColor Green
    }
} else {
    Write-Host "⚠️  Test assembly not found. Skipping tests." -ForegroundColor Yellow
}

Write-Host ""

# Step 4: Run demo
Write-Host "[4/4] Running threading demo..." -ForegroundColor Yellow
Write-Host ""
$runDemo = Read-Host "Would you like to run the interactive demo? (Y/N)"

if ($runDemo -eq "Y" -or $runDemo -eq "y") {
    if (Test-Path "ThreadingDemo\bin\Debug\ThreadingDemo.exe") {
        Write-Host ""
        & "ThreadingDemo\bin\Debug\ThreadingDemo.exe"
    } else {
        Write-Host "⚠️  Demo executable not found. Please build ThreadingDemo project first." -ForegroundColor Yellow
    }
}

Write-Host ""
Write-Host "═══════════════════════════════════════════════════════════════" -ForegroundColor Cyan
Write-Host "Build and test completed!" -ForegroundColor Cyan
Write-Host "═══════════════════════════════════════════════════════════════" -ForegroundColor Cyan
Write-Host ""

Read-Host "Press Enter to exit"

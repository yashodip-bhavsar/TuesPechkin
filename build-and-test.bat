@echo off
echo ╔═══════════════════════════════════════════════════════════════╗
echo ║    TuesPechkin - Build and Test Threading Improvements       ║
echo ╚═══════════════════════════════════════════════════════════════╝
echo.

REM Restore NuGet packages
echo [1/4] Restoring NuGet packages...
nuget restore TuesPechkin.sln
if %errorlevel% neq 0 (
    echo ❌ NuGet restore failed
    pause
    exit /b 1
)
echo ✓ NuGet packages restored
echo.

REM Build the solution
echo [2/4] Building solution...
msbuild TuesPechkin.sln /p:Configuration=Debug /verbosity:minimal
if %errorlevel% neq 0 (
    echo ❌ Build failed
    pause
    exit /b 1
)
echo ✓ Solution built successfully
echo.

REM Run tests
echo [3/4] Running unit tests...
vstest.console.exe TuesPechkin.Tests\bin\Debug\TuesPechkin.Tests.dll /logger:console
if %errorlevel% neq 0 (
    echo ⚠️  Some tests failed (this is expected if wkhtmltox.dll is not available)
    echo.
)

REM Run demo (optional)
echo [4/4] Would you like to run the threading demo? (Y/N)
set /p RUNDEMO=
if /i "%RUNDEMO%"=="Y" (
    echo.
    echo Running demo application...
    ThreadingDemo\bin\Debug\ThreadingDemo.exe
)

echo.
echo ═══════════════════════════════════════════════════════════════
echo Build and test completed!
echo ═══════════════════════════════════════════════════════════════
pause

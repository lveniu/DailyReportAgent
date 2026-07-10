@echo off
setlocal
cd /d "%~dp0"

echo ============================================
echo  DailyReportAgent build
echo ============================================

rem ---- 0. check dotnet SDK ----
where dotnet >nul 2>nul
if errorlevel 1 (
    echo [ERROR] dotnet not found. Install .NET 8 SDK:
    echo         https://dotnet.microsoft.com/download/dotnet/8.0
    goto :fail
)

rem ---- 1. run unit tests, abort publish on failure ----
echo.
echo [1/2] running unit tests ...
dotnet test Core.Tests\Core.Tests.csproj -c Release -v q --nologo
if errorlevel 1 (
    echo [ERROR] unit tests failed, publish aborted.
    goto :fail
)

rem ---- 2. publish single-file exe (framework-dependent) ----
echo.
echo [2/2] publishing exe to dist\ ...
dotnet publish App\App.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o dist -v q --nologo
if errorlevel 1 (
    echo [ERROR] publish failed.
    goto :fail
)

echo.
echo ============================================
echo  OK: dist\DailyReportAgent.exe
echo  Target machine needs .NET 8 Desktop Runtime.
echo  For a self-contained exe run: build.bat standalone
echo ============================================

rem ---- optional: standalone (self-contained, no runtime needed) ----
if /i "%~1"=="standalone" (
    echo.
    echo [extra] publishing self-contained exe to dist-standalone\ ...
    dotnet publish App\App.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o dist-standalone -v q --nologo
    if errorlevel 1 (
        echo [ERROR] standalone publish failed.
        goto :fail
    )
    echo OK: dist-standalone\DailyReportAgent.exe
)

echo.
pause
exit /b 0

:fail
echo.
pause
exit /b 1

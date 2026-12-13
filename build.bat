@echo off
setlocal

:: Usage: build.bat [destination-bin-dir]
::   Builds every release target into artifacts\ (the same outputs as .github\workflows\publish.yml):
::     win-x64\wintool.exe, win-arm64\wintool.exe   self-contained single-file exes (no .NET runtime needed)
::     wintool-win-x64-portable.zip, wintool-win-arm64-portable.zip
::     msix\WinTool-<ver>-x64.msix, msix\WinTool-<ver>-arm64.msix   unsigned, for Microsoft Store upload
::     nupkg\WinTool.<ver>.nupkg                     dotnet global tool package
::   Then installs the x64 exe as <dest>\wintool.exe.
::   Destination defaults to the BINDIR environment variable; when neither is set the install step is skipped.
::   MSIX identity comes from MSIX_IDENTITY_NAME / MSIX_PUBLISHER / MSIX_PUBLISHER_DISPLAY_NAME (placeholders if unset).

set "PROG=wintool"
set "CONFIG=Release"
set "ROOT=%~dp0"
set "PROJ=%ROOT%src\WinTool\WinTool.csproj"
set "OUT=%ROOT%artifacts"

set "DEST=%~1"
if "%DEST%"=="" set "DEST=%BINDIR%"
:: Strip quotes and trailing backslash
if not "%DEST%"=="" set "DEST=%DEST:"=%"
if not "%DEST%"=="" if "%DEST:~-1%"=="\" set "DEST=%DEST:~0,-1%"
if not "%DEST%"=="" if not exist "%DEST%\" (
    echo ERROR: Destination "%DEST%" is not a valid directory.
    goto :usage
)

where dotnet >nul 2>nul
if errorlevel 1 (
    echo ERROR: dotnet not found on PATH. Install the .NET 11 SDK.
    exit /b 1
)

:: Version from the csproj (single source of truth)
set "VER="
for /f "usebackq delims=" %%v in (`powershell -NoProfile -Command "(Select-Xml -Path '%PROJ%' -XPath '//Project/PropertyGroup/Version').Node.InnerText"`) do set "VER=%%v"
if "%VER%"=="" (
    echo ERROR: Could not read ^<Version^> from %PROJ%
    exit /b 1
)

echo Build %CONFIG% %PROG% %VER% into "%OUT%"

echo ---- Clean
if exist "%OUT%" rmdir /s /q "%OUT%"
if exist "%OUT%" (
    echo ERROR: Could not remove "%OUT%". Is a file in it open?
    exit /b 1
)

for %%a in (x64 arm64) do (
    echo ---- Publish win-%%a single file
    dotnet publish "%PROJ%" -c %CONFIG% -r win-%%a --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=false -p:DebugType=none -p:DebugSymbols=false -o "%OUT%\win-%%a" -nologo -v minimal
    if errorlevel 1 goto :fail
    if not exist "%OUT%\win-%%a\%PROG%.exe" (
        echo ERROR: Failed to build %OUT%\win-%%a\%PROG%.exe
        goto :fail
    )
)

echo ---- Smoke test win-x64
"%OUT%\win-x64\%PROG%.exe" --help >nul
if errorlevel 1 (
    echo ERROR: %PROG% --help failed.
    goto :fail
)

echo ---- Portable zips
:: Retry: antivirus often holds a freshly built exe open for a few seconds.
for %%a in (x64 arm64) do (
    powershell -NoProfile -Command "$ErrorActionPreference='Stop'; for ($i = 1; ; $i++) { try { Compress-Archive -Path '%OUT%\win-%%a\%PROG%.exe','%ROOT%LICENSE' -DestinationPath '%OUT%\%PROG%-win-%%a-portable.zip' -Force; break } catch { if ($i -ge 10) { Write-Error $_; exit 1 }; Start-Sleep -Seconds 2 } }"
    if errorlevel 1 goto :fail
)

echo ---- MSIX packages
powershell -NoProfile -ExecutionPolicy Bypass -File "%ROOT%.github\packaging\make-msix.ps1" -ArtifactsDir "%OUT%" -Version %VER%
if errorlevel 1 goto :fail

echo ---- dotnet tool package
dotnet pack "%PROJ%" -c %CONFIG% -o "%OUT%\nupkg" -nologo -v minimal
if errorlevel 1 goto :fail

if "%DEST%"=="" (
    echo ---- Install skipped: no destination given and BINDIR is not set.
) else (
    echo ---- Copy to "%DEST%"
    copy /Y "%OUT%\win-x64\%PROG%.exe" "%DEST%\%PROG%.exe"
    if errorlevel 1 (
        echo ERROR: Copy failed. Is %PROG%.exe running?
        exit /b 1
    )
)

echo.
echo Artifacts:
dir /b /s "%OUT%\win-x64\%PROG%.exe" "%OUT%\win-arm64\%PROG%.exe" "%OUT%\*.zip" "%OUT%\msix\*.msix" "%OUT%\nupkg\*.nupkg"

:: Play happy tone
rundll32 user32.dll,MessageBeep
exit /b 0

:fail
echo ERROR: Build failed.
exit /b 1

:usage
echo.
echo Usage: build.bat [destination-bin-dir]
echo    or set BINDIR to an existing directory. With neither, everything is built but not installed.
exit /b 1

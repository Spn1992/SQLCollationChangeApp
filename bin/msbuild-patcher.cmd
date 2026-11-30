@echo off
setlocal
for %%I in ("%~dp0..") do set "REPO_ROOT=%%~fI"
if "%REPO_ROOT:~-1%"=="\" set "REPO_ROOT=%REPO_ROOT%."
set "PROJ=%REPO_ROOT%\MSBuildDiagnosticPatcher\MSBuildDiagnosticPatcher.csproj"
set "FALLBACK_DLL=%MSBUILD_PATCHER_FALLBACK_DLL%"
if "%FALLBACK_DLL%"=="" set "FALLBACK_DLL=%TEMP%\msbuild-patcher-fallback\MSBuildDiagnosticPatcher.dll"
set "BUILD_LOG=%TEMP%\msbuild-patcher-build-%RANDOM%-%RANDOM%.log"

dotnet build "%PROJ%" --nologo -v q -p:UseSharedCompilation=false >"%BUILD_LOG%" 2>&1
set "BUILD_EXIT=%ERRORLEVEL%"
if "%BUILD_EXIT%"=="0" goto :run_live
if exist "%FALLBACK_DLL%" goto :run_fallback

if exist "%BUILD_LOG%" type "%BUILD_LOG%" 1>&2
if exist "%BUILD_LOG%" del /q "%BUILD_LOG%" >nul 2>&1
exit /b %BUILD_EXIT%

:run_live
if exist "%BUILD_LOG%" del /q "%BUILD_LOG%" >nul 2>&1
if "%~1"=="" (
    dotnet run --no-build --project "%PROJ%" -p:UseSharedCompilation=false --
) else (
    dotnet run --no-build --project "%PROJ%" -p:UseSharedCompilation=false -- --project-root "%REPO_ROOT%" %*
)
exit /b %ERRORLEVEL%

:run_fallback
if exist "%BUILD_LOG%" del /q "%BUILD_LOG%" >nul 2>&1
echo [msbuild-patcher] Warning: live MSBuildDiagnosticPatcher build failed; executing cached fallback binary "%FALLBACK_DLL%". 1>&2
if "%~1"=="" (
    dotnet "%FALLBACK_DLL%"
) else (
    dotnet "%FALLBACK_DLL%" --project-root "%REPO_ROOT%" %*
)
exit /b %ERRORLEVEL%

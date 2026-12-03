@echo off
setlocal
for %%I in ("%~dp0..") do set "REPO_ROOT=%%~fI"
if "%REPO_ROOT:~-1%"=="\" set "REPO_ROOT=%REPO_ROOT%."
set "PATCHER_DIR=%REPO_ROOT%\MSBuildDiagnosticPatcher"
set "PATCHER_PROJECT=%PATCHER_DIR%\MSBuildDiagnosticPatcher.csproj"
set "DEBUG_DLL=%PATCHER_DIR%\bin\Debug\net8.0\MSBuildDiagnosticPatcher.dll"
set "DEBUG_RUNTIMECONFIG=%PATCHER_DIR%\bin\Debug\net8.0\MSBuildDiagnosticPatcher.runtimeconfig.json"
set "RELEASE_DLL=%PATCHER_DIR%\bin\Release\net8.0\MSBuildDiagnosticPatcher.dll"
set "RELEASE_RUNTIMECONFIG=%PATCHER_DIR%\bin\Release\net8.0\MSBuildDiagnosticPatcher.runtimeconfig.json"

set "HAS_ARGS=%~1"
if defined HAS_ARGS goto :detect_binary
if not defined HAS_ARGS if not [%1]==[] set "HAS_ARGS=1"

:detect_binary
set "PATCHER_DLL=%DEBUG_DLL%"
set "PATCHER_RUNTIMECONFIG=%DEBUG_RUNTIMECONFIG%"
if exist "%DEBUG_DLL%" if exist "%DEBUG_RUNTIMECONFIG%" goto :check_freshness
if exist "%RELEASE_DLL%" set "PATCHER_DLL=%RELEASE_DLL%"
if exist "%RELEASE_DLL%" set "PATCHER_RUNTIMECONFIG=%RELEASE_RUNTIMECONFIG%"
if not exist "%PATCHER_DLL%" goto :build_patcher
if not exist "%PATCHER_RUNTIMECONFIG%" goto :build_patcher

:check_freshness
powershell -NoProfile -NonInteractive -Command "$ErrorActionPreference = 'Stop'; $root = [System.IO.Path]::GetFullPath($env:REPO_ROOT); $patcherDir = [System.IO.Path]::Combine($root, 'MSBuildDiagnosticPatcher'); $dbg = [System.IO.Path]::Combine($patcherDir, 'bin', 'Debug', 'net8.0', 'MSBuildDiagnosticPatcher.dll'); $dbgCfg = [System.IO.Path]::Combine($patcherDir, 'bin', 'Debug', 'net8.0', 'MSBuildDiagnosticPatcher.runtimeconfig.json'); $rel = [System.IO.Path]::Combine($patcherDir, 'bin', 'Release', 'net8.0', 'MSBuildDiagnosticPatcher.dll'); $relCfg = [System.IO.Path]::Combine($patcherDir, 'bin', 'Release', 'net8.0', 'MSBuildDiagnosticPatcher.runtimeconfig.json'); $hasDbg = [System.IO.File]::Exists($dbg) -and [System.IO.File]::Exists($dbgCfg); $hasRel = [System.IO.File]::Exists($rel) -and [System.IO.File]::Exists($relCfg); if (-not $hasDbg -and -not $hasRel) { exit 0 }; if ($hasDbg -and $hasRel) { if ([System.IO.File]::GetLastWriteTimeUtc($rel) -gt [System.IO.File]::GetLastWriteTimeUtc($dbg)) { $dll = $rel; $cfg = 'Release'; $code = 20 } else { $dll = $dbg; $cfg = 'Debug'; $code = 10 } } elseif ($hasDbg) { $dll = $dbg; $cfg = 'Debug'; $code = 10 } else { $dll = $rel; $cfg = 'Release'; $code = 20 }; $dllTime = [System.IO.File]::GetLastWriteTimeUtc($dll); foreach ($f in @([System.IO.Path]::Combine($patcherDir, 'MSBuildDiagnosticPatcher.csproj'), [System.IO.Path]::Combine($root, 'Directory.Build.props'), [System.IO.Path]::Combine($root, 'Directory.Build.targets'))) { if ([System.IO.File]::Exists($f) -and [System.IO.File]::GetLastWriteTimeUtc($f) -ge $dllTime) { exit 0 } }; $stack = New-Object System.Collections.Stack; if ([System.IO.Directory]::Exists($patcherDir)) { $stack.Push($patcherDir) }; while ($stack.Count -gt 0) { $dir = [string]$stack.Pop(); foreach ($f in [System.IO.Directory]::EnumerateFiles($dir)) { if ($f.EndsWith('.cs', [System.StringComparison]::OrdinalIgnoreCase) -and [System.IO.File]::GetLastWriteTimeUtc($f) -ge $dllTime) { exit 0 } }; foreach ($sub in [System.IO.Directory]::EnumerateDirectories($dir)) { $name = [System.IO.Path]::GetFileName($sub); if ($name -ine 'bin' -and $name -ine 'obj') { $stack.Push($sub) } } }; $objDir = [System.IO.Path]::Combine($patcherDir, 'obj', $cfg, 'net8.0'); if ([System.IO.Directory]::Exists($objDir)) { $objStack = New-Object System.Collections.Stack; $objStack.Push($objDir); while ($objStack.Count -gt 0) { $od = [string]$objStack.Pop(); foreach ($f in [System.IO.Directory]::EnumerateFiles($od)) { $n = [System.IO.Path]::GetFileName($f); if (($n.EndsWith('Inputs.cache', [System.StringComparison]::OrdinalIgnoreCase) -or $n.EndsWith('.cs', [System.StringComparison]::OrdinalIgnoreCase)) -and [System.IO.File]::GetLastWriteTimeUtc($f) -ge $dllTime) { exit 0 } }; foreach ($sub in [System.IO.Directory]::EnumerateDirectories($od)) { $sn = [System.IO.Path]::GetFileName($sub); if ($sn -ine 'ref' -and $sn -ine 'refint') { $objStack.Push($sub) } } } }; exit $code" >nul 2>nul
set "PS_EXIT=%ERRORLEVEL%"
if "%PS_EXIT%"=="10" set "PATCHER_DLL=%DEBUG_DLL%"
if "%PS_EXIT%"=="10" goto :run_patcher
if "%PS_EXIT%"=="20" set "PATCHER_DLL=%RELEASE_DLL%"
if "%PS_EXIT%"=="20" goto :run_patcher

:build_patcher
set "PATCHER_DLL=%DEBUG_DLL%"
dotnet build "%PATCHER_PROJECT%" -c Debug -p:UseSharedCompilation=false --no-incremental --nologo -v quiet 1>&2
if errorlevel 1 exit /b %ERRORLEVEL%
powershell -NoProfile -NonInteractive -Command "if ([System.IO.File]::Exists($env:PATCHER_DLL)) { [System.IO.File]::SetLastWriteTimeUtc($env:PATCHER_DLL, [System.DateTime]::UtcNow) }" >nul 2>nul

:run_patcher
if not defined HAS_ARGS goto :run_patcher_empty
dotnet "%PATCHER_DLL%" --project-root "%REPO_ROOT%" %*
exit /b %ERRORLEVEL%

:run_patcher_empty
dotnet "%PATCHER_DLL%"
exit /b %ERRORLEVEL%

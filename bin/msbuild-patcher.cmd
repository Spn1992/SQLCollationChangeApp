@echo off
setlocal
for %%I in ("%~dp0..") do set "REPO_ROOT=%%~fI"
if "%REPO_ROOT:~-1%"=="\" set "REPO_ROOT=%REPO_ROOT%."
set "DEBUG_DLL=%REPO_ROOT%\MSBuildDiagnosticPatcher\bin\Debug\net8.0\MSBuildDiagnosticPatcher.dll"
set "RELEASE_DLL=%REPO_ROOT%\MSBuildDiagnosticPatcher\bin\Release\net8.0\MSBuildDiagnosticPatcher.dll"

set "HAS_ARGS=%~1"
if defined HAS_ARGS goto :detect_binary
if not defined HAS_ARGS if not [%1]==[] set "HAS_ARGS=1"

:detect_binary
set "CANDIDATE_DLL="
if exist "%DEBUG_DLL%" goto :check_freshness
if exist "%RELEASE_DLL%" goto :check_freshness
goto :dispatch

:check_freshness
powershell -NoProfile -NonInteractive -Command "$ErrorActionPreference = 'Stop'; $root = [System.IO.Path]::GetFullPath($env:REPO_ROOT); $patcherDir = [System.IO.Path]::Combine($root, 'MSBuildDiagnosticPatcher'); $dbg = [System.IO.Path]::Combine($patcherDir, 'bin', 'Debug', 'net8.0', 'MSBuildDiagnosticPatcher.dll'); $rel = [System.IO.Path]::Combine($patcherDir, 'bin', 'Release', 'net8.0', 'MSBuildDiagnosticPatcher.dll'); $hasDbg = [System.IO.File]::Exists($dbg); $hasRel = [System.IO.File]::Exists($rel); if (-not $hasDbg -and -not $hasRel) { exit 0 }; if ($hasDbg -and $hasRel) { if ([System.IO.File]::GetLastWriteTimeUtc($rel) -gt [System.IO.File]::GetLastWriteTimeUtc($dbg)) { $dll = $rel; $cfg = 'Release'; $code = 20 } else { $dll = $dbg; $cfg = 'Debug'; $code = 10 } } elseif ($hasDbg) { $dll = $dbg; $cfg = 'Debug'; $code = 10 } else { $dll = $rel; $cfg = 'Release'; $code = 20 }; $dllTime = [System.IO.File]::GetLastWriteTimeUtc($dll); foreach ($f in @([System.IO.Path]::Combine($patcherDir, 'MSBuildDiagnosticPatcher.csproj'), [System.IO.Path]::Combine($root, 'Directory.Build.props'), [System.IO.Path]::Combine($root, 'Directory.Build.targets'))) { if ([System.IO.File]::Exists($f) -and [System.IO.File]::GetLastWriteTimeUtc($f) -ge $dllTime) { exit 0 } }; $stack = New-Object System.Collections.Stack; if ([System.IO.Directory]::Exists($patcherDir)) { $stack.Push($patcherDir) }; while ($stack.Count -gt 0) { $dir = [string]$stack.Pop(); foreach ($f in [System.IO.Directory]::GetFiles($dir)) { if ($f.EndsWith('.cs', [System.StringComparison]::OrdinalIgnoreCase) -and [System.IO.File]::GetLastWriteTimeUtc($f) -ge $dllTime) { exit 0 } }; foreach ($sub in [System.IO.Directory]::GetDirectories($dir)) { $name = [System.IO.Path]::GetFileName($sub); if ($name -ine 'bin' -and $name -ine 'obj') { $stack.Push($sub) } } }; $objDir = [System.IO.Path]::Combine($patcherDir, 'obj', $cfg, 'net8.0'); if ([System.IO.Directory]::Exists($objDir)) { $objStack = New-Object System.Collections.Stack; $objStack.Push($objDir); while ($objStack.Count -gt 0) { $od = [string]$objStack.Pop(); foreach ($f in [System.IO.Directory]::GetFiles($od)) { $n = [System.IO.Path]::GetFileName($f); if (($n.EndsWith('Inputs.cache', [System.StringComparison]::OrdinalIgnoreCase) -or $n.EndsWith('.cs', [System.StringComparison]::OrdinalIgnoreCase)) -and [System.IO.File]::GetLastWriteTimeUtc($f) -ge $dllTime) { exit 0 } }; foreach ($sub in [System.IO.Directory]::GetDirectories($od)) { $sn = [System.IO.Path]::GetFileName($sub); if ($sn -ine 'ref' -and $sn -ine 'refint') { $objStack.Push($sub) } } } }; exit $code" >nul 2>nul
set "PS_EXIT=%ERRORLEVEL%"
if "%PS_EXIT%"=="10" set "CANDIDATE_DLL=%DEBUG_DLL%"
if "%PS_EXIT%"=="20" set "CANDIDATE_DLL=%RELEASE_DLL%"

:dispatch
if defined CANDIDATE_DLL goto :run_dll
if not defined HAS_ARGS goto :dotnet_run_empty
dotnet run --project "%REPO_ROOT%\MSBuildDiagnosticPatcher\MSBuildDiagnosticPatcher.csproj" -p:UseSharedCompilation=false -- --project-root "%REPO_ROOT%" %*
exit /b %ERRORLEVEL%

:dotnet_run_empty
dotnet run --project "%REPO_ROOT%\MSBuildDiagnosticPatcher\MSBuildDiagnosticPatcher.csproj" -p:UseSharedCompilation=false --
exit /b %ERRORLEVEL%

:run_dll
if not defined HAS_ARGS goto :run_dll_empty
dotnet "%CANDIDATE_DLL%" --project-root "%REPO_ROOT%" %*
exit /b %ERRORLEVEL%

:run_dll_empty
dotnet "%CANDIDATE_DLL%"
exit /b %ERRORLEVEL%

@echo off
setlocal EnableExtensions DisableDelayedExpansion
title Yunhai Update Deploy

rem ============================================================
rem  Yunhai update deployment (single file, PowerShell inside)
rem
rem  Flow:
rem    1. Create Data\PendingReleaseNewVersion if missing
rem    2. Check pending files (one .msixbundle; .cer is optional, no prompt)
rem    3. Pick platform (only uwp is implemented; others abort)
rem    4. Type version (auto-normalized: spaces / full-width chars /
rem       common separators are fixed before deployment)
rem    5. Edit NewFeatures.txt in Notepad; save + close to deploy
rem
rem  Result:
rem    Data\CloudUpdate\<platform>\Releases.json  append one item
rem    Data\CloudUpdate\<platform>\<version>\     moved package / cer
rem
rem  NOTE: server resolves Data from AppContext.BaseDirectory, i.e.
rem        the Data folder next to YunhaiServer.exe, NOT the source tree.
rem ============================================================

set "YH_PS1=%TEMP%\yunhai_deploy_%RANDOM%%RANDOM%.ps1"

rem ---------- embedded PowerShell script (ASCII only) ----------
> "%YH_PS1%" echo $ErrorActionPreference = 'Stop'
>> "%YH_PS1%" echo $data = $env:YH_DATA
>> "%YH_PS1%" echo $plat = $env:YH_PLAT
>> "%YH_PS1%" echo if ([string]::IsNullOrWhiteSpace($data) -or [string]::IsNullOrWhiteSpace($plat)) { Write-Host 'missing parameter'; exit 1 }
>> "%YH_PS1%" echo $raw = $env:YH_VER_RAW
>> "%YH_PS1%" echo if ([string]::IsNullOrWhiteSpace($raw)) { Write-Host 'missing version'; exit 1 }
>> "%YH_PS1%" echo $v = $raw.Trim()
>> "%YH_PS1%" echo $v = [regex]::Replace($v, '[\uFF10-\uFF19\uFF0E\u3002\uFF0C\u3001\-\/\s]', { param($m) $c = [int][char]$m.Value; if ($c -ge 0xFF10 -and $c -le 0xFF19) { ($c - 0xFF10).ToString() } else { '.' } })
>> "%YH_PS1%" echo $v = $v -replace '[^^0-9.]', ''
>> "%YH_PS1%" echo $segs = @($v.Split('.') ^| Where-Object { $_.Length -gt 0 })
>> "%YH_PS1%" echo if ($segs.Count -ne 4) { Write-Host ('invalid version segments=[' + ($segs -join ',') + '] raw=[' + $raw + ']'); exit 2 }
>> "%YH_PS1%" echo $parts = @()
>> "%YH_PS1%" echo $okv = $true
>> "%YH_PS1%" echo foreach ($p in $segs) { $n = 0; if ([int]::TryParse($p, [ref]$n)) { $parts += $n } else { $okv = $false } }
>> "%YH_PS1%" echo if (-not $okv) { Write-Host ('invalid version parts raw=[' + $raw + ']'); exit 2 }
>> "%YH_PS1%" echo $ver = '{0}.{1}.{2}.{3}' -f $parts[0], $parts[1], $parts[2], $parts[3]
>> "%YH_PS1%" echo $maj = $parts[0]
>> "%YH_PS1%" echo $min = $parts[1]
>> "%YH_PS1%" echo $bld = $parts[2]
>> "%YH_PS1%" echo $rev = $parts[3]
>> "%YH_PS1%" echo $platDir = Join-Path (Join-Path $data 'CloudUpdate') $plat
>> "%YH_PS1%" echo $verDir = Join-Path $platDir $ver
>> "%YH_PS1%" echo $jsonPath = Join-Path $platDir 'Releases.json'
>> "%YH_PS1%" echo $pending = Join-Path $data 'PendingReleaseNewVersion'
>> "%YH_PS1%" echo $list = @()
>> "%YH_PS1%" echo if (Test-Path -LiteralPath $jsonPath) { $rawJson = [System.IO.File]::ReadAllText($jsonPath); if ($rawJson.Trim().Length -gt 0) { $tmp = ConvertFrom-Json -InputObject $rawJson; if ($null -ne $tmp) { $list = @($tmp) } } }
>> "%YH_PS1%" echo $isDup = $false
>> "%YH_PS1%" echo foreach ($it in $list) { if (([int]$it.VerMajor -eq $maj) -and ([int]$it.VerMinor -eq $min) -and ([int]$it.VerBuild -eq $bld) -and ([int]$it.VerRevision -eq $rev)) { $isDup = $true } }
>> "%YH_PS1%" echo if ($isDup -and ($env:YH_FORCE -ne '1')) { Write-Host ('duplicate version ' + $ver); exit 3 }
>> "%YH_PS1%" echo if ($isDup) { $kept = @(); foreach ($it in $list) { if (-not (([int]$it.VerMajor -eq $maj) -and ([int]$it.VerMinor -eq $min) -and ([int]$it.VerBuild -eq $bld) -and ([int]$it.VerRevision -eq $rev))) { $kept += $it } }; $list = $kept }
>> "%YH_PS1%" echo $pkg = $null
>> "%YH_PS1%" echo foreach ($f in (Get-ChildItem -LiteralPath $pending -Filter '*.msixbundle' -File)) { $pkg = $f }
>> "%YH_PS1%" echo if ($null -eq $pkg) { Write-Host 'msixbundle not found'; exit 5 }
>> "%YH_PS1%" echo [void](New-Item -ItemType Directory -Force -Path $verDir)
>> "%YH_PS1%" echo $pkgTarget = Join-Path $verDir $pkg.Name
>> "%YH_PS1%" echo Move-Item -LiteralPath $pkg.FullName -Destination $pkgTarget -Force
>> "%YH_PS1%" echo $pkgRel = $ver + '/' + $pkg.Name
>> "%YH_PS1%" echo $pkgSha = (Get-FileHash -LiteralPath $pkgTarget -Algorithm SHA256).Hash
>> "%YH_PS1%" echo $cer = $null
>> "%YH_PS1%" echo foreach ($f in (Get-ChildItem -LiteralPath $pending -Filter '*.cer' -File)) { $cer = $f }
>> "%YH_PS1%" echo $certRel = ''
>> "%YH_PS1%" echo $certSha = ''
>> "%YH_PS1%" echo if ($null -ne $cer) { $certTarget = Join-Path $verDir $cer.Name; Move-Item -LiteralPath $cer.FullName -Destination $certTarget -Force; $certRel = $ver + '/' + $cer.Name; $certSha = (Get-FileHash -LiteralPath $certTarget -Algorithm SHA256).Hash }
>> "%YH_PS1%" echo elseif ($plat -eq 'uwp') {
>> "%YH_PS1%" echo   $best = $null
>> "%YH_PS1%" echo   $bestKey = ''
>> "%YH_PS1%" echo   foreach ($it in $list) {
>> "%YH_PS1%" echo     if ([string]::IsNullOrWhiteSpace($it.PackageCertUrl)) { continue }
>> "%YH_PS1%" echo     if (-not (Test-Path -LiteralPath (Join-Path $platDir $it.PackageCertUrl))) { continue }
>> "%YH_PS1%" echo     $k = ('{0:D5}{1:D5}{2:D5}{3:D5}' -f [int]$it.VerMajor, [int]$it.VerMinor, [int]$it.VerBuild, [int]$it.VerRevision)
>> "%YH_PS1%" echo     if ($k -gt $bestKey) { $bestKey = $k; $best = $it }
>> "%YH_PS1%" echo   }
>> "%YH_PS1%" echo   if ($null -eq $best) { Write-Host 'WARN no .cer and no previous cert; deploy without cert' }
>> "%YH_PS1%" echo   else { $certRel = $best.PackageCertUrl; $certSha = $best.PackageCertSHA }
>> "%YH_PS1%" echo }
>> "%YH_PS1%" echo $nf = ''
>> "%YH_PS1%" echo if ($env:YH_NF_FILE -and (Test-Path -LiteralPath $env:YH_NF_FILE)) { $nf = [System.IO.File]::ReadAllText($env:YH_NF_FILE) }
>> "%YH_PS1%" echo $nf = $nf.Trim()
>> "%YH_PS1%" echo $entry = [pscustomobject]@{ VerMajor = $maj; VerMinor = $min; VerBuild = $bld; VerRevision = $rev; NewFeatures = $nf; PackageAppxUrl = $pkgRel; PackageCertUrl = $certRel; PackageAppxSHA = $pkgSha; PackageCertSHA = $certSha; IsMandatory = $false }
>> "%YH_PS1%" echo $list += $entry
>> "%YH_PS1%" echo $out = ConvertTo-Json -InputObject $list -Depth 5
>> "%YH_PS1%" echo if (-not $out.TrimStart().StartsWith('[')) { $out = '[' + $out + ']' }
>> "%YH_PS1%" echo if (Test-Path -LiteralPath $jsonPath) { Copy-Item -LiteralPath $jsonPath -Destination ($jsonPath + '.bak') -Force }
>> "%YH_PS1%" echo $enc = New-Object System.Text.UTF8Encoding($false)
>> "%YH_PS1%" echo [System.IO.File]::WriteAllText($jsonPath, $out, $enc)
>> "%YH_PS1%" echo Write-Host ('OK version ' + $ver)
>> "%YH_PS1%" echo Write-Host ('  package ' + $pkgRel)
>> "%YH_PS1%" echo if ($certRel) { Write-Host ('  cert ' + $certRel) } else { Write-Host '  cert (none)' }
>> "%YH_PS1%" echo Write-Host ('  json ' + $jsonPath)
>> "%YH_PS1%" echo exit 0

if not exist "%YH_PS1%" (
  echo [ERROR] cannot create temp script
  pause
  exit /b 1
)

rem ---------- locate Data folder (bat sits in main directory, next to YunhaiServer.exe) ----------
set "BATDIR=%~dp0"
if "%BATDIR:~-1%"=="\" set "BATDIR=%BATDIR:~0,-1%"
set "YH_DATA="
rem 1. Output / publish main directory (deploy_update.bat next to YunhaiServer.exe, Data is subfolder)
if exist "%BATDIR%\YunhaiServer.exe" set "YH_DATA=%BATDIR%\Data"
rem 2. Source project root directory
if not defined YH_DATA if exist "%BATDIR%\bin\Debug\net10.0\Data\users.db" set "YH_DATA=%BATDIR%\bin\Debug\net10.0\Data"
if not defined YH_DATA if exist "%BATDIR%\bin\Debug\net10.0" set "YH_DATA=%BATDIR%\bin\Debug\net10.0\Data"
rem 3. Backward-compatible fallback: old location inside Data folder
if not defined YH_DATA if exist "%BATDIR%\..\YunhaiServer.exe" set "YH_DATA=%BATDIR%"

if not defined YH_DATA (
  echo Data folder not found automatically.
  set /p "YH_DATA=Enter full path of Data folder: "
)
if not defined YH_DATA goto :cancelled
if not exist "%YH_DATA%\" (
  echo [ERROR] folder not found: %YH_DATA%
  goto :cancelled
)
for %%I in ("%YH_DATA%") do set "YH_DATA=%%~fI"

echo.
echo ==========================================
echo    Yunhai update deploy
echo    Data: %YH_DATA%
echo ==========================================

rem ---------- 1. create pending folder (continue if it exists) ----------
if not exist "%YH_DATA%\PendingReleaseNewVersion" mkdir "%YH_DATA%\PendingReleaseNewVersion" >nul 2>nul
echo Pending folder: %YH_DATA%\PendingReleaseNewVersion

rem ---------- 2. check files (cer is optional, no prompt) ----------
set "PKGCOUNT=0"
set "CERTCOUNT=0"
for %%F in ("%YH_DATA%\PendingReleaseNewVersion\*.msixbundle") do if exist "%%~fF" set /a PKGCOUNT+=1
for %%F in ("%YH_DATA%\PendingReleaseNewVersion\*.cer") do if exist "%%~fF" set /a CERTCOUNT+=1
echo   bundle: %PKGCOUNT%   cer: %CERTCOUNT%
if %PKGCOUNT%==0 (
  echo [ERROR] no .msixbundle found in PendingReleaseNewVersion.
  goto :cancelled
)
if %PKGCOUNT% GTR 1 (
  echo [ERROR] more than one .msixbundle found; index supports one package per version.
  goto :cancelled
)
if %CERTCOUNT% GTR 1 (
  echo [ERROR] more than one .cer found; keep only one.
  goto :cancelled
)

rem ---------- 3. platform (uwp only) ----------
echo.
echo   [1] uwp     [2] mac     [3] android     [4] hmos
set "SEL="
set /p "SEL=Select platform [1]: "
if not defined SEL set "SEL=1"
if not "%SEL%"=="1" (
  echo [ERROR] only uwp is implemented. Aborted.
  goto :cancelled
)
set "YH_PLAT=uwp"

rem ---------- 4. version (auto-normalized in PowerShell) ----------
echo.
set "YH_VER_RAW="
set /p "YH_VER_RAW=Version (4 parts, auto-normalized, e.g. 1.0.5.0): "
if not defined YH_VER_RAW goto :cancelled

rem ---------- 5. changelog in Notepad; deploy after it is closed ----------
set "YH_NF_FILE=%YH_DATA%\PendingReleaseNewVersion\NewFeatures.txt"
if not exist "%YH_NF_FILE%" type nul > "%YH_NF_FILE%"
echo.
echo Opening NewFeatures.txt in Notepad.
echo Save and close the Notepad window to start deployment...
start "" /wait "%SystemRoot%\System32\notepad.exe" "%YH_NF_FILE%"

echo.
echo Deploying... version input: "%YH_VER_RAW%"
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -ExecutionPolicy Bypass -File "%YH_PS1%"

if errorlevel 5 goto :err_nofile
if errorlevel 3 goto :err_dupe
if errorlevel 2 goto :err_ver
if errorlevel 1 goto :err_other
goto :done_ok

:err_nofile
echo [ERROR] .msixbundle not found during deploy.
goto :cancelled

:err_ver
echo [ERROR] bad version; need 4 numeric parts after normalization.
goto :cancelled

:err_dupe
echo [WARN] this version already exists in Releases.json.
set "ANS="
set /p "ANS=Overwrite that entry with the pending package? (Y/N): "
if /i not "%ANS%"=="Y" goto :cancelled
set "YH_FORCE=1"
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -ExecutionPolicy Bypass -File "%YH_PS1%"
if errorlevel 1 goto :err_other
goto :done_ok

:err_other
echo [ERROR] deploy failed, see output above.
goto :cancelled

:done_ok
echo.
echo ==========================================
echo    Deploy OK
echo ==========================================
echo Server re-reads Releases.json on every check; no restart needed.
echo Files were moved out of PendingReleaseNewVersion.
call :cleanup
pause
exit /b 0

:cancelled
echo.
echo Aborted. Releases.json was not modified.
call :cleanup
pause
exit /b 1

:cleanup
if exist "%YH_PS1%" del /q "%YH_PS1%" >nul 2>nul
goto :eof

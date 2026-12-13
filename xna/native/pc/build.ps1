<#
.SYNOPSIS
  Builds the PC (Win32 + OpenGL) cmgfx backend and the shared rsx2d test with MSVC.

.EXAMPLE
  .\xna\native\pc\build.ps1                       # -> xna\native\pc\build\rsx2d_test_pc.exe
  .\xna\native\pc\build\rsx2d_test_pc.exe <dir>   # <dir> holds the .rsxt/.rgba test inputs;
                                                  # readbacks go to <dir>\out\
#>
param([switch]$Debug)
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$repo = (Resolve-Path "$here\..\..\..").Path
$vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
$vs = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (-not $vs) { throw 'MSVC (Visual Studio with the C++ tools) not found' }
$vcvars = Join-Path $vs 'VC\Auxiliary\Build\vcvars64.bat'
$out = Join-Path $here 'build'
New-Item -ItemType Directory -Force $out | Out-Null

$opt = if ($Debug) { '/Od /Zi' } else { '/O2' }
$src = @(
    "$here\cmgfx_pc.c",
    "$repo\ps3\rsx2d-test\source\main.c",
    "$repo\ps3\rsx2d-test\source\content.c"
) | ForEach-Object { "`"$_`"" }
$cl = "cl /nologo $opt /W3 /std:c11 /D_CRT_SECURE_NO_WARNINGS /I`"$repo\xna\native\rsx`" /I`"$here\test`" " +
      "/Fo`"$out\\`" /Fe`"$out\rsx2d_test_pc.exe`" $($src -join ' ') opengl32.lib user32.lib gdi32.lib"
cmd /c "call `"$vcvars`" >nul && $cl"
if ($LASTEXITCODE -ne 0) { throw "PC build failed ($LASTEXITCODE)" }
Write-Host "built $out\rsx2d_test_pc.exe"

<#
.SYNOPSIS
  Builds Charlie Murder through cil2c: game.exe + corlib + XNA layer -> C -> native program.
  Nothing produced here goes into the repository: the generated C is derived from the game.

.DESCRIPTION
  Stages (default: all PC stages):
    managed  build cil2c, the corlib and the XNA layer           -> <Work>\cil2c, <Work>\bin
    c        run cil2c over game.exe                              -> <Work>\gen\game.h, game_data.c, game_NN.c
    pc       compile the C with MSVC + cmgfx's OpenGL backend     -> <Work>\pc\charlie.exe
    title    lay out the title folder the program runs from       -> <Work>\title
             (the game's own data files, the converted content as Content\)
    run      run the PC build in <Work>\title (automation: -Shots, -ExitFrame, -Input)
  The PS3 build is ps3\build_game.ps1 (it reuses <Work>\gen\game.c).

.EXAMPLE
  .\tools\build_game.ps1                       # managed, c, pc, title
  .\tools\build_game.ps1 -Stage run -Shots 60,600 -ExitFrame 900
#>
param(
    [ValidateSet('all', 'managed', 'c', 'pc', 'title', 'run')]
    [string[]]$Stage = @('all'),
    [string]$Work = '',
    [string]$Game = '',              # game.exe (the carved CIL assembly)
    [string]$GameFiles = '',         # extracted package (raw data files)
    [string]$Content = '',           # converter output (tools/convert_content.py --out)
    [switch]$DebugC,                 # /Od /Zi instead of /O2
    [int]$Split = 24,                # number of C files for the method bodies
    [int[]]$Shots = @(),
    [int]$ExitFrame = -1,
    [string]$PadInput = ''
)
$ErrorActionPreference = 'Continue'   # native tools write progress to stderr; exit codes are checked
$repo = (Resolve-Path "$PSScriptRoot\..").Path
$cm = (Resolve-Path "$repo\..\cm360-work" -ErrorAction SilentlyContinue)
if (-not $Work) { $Work = "$cm\boot" }
if (-not $Game) { $Game = "$cm\managed\game.exe" }
if (-not $GameFiles) { $GameFiles = "$cm\game" }
if (-not $Content) { $Content = "$cm\content-out\ps3" }
New-Item -ItemType Directory -Force $Work | Out-Null
$all = $Stage -contains 'all'
function Has($s) { return $all -or ($Stage -contains $s) }
function Step($m) { Write-Output "== $m" }

if (Has 'managed') {
    Step 'managed: cil2c, corlib, XNA layer'
    dotnet build "$repo\compiler\Cil2C\Cil2C.csproj" -c Release -o "$Work\cil2c" --nologo -v q
    if ($LASTEXITCODE) { throw 'cil2c build failed' }
    dotnet build "$repo\xna\Xna\Cil2C.Xna.csproj" -c Release -o "$Work\bin" --nologo -v q
    if ($LASTEXITCODE) { throw 'XNA layer build failed' }
}

if (Has 'c') {
    Step "c: cil2c game.exe -> gen\game.h, game_data.c, game_NN.c ($Split files)"
    New-Item -ItemType Directory -Force "$Work\gen" | Out-Null
    Remove-Item "$Work\gen\game*.c", "$Work\gen\game*.h" -ErrorAction SilentlyContinue
    & dotnet "$Work\cil2c\cil2c.dll" -o "$Work\gen\game" --split $Split --include xna_native.h --include cmaudio.h $Game "$Work\bin\Cil2C.Xna.dll" "$Work\bin\Cil2C.Corlib.dll"
    if ($LASTEXITCODE) { throw 'cil2c failed' }
}

if (Has 'pc') {
    Step 'pc: MSVC'
    $vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
    $vs = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
    if (-not $vs) { throw 'MSVC (Visual Studio with the C++ tools) not found' }
    $vcvars = Join-Path $vs 'VC\Auxiliary\Build\vcvars64.bat'
    $out = "$Work\pc"
    New-Item -ItemType Directory -Force $out | Out-Null
    $opt = if ($DebugC) { '/Od /Zi' } else { '/O2 /Zi' }
    $src = @(Get-ChildItem "$Work\gen\game*.c" | ForEach-Object FullName) + (Get-ChildItem "$repo\runtime\*.c", "$repo\runtime\platform\*.c" | ForEach-Object FullName) +
           @("$repo\xna\native\xna_native.c", "$repo\xna\native\xna_net.c", "$repo\xna\native\xna_crypto.c", "$repo\xna\native\xna_celllink.c", "$repo\xna\native\monocypher\monocypher.c", "$repo\xna\native\pc\cmgfx_pc.c", "$repo\xna\native\pc\crash_pc.c") +
           @("$repo\xna\native\audio\cmaudio.c", "$repo\xna\native\audio\cmaudio_pc.c", "$repo\xna\native\audio\stb_vorbis.c")   # audio: docs/AUDIO.md
    $inc = "/I`"$repo\runtime`" /I`"$repo\xna\native`" /I`"$repo\xna\native\monocypher`" /I`"$repo\xna\native\rsx`" /I`"$repo\xna\native\audio`" /I`"$Work\gen`""
    # /bigobj: the generated file has more sections than the default COFF limit.
    # /fp:precise /fp:contract- : no FMA contraction, float results as in .NET.
    $cl = "cl /nologo /MP $opt /bigobj /W1 /std:c11 /fp:precise /D_CRT_SECURE_NO_WARNINGS $inc /F8388608 " +
          "/Fo`"$out\\`" /Fd`"$out\\`" /Fe`"$out\charlie.exe`" " + (($src | ForEach-Object { "`"$_`"" }) -join ' ') +
          ' /link /DEBUG /OPT:REF /STACK:8388608 opengl32.lib user32.lib gdi32.lib winmm.lib ws2_32.lib'
    cmd /c "call `"$vcvars`" >nul && $cl"
    if ($LASTEXITCODE) { throw "MSVC build failed ($LASTEXITCODE)" }
    Write-Output "built $out\charlie.exe"
}

if (Has 'title') {
    Step 'title: data folder'
    $t = "$Work\title"
    New-Item -ItemType Directory -Force $t | Out-Null
    # the game's own files: everything except the XNB/XACT content, the runtime and the package art
    Get-ChildItem $GameFiles -Directory | Where-Object { $_.Name -notin @('Content', 'Runtime') } | ForEach-Object {
        robocopy $_.FullName "$t\$($_.Name)" /E /NJH /NJS /NFL /NDL | Out-Null
    }
    Copy-Item "$GameFiles\*.resources" $t -Force
    if (-not (Test-Path "$t\Content")) { cmd /c mklink /J "$t\Content" "$Content" | Out-Null }
    Write-Output "title folder $t (Content -> $Content)"
}

if (Has 'run') {
    Step 'run'
    $t = "$Work\title"
    if ($Shots.Count) { $env:CM_SHOTS = ($Shots -join ',') } else { Remove-Item Env:CM_SHOTS -ErrorAction SilentlyContinue }
    if ($ExitFrame -ge 0) { $env:CM_EXIT = "$ExitFrame" } else { Remove-Item Env:CM_EXIT -ErrorAction SilentlyContinue }
    if ($PadInput) { $env:CM_INPUT = $PadInput } else { Remove-Item Env:CM_INPUT -ErrorAction SilentlyContinue }
    $env:CIL2C_ROOT = $t
    Push-Location $t
    try { & "$Work\pc\charlie.exe" 2>&1 | Tee-Object -FilePath "$Work\pc\run.log" }
    finally { Pop-Location }
}

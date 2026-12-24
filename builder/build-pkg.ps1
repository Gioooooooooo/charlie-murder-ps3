<#
.SYNOPSIS
  Charlie Murder PKG builder: your Xbox 360 copy of Charlie Murder in, an installable PS3 .pkg out, or a folder that
  plays in the browser.

.DESCRIPTION
  Everything runs on this PC from the files you give it; nothing of the game is downloaded or
  shipped with the builder.

    1  extract the Xbox Live Arcade package (STFS) and carve the game's .NET assembly
       (needs a XEX2 unpacker you provide: XexTool.exe or an xexunpack-compatible tool)
    2  convert the Xbox 360 content for the PS3 (textures, fonts, effects; audio when FFmpeg
       with the XMA2 decoder is installed)
    3  cil2c: the game's CIL -> C
    4  XMB icons from the package's own art
    5  ppu-gcc + PSL1GHT in WSL -> EBOOT.BIN, PARAM.SFO
    6  game folder CMUR00001 -> .pkg (finalized: installs on HEN and CFW) and an RPCS3 folder
       (dev_hdd0\game\CMUR00001), installed into your RPCS3 with -Rpcs3Dir

  With -Target web (part of the CellLink Game Builder) there is no WSL, no icons and no .pkg: Emscripten compiles the C of
  step 3 to WebAssembly, and the folder "Charlie Murder (Web)" gets it with the converted files, for CellLink's play page.
  It uses the work folder of a PS3 build from the same file, so what that has converted is used again.

.PARAMETER Game
  The Charlie Murder LIVE package file, or a folder extracted from it (with game.exe.xex).
.PARAMETER Target
  both (default): the .pkg and the RPCS3 folder; ps3: only the .pkg; rpcs3: only the RPCS3 folder; web: the folder for the browser.
.PARAMETER OutDir
  Where the result goes. Default: next to your game file; web: %USERPROFILE%\CellLink\Web Games.
.PARAMETER Rpcs3Dir
  Optional: your RPCS3 folder (with rpcs3.exe). The game is installed into its dev_hdd0\game\CMUR00001; what CellLink and
  the game keep there (saves, celllink_*.txt, net_install.bin) stays.
.PARAMETER Python
  Optional: the Python to use (the CellLink Game Builder passes its own).
.PARAMETER GameBuilder
  web only: the folder of the CellLink Game Builder, whose compiler setup and folder maker are used. Default: the folder
  above this builder's, as in the Game Builder's zip.
.PARAMETER KeyFile
  web only: your Xbox 360 key file. The Game Builder's own unpacker (ps3\builder\xexunpack.py) works with it, so no other one is needed.
.PARAMETER Look
  web only: say what is needed, and stop.
.PARAMETER BuilderVersion
  web only: what the folder's list names as the builder's version.
.PARAMETER Jobs
  web only: files compiled at the same time. Default: one less than the processor's threads, 8 at most.
#>
param(
    [string]$Game = '',
    [string]$XexTool = '',
    [string]$KeyFile = '',
    [string]$OutDir = '',
    [ValidateSet('both', 'ps3', 'rpcs3', 'web')][string]$Target = 'both',
    [string]$Rpcs3Dir = '',
    [string]$Python = '',
    [string]$GameBuilder = '',
    [string]$BuilderVersion = 'dev',
    [int]$Jobs = 0,
    [switch]$NoPrompt,
    [switch]$NoAudio,
    [switch]$Look,
    [switch]$KeepWork
)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$Builder = $PSScriptRoot
$Root = Split-Path -Parent $Builder
$Home_ = "$env:LOCALAPPDATA\CharlieMurderPS3"
$Distro = 'CharlieMurderPS3'
$AppId = 'CMUR00001'
$ContentId = "UP0001-${AppId}_00-0000000000000000"
$PkgName = 'Charlie Murder (PS3).pkg'
$RpcsName = 'Charlie Murder (RPCS3)'
$Web = $Target -eq 'web'
$WebName = 'Charlie Murder (Web)'
$Steps = if ($Web) { 5 } else { 7 }
New-Item -ItemType Directory -Force $Home_ | Out-Null
$SettingsFile = "$Home_\settings.json"
$Settings = try { Get-Content -LiteralPath $SettingsFile -Raw | ConvertFrom-Json } catch { $null }
if (-not $Settings) { $Settings = [pscustomobject]@{} }      # none yet, or cut off while it was written

# $part, $code, $with: for the Game Builder's window (Tell and Part are in its ps3\builder\web-target.ps1)
function Step($n, $m, $part) { Write-Host ''; Write-Host "[$n/$Steps] $m" -ForegroundColor Cyan; if ($Kit -and $part) { Part $part } }
function Say($m) { Write-Host "      $m" }
function Fail($m, $code = 'other', $with = @{}) {
    if ($Kit) { Tell (@{ t = 'error'; code = $code } + $with) }
    Write-Host ''; Write-Host "ERROR: $m" -ForegroundColor Red; exit 1
}
function WslPath($p) { return '/mnt/' + $p.Substring(0, 1).ToLower() + ($p.Substring(2) -replace '\\', '/') }
function Save-Setting($k, $v) {
    $Settings | Add-Member -NotePropertyName $k -NotePropertyValue $v -Force
    $Settings | ConvertTo-Json | Set-Content $SettingsFile -Encoding utf8
}
function Pick-File($title, $filter) {
    if ($NoPrompt) { return '' }
    Add-Type -AssemblyName System.Windows.Forms
    $d = New-Object System.Windows.Forms.OpenFileDialog
    $d.Title = $title; $d.Filter = $filter
    if ($d.ShowDialog() -eq 'OK') { return $d.FileName }
    return ''
}

$Kit = $null
if ($Web) {
    $Kit = @($GameBuilder, (Split-Path -Parent $Root)) | Where-Object { $_ -and (Test-Path -LiteralPath "$_\ps3\builder\setup-web-tools.py") -and (Test-Path -LiteralPath "$_\web\webfolder.py") } | Select-Object -First 1
    if (-not $Kit) { Fail 'the version for the browser is made by the CellLink Game Builder: drag your game onto "Make PS3 Game.bat" there.' }
    $Repo = $Kit
    . "$Kit\ps3\builder\web-target.ps1"      # Tell, Part, Need, Assert-Room, $WebTools
}

Write-Host '==========================================================' -ForegroundColor Yellow
Write-Host " Charlie Murder -> $(if ($Web) { 'browser' } else { 'PS3 PKG' }) builder (cil2c port)" -ForegroundColor Yellow
Write-Host '==========================================================' -ForegroundColor Yellow

# ---------------------------------------------------------------- inputs
if (-not $Game) { $Game = Pick-File 'Select your Charlie Murder Xbox Live Arcade package' 'All files (*.*)|*.*' }
if (-not $Game -or -not (Test-Path -LiteralPath $Game)) {
    Fail ('drag your Charlie Murder package (or the folder extracted from it) onto ' +
          $(if (Test-Path -LiteralPath "$Root\..\Make PS3 Game.bat") { '"Make PS3 Game.bat".' } else { '"Make Charlie Murder PKG.bat".' }))
}
$Game = (Resolve-Path -LiteralPath $Game).Path
if (Test-Path -LiteralPath $Game -PathType Container) {
    if (-not (Test-Path -LiteralPath "$Game\game.exe.xex")) {
        # a folder that holds the package file: take the largest file in it
        $cand = Get-ChildItem -LiteralPath $Game -File | Sort-Object Length -Descending | Select-Object -First 1
        if (-not $cand) { Fail "$Game has neither game.exe.xex nor a package file in it." }
        $Game = $cand.FullName
    }
}
if (-not $OutDir) { $OutDir = if ($Web) { "$env:USERPROFILE\CellLink\Web Games" } else { Split-Path -Parent $Game } }
$OutDir = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutDir)
Say "game:   $Game"

$Work = "$Home_\work"
$stamp = "{0}|{1}|{2}" -f $Game, (Get-Item -LiteralPath $Game).Length, (Get-Item -LiteralPath $Game).LastWriteTimeUtc.Ticks
# by size and date: a file that was moved or renamed is still the same. One that was cut off while it was written is empty: not the same
function Same-Input { return (Test-Path "$Work\input.txt") -and ("$(Get-Content "$Work\input.txt" -Raw -Encoding utf8 -ErrorAction SilentlyContinue)".Trim() -replace '^[^|]*') -eq ($stamp -replace '^[^|]*') }
# the work of a PS3 build from another file stays as it is
if ($Web -and (Test-Path "$Work\gen") -and -not (Same-Input)) {
    $Work = "$Home_\work-web"
    Say "work:   $Work, because the work of your PS3 build is from another file"
}
$sameGame = Same-Input
# is the content converted? An older version of this builder wrote its report also when files had failed
function Test-Converted {
    $r = "$Work\content\_report.json"
    try { return (Test-Path $r) -and (Get-Content $r -Raw -Encoding utf8 | ConvertFrom-Json).totals.errors -eq 0 } catch { return $false }      # cut off while it was written
}
$drive = Get-PSDrive ($Home_.Substring(0, 1))
if ($Web) {
    if ((Test-Path -LiteralPath $Game -PathType Container) -and -not (Test-Path -LiteralPath "$Game\Content")) { Fail "$Game has no Content folder: a part of the game is missing." 'changed-copy.folder' }
    $Tools = $WebTools
    $Dest = "$OutDir\$WebName"
    # MB that are still to be written: compiled code, the compiler, the extracted package, the converted content
    $need = 200
    if (-not (Test-Path -LiteralPath "$Tools\emscripten_config")) { $need += 420 }
    Show-WebTools
    if (-not ($sameGame -and (Test-Path "$Work\managed\game.exe"))) { $need += $(if (Test-Path -LiteralPath $Game -PathType Container) { 50 } else { 450 }) }
    if (-not ($sameGame -and (Test-Converted))) { $need += 1500 }
    elseif (-not $NoAudio -and -not (Test-Path "$Work\content\sfx\_audio_report.json")) { $need += 700 }
    Assert-Room $Home_ ($need * 1MB) 'the work files'
    # the folder's files are links to the converted ones, but on another drive they are copies
    if ($Dest.Substring(0, 1) -ne $drive.Name -and -not (Test-Path -LiteralPath "$Dest\celllink-web.json")) { Assert-Room $Dest 1500MB 'the game''s folder' }
} elseif ($drive.Free -lt 8GB) { Fail ("about 8 GB of free space is needed on {0}: (only {1:N1} GB free)." -f $drive.Name, ($drive.Free / 1GB)) }

if ($KeyFile -and $Kit -and -not $XexTool) {
    $XexTool = "$Kit\ps3\builder\xexunpack.py"
    $env:CELLLINK_KEY_FILE = (Resolve-Path -LiteralPath $KeyFile).Path
}
if (-not $XexTool -and -not $Look) {
    $found = @(Get-ChildItem -LiteralPath $Root, "$Root\xextool" -File -ErrorAction SilentlyContinue |
               Where-Object { $_.Name -match '^(xextool\.exe|xexunpack(\.py|\.exe)?)$' } | Select-Object -First 1)
    if ($found) { $XexTool = $found[0].FullName }
    elseif ($Settings.xex_tool -and (Test-Path -LiteralPath $Settings.xex_tool)) { $XexTool = $Settings.xex_tool }
    else {
        Write-Host ''
        Write-Host 'The game''s executable is encrypted. Select your XEX unpacker (XexTool.exe, or an'
        Write-Host 'xexunpack-compatible tool). Tip: put XexTool.exe next to this builder to skip this step.'
        $XexTool = Pick-File 'Select your XEX unpacker (XexTool.exe)' 'XEX unpacker (*.exe;*.py)|*.exe;*.py|All files (*.*)|*.*'
        if (-not $XexTool) { Fail 'a XEX unpacker is needed (this builder ships no keys).' }
    }
}
if (-not $KeyFile -and -not $Look) { Save-Setting 'xex_tool' $XexTool }
Say "unpacker: $XexTool"

if (-not $Python) { $Python = "$Builder\python\python.exe" }
if (-not (Test-Path -LiteralPath $Python)) { $Python = (Get-Command python -ErrorAction SilentlyContinue).Source }
if (-not $Python) { Fail 'Python not found (the release zip has its own in builder\python).' 'other.broken' }
$Cil2C = "$Builder\bin\cil2c.exe"
if (-not (Test-Path -LiteralPath $Cil2C)) { Fail "missing $Cil2C (use the release zip, or run builder\package-release.ps1)." 'other.broken' }

if ($Web) {      # before the long work: can the folder be made there?
    & $Python -I -X utf8 "$Kit\web\webfolder.py" cm $Dest --look
    if ($LASTEXITCODE) {
        Fail 'the folder for the browser can''t be made there (see above). Choose another place with -OutDir.' 'other.place' @{ folder = $Dest }
    }
    if ($Look -or $env:CELLLINK_PROGRESS) { Need-Decoder "$(if ($sameGame) { $Work } else { "$Home_\work-new" })\content\sfx\_audio_report.json" }
    Stop-Looking
}
if ((Test-Path "$Work\input.txt") -and -not $sameGame) {
    Say 'a different game file than last time: starting over'
    Remove-Item -Recurse -Force $Work
}
New-Item -ItemType Directory -Force $Work | Out-Null
Set-Content "$Work\input.txt" $stamp -Encoding utf8      # a path can have letters that the PC's code page lacks
$started = Get-Date

# ---------------------------------------------------------------- 1. toolchain
if ($Web) {
    Step 1 'the compiler for the browser version' 'tools'
    & $Python -I -X utf8 -u "$Kit\ps3\builder\setup-web-tools.py" --to $Tools
    if ($LASTEXITCODE) { Fail 'the compiler for the browser version is not complete (see above). Start again to go on.' }
} else {
    Step 1 'PS3 toolchain (WSL)'
    & powershell -NoProfile -ExecutionPolicy Bypass -File "$Builder\setup-wsl.ps1" -Distro $Distro -Home_ $Home_
    if ($LASTEXITCODE -eq 3) { exit 3 }
    if ($LASTEXITCODE) { Fail 'setting up the PS3 toolchain failed (see above).' }
}

# ---------------------------------------------------------------- 2. extract
Step 2 'extract the package and the game code' 'extract'
$GameFiles = if (Test-Path -LiteralPath $Game -PathType Container) { $Game } else { "$Work\game" }
if (-not (Test-Path "$Work\managed\game.exe")) {
    & $Python -X utf8 "$Root\tools\extract_package.py" $Game $Work --xexunpack $XexTool
    if ($LASTEXITCODE) { Fail 'extraction failed: is this the Charlie Murder XBLA package, and does your XEX unpacker work?' 'changed-copy' }
} else { Say 'already done' }
if (-not (Test-Path -LiteralPath "$GameFiles\Content")) { Fail "$GameFiles has no Content folder: this does not look like Charlie Murder." 'changed-copy' }

# ---------------------------------------------------------------- 3. content
Step 3 "convert the content$(if (-not $Web) { ' for the PS3' }) (the longest step)" 'sound'
$Content = "$Work\content"
$converted = Test-Converted
$sound = Test-Path "$Content\sfx\_audio_report.json"      # written after the last bank
if (-not $converted -or -not $sound) {
    $args3 = @("$Root\tools\convert_content.py", '--game', "$GameFiles\Content", '--out', $Content)
    $ff = $null
    if (-not $NoAudio) {
        if (Get-Command Find-Decoder -ErrorAction SilentlyContinue) { $ff = Find-Decoder }      # the Game Builder's
        else {
            $ff = (Get-Command ffmpeg -ErrorAction SilentlyContinue).Source
            if ($ff -and -not ((& $ff -hide_banner -decoders 2>$null) -match '\bxma2\b')) { $ff = $null }
        }
    }
    if ($ff) { $args3 += @($(if ($converted) { '--audio-only' } else { '--audio-build' }), '--ffmpeg', $ff); Say "audio: decoding the XMA sound with $ff" }
    elseif ($NoAudio) { Say 'audio: skipped (-NoAudio), so the game will be silent' }
    elseif ($Kit) { Say 'audio: this PC has nothing that can decode the sound (Windows'' media parts are missing), so the game will be silent' }
    else { Say 'audio: FFmpeg (with the XMA2 decoder) not found, so the game will be silent. Install FFmpeg and run again for sound.' }
    if ($ff -or -not $converted) {
        & $Python -X utf8 @args3
        if ($LASTEXITCODE) {
            Fail ("files of the game could not be converted (""error"" in the lines above says which). They are damaged$(if ($NoAudio -or -not $ff) { '' } else { ', or FFmpeg failed' }):`n" +
                  "       copy the game from your Xbox 360 again, then start again.") $(if ($GameFiles -eq $Game) { 'changed-copy.folder' } elseif ($NoAudio -or -not $ff) { 'changed-copy' } else { 'other' })
        }
    }
} else { Say 'already done' }
# the effect programs (bloom, colours, blur, water). Every time: it takes seconds, and older work folders have none
$argsFx = @("$Root\tools\build_effects.py", '--game', "$GameFiles\Content", '--out', $Content)
if (-not $Web) { $argsFx += @('--cgcomp', '--distro', $Distro) }
$said = & $Python -X utf8 @argsFx
if ($LASTEXITCODE) { $said | ForEach-Object { Say $_ }; Fail 'building the effect programs failed.' }
Say ("effects: {0} programs" -f @(Get-ChildItem "$Content\fx\*.params").Count)

# ---------------------------------------------------------------- the browser's way ends here
if ($Web) {
    Step 4 'compile the game for the browser (cil2c and Emscripten, a few minutes)'
    $WebBuild = "$Work\web"
    # web\build.py goes by the files' dates, but a newer builder's files can be older than what the last one compiled
    $srcStamp = (@($Root, $Tools) + @(Get-ChildItem -LiteralPath "$Root\runtime", "$Root\xna\native", "$Root\web" -Recurse -File | Where-Object { $_.Extension -in '.c', '.h' -or $_.Name -eq 'build.py' } |
                 Sort-Object FullName | ForEach-Object { (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash })) -join ','
    if ((Test-Path "$WebBuild\obj") -and -not ((Test-Path "$WebBuild\builder.txt") -and "$(Get-Content "$WebBuild\builder.txt" -Raw)".Trim() -eq $srcStamp)) {
        Say 'a newer builder than last time: compiling everything again'
        Remove-Item -Recurse -Force "$WebBuild\obj"
    }
    New-Item -ItemType Directory -Force $WebBuild | Out-Null
    Set-Content "$WebBuild\builder.txt" $srcStamp -Encoding utf8
    if ($Jobs -lt 1) { $Jobs = [Math]::Min(8, [Math]::Max(1, [Environment]::ProcessorCount - 1)) }
    $me = Get-Process -Id $PID
    $normal = $me.PriorityClass
    try {
        $env:EMSDK_DIR = $Tools
        if ($normal -eq 'Normal') { $me.PriorityClass = 'BelowNormal' }      # so that the PC can be used meanwhile; the compiler takes it over
        & $Python -I -X utf8 -u "$Root\web\build.py" "$Work\managed\game.exe" $WebBuild --compiler "$Builder\bin" --stage 'c,wasm' --jobs $Jobs
    } finally { $env:EMSDK_DIR = $null; $me.PriorityClass = $normal }
    if ($LASTEXITCODE) { Fail 'compiling for the browser failed (see above). Start again to go on: what has been compiled stays.' }

    Step 5 'the folder for the browser' 'folder'
    & $Python -I -X utf8 -u "$Kit\web\webfolder.py" cm $Dest --build $WebBuild --files $GameFiles --content $Content --version $BuilderVersion
    if ($LASTEXITCODE -eq 3) {      # files that lie here, or in the player's own folder
        Remove-Item -Recurse -Force $Content, "$Work\game", "$Work\managed" -ErrorAction SilentlyContinue
        Fail ("some files were damaged since the last time (see above). The work files are deleted now: start again, and they are made anew.`n" +
              "       If you see this again, your copy of the game is damaged: copy it from your Xbox 360 again.")
    }
    if ($LASTEXITCODE) { Fail 'the folder was not made (see above). If the game is open in the browser, close it there; then start again.' 'other.open' }
    $missing = @((Get-Content -LiteralPath "$Dest\celllink-web.json" -Raw -Encoding utf8 | ConvertFrom-Json).missing)
    Tell @{ t = 'done'; folder = $Dest; name = $WebName; missing = $missing }
    if (-not $KeepWork) { Remove-Item -Recurse -Force "$Work\unpacked" -ErrorAction SilentlyContinue }

    Write-Host ''
    Write-Host '==========================================================' -ForegroundColor Green
    Write-Host (" Done in {0:N0} min" -f ((Get-Date) - $started).TotalMinutes) -ForegroundColor Green
    Write-Host " Browser: $Dest" -ForegroundColor Green
    if ($missing -contains 'sound') { Write-Host '   no sound.' -ForegroundColor Yellow }
    Write-Host '==========================================================' -ForegroundColor Green
    Write-Host ' To play: open the game''s page on the CellLink website in Chrome, Edge or Firefox, press "Web play" and choose this folder.'
    Write-Host " Work files (re-used by the next build): $Work"
    Write-Host ' Everything made here contains the game: keep it for yourself, never share or upload it.'
    exit 0
}

# ---------------------------------------------------------------- 4. cil2c
Step 4 'cil2c: compile the game''s .NET code to C'
$Gen = "$Work\gen"
# the XNA layer (netplay, CellLink) is compiled to C with the game: a newer builder makes it again
$binStamp = (@("$Cil2C", "$Builder\bin\Cil2C.Xna.dll", "$Builder\bin\Cil2C.Corlib.dll") | ForEach-Object { (Get-FileHash -LiteralPath $_ -Algorithm SHA256).Hash }) -join ','
if ((Test-Path "$Gen\game.h") -and -not ((Test-Path "$Gen\builder.txt") -and "$(Get-Content "$Gen\builder.txt" -Raw)".Trim() -eq $binStamp)) {
    Say 'a newer builder than last time: compiling the game code again'
    Remove-Item -Recurse -Force $Gen
}
if (-not (Test-Path "$Gen\game.h")) {
    New-Item -ItemType Directory -Force $Gen | Out-Null
    & $Cil2C -o "$Gen\game" --split 24 --include xna_native.h --include cmaudio.h "$Work\managed\game.exe" "$Builder\bin\Cil2C.Xna.dll" "$Builder\bin\Cil2C.Corlib.dll"
    if ($LASTEXITCODE) { Remove-Item -Recurse -Force $Gen; Fail 'cil2c failed.' }
    Set-Content "$Gen\builder.txt" $binStamp
} else { Say 'already done' }

# ---------------------------------------------------------------- 5. icons
Step 5 'XMB icons from the package art'
$Icons = "$Work\icons"
New-Item -ItemType Directory -Force $Icons | Out-Null
Add-Type -AssemblyName System.Drawing
function Make-Icon($w, $h, $bw, $x0, $out) {
    $bmp = New-Object System.Drawing.Bitmap $w, $h
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.Clear([System.Drawing.Color]::FromArgb(255, 20, 10, 10))
    $g.InterpolationMode = 'HighQualityBicubic'
    $banner = "$GameFiles\OfferBanner.png"
    if (Test-Path -LiteralPath $banner) {
        $img = [System.Drawing.Image]::FromFile($banner)
        $bh = [int]($img.Height * $bw / $img.Width)
        $g.DrawImage($img, $x0, [int](($h - $bh) / 2), $bw, $bh)
        $img.Dispose()
    }
    $g.Dispose()
    $bmp.Save($out, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
}
Make-Icon 320 176 320 0 "$Icons\ICON0.PNG"
Make-Icon 1000 560 800 100 "$Icons\PIC0.PNG"
Say 'ICON0.PNG, PIC0.PNG'

# ---------------------------------------------------------------- 6. PS3 build
Step 6 'compile for the PS3 (ppu-gcc, several minutes)'
$Ps3 = "$Work\ps3"
New-Item -ItemType Directory -Force $Ps3 | Out-Null
wsl.exe -d $Distro -u root -- env "CM_ICONS=$(WslPath $Icons)" bash (WslPath "$Root\ps3\build_game.sh") (WslPath $Gen) (WslPath $Ps3) -O1
if ($LASTEXITCODE -or -not (Test-Path "$Ps3\EBOOT.BIN")) { Fail 'the PS3 build failed (see above).' }

# ---------------------------------------------------------------- 7. package
Step 7 'game folder and .pkg'
$PkgRoot = "$Work\pkgroot\$AppId"
if (Test-Path "$Work\pkgroot") { Remove-Item -Recurse -Force "$Work\pkgroot" }
New-Item -ItemType Directory -Force "$PkgRoot\USRDIR" | Out-Null
Copy-Item "$Ps3\PARAM.SFO" "$PkgRoot\PARAM.SFO"
Copy-Item "$Ps3\EBOOT.BIN" "$PkgRoot\USRDIR\EBOOT.BIN"
Copy-Item "$Icons\ICON0.PNG", "$Icons\PIC0.PNG" $PkgRoot
# the game's own folders: a player's folder can hold other things
Get-ChildItem -LiteralPath $GameFiles -Directory | Where-Object { $_.Name -in 'AvatarAwards', 'character', 'clothes', 'draw', 'food', 'gfx', 'loading', 'map', 'monster', 'scene', 'smashable', 'weapons', 'worldmap' } | ForEach-Object {
    robocopy $_.FullName "$PkgRoot\USRDIR\$($_.Name)" /E /NJH /NJS /NFL /NDL /NP | Out-Null
}
Get-ChildItem -LiteralPath $GameFiles -Filter *.resources -File | ForEach-Object { Copy-Item -LiteralPath $_.FullName "$PkgRoot\USRDIR\" }
robocopy $Content "$PkgRoot\USRDIR\Content" /E /NJH /NJS /NFL /NDL /NP /XF '_*' '*.fcg' '*.glsl' | Out-Null
$size = (Get-ChildItem $PkgRoot -Recurse -File | Measure-Object Length -Sum).Sum
Say ("game folder: {0:N0} MB" -f ($size / 1MB))

New-Item -ItemType Directory -Force $OutDir | Out-Null
$results = @()
if ($Target -in 'both', 'ps3') {
    $tmpPkg = "$Work\pkg.pkg"
    Remove-Item $tmpPkg -ErrorAction SilentlyContinue
    # no shell variables in the command: wsl.exe would expand them with the Windows environment
    wsl.exe -d $Distro -u root -- bash -c ("/usr/local/ps3dev/bin/pkg --contentid $ContentId '" + (WslPath "$Work\pkgroot\$AppId") + "/' '" + (WslPath $tmpPkg) + "' && /usr/local/ps3dev/bin/package_finalize '" + (WslPath $tmpPkg) + "'")
    if ($LASTEXITCODE -or -not (Test-Path $tmpPkg)) { Fail 'making the .pkg failed (see above).' }
    $final = Join-Path $OutDir $PkgName
    Move-Item $tmpPkg $final -Force
    $results += ("PS3:   {0} ({1:N0} MB)" -f $final, ((Get-Item -LiteralPath $final).Length / 1MB))
}
if ($Target -in 'both', 'rpcs3') {
    # RPCS3 boots the same game folder (its EBOOT.BIN is an NPDRM SELF with a free licence)
    $rp = Join-Path $OutDir $RpcsName
    if (Test-Path -LiteralPath $rp) { Remove-Item -Recurse -Force -LiteralPath $rp }
    New-Item -ItemType Directory -Force "$rp\dev_hdd0\game" | Out-Null
    Move-Item "$Work\pkgroot\$AppId" "$rp\dev_hdd0\game\$AppId"
    @('Charlie Murder for RPCS3, made by the Charlie Murder builder', '',
      'Copy dev_hdd0 into your RPCS3 folder (the one with rpcs3.exe), then start Charlie Murder from RPCS3''s game list.',
      'Online play: the CellLink app sets up this RPCS3 for Quick Match and invites.',
      'Everything here contains the game: keep it for yourself, never share or upload it.') | Set-Content -LiteralPath "$rp\README.txt" -Encoding ascii
    $results += "RPCS3: $rp"
    if ($Rpcs3Dir) {
        if (-not (Test-Path -LiteralPath "$Rpcs3Dir\rpcs3.exe")) { Fail "$Rpcs3Dir has no rpcs3.exe." }
        Write-Host "      installing into $Rpcs3Dir"
        # copies over what is there: saves and CellLink's files in the folder stay
        robocopy "$rp\dev_hdd0" "$Rpcs3Dir\dev_hdd0" /E /NJH /NJS /NFL /NDL /NP | Out-Null
        if ($LASTEXITCODE -ge 8) { Fail "copying into $Rpcs3Dir failed (robocopy $LASTEXITCODE)" }
        $results += "       installed into $Rpcs3Dir"
    } else { $results += '       (copy its dev_hdd0 folder into your RPCS3 folder)' }
}
Remove-Item -Recurse -Force "$Work\pkgroot"
if (-not $KeepWork) {
    # keep the slow, reusable parts (converted content, generated C); drop the rest
    Remove-Item -Recurse -Force "$Work\ps3", "$Work\unpacked" -ErrorAction SilentlyContinue
}

Write-Host ''
Write-Host '==========================================================' -ForegroundColor Green
Write-Host (" Done in {0:N0} min" -f ((Get-Date) - $started).TotalMinutes) -ForegroundColor Green
$results | ForEach-Object { Write-Host " $_" -ForegroundColor Green }
Write-Host '==========================================================' -ForegroundColor Green
Write-Host ' Install: copy it to a FAT32 USB stick (or the PS3 over FTP),'
Write-Host ' then on a PS3 with HEN or CFW: Package Manager > Install Package Files.'
Write-Host ' RPCS3: the RPCS3 folder above (or File > Install Packages/Raps/Edats with the .pkg).'
Write-Host " Work files (re-used by the next build): $Work"
exit 0

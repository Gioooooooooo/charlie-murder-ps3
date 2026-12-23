<#
.SYNOPSIS
  Charlie Murder PKG builder: your Xbox 360 copy of Charlie Murder in, an installable PS3 .pkg out.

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

.PARAMETER Game
  The Charlie Murder LIVE package file, or a folder extracted from it (with game.exe.xex).
.PARAMETER Target
  both (default): the .pkg and the RPCS3 folder; ps3: only the .pkg; rpcs3: only the RPCS3 folder.
.PARAMETER Rpcs3Dir
  Optional: your RPCS3 folder (with rpcs3.exe). The game is installed into its dev_hdd0\game\CMUR00001; what CellLink and
  the game keep there (saves, celllink_*.txt, net_install.bin) stays.
.PARAMETER Python
  Optional: the Python to use (the CellLink Game Builder passes its own).
#>
param(
    [string]$Game = '',
    [string]$XexTool = '',
    [string]$OutDir = '',
    [ValidateSet('both', 'ps3', 'rpcs3')][string]$Target = 'both',
    [string]$Rpcs3Dir = '',
    [string]$Python = '',
    [switch]$NoPrompt,
    [switch]$NoAudio,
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
New-Item -ItemType Directory -Force $Home_ | Out-Null
$SettingsFile = "$Home_\settings.json"
$Settings = if (Test-Path $SettingsFile) { Get-Content $SettingsFile -Raw | ConvertFrom-Json } else { [pscustomobject]@{} }

function Step($n, $m) { Write-Host ''; Write-Host "[$n/7] $m" -ForegroundColor Cyan }
function Say($m) { Write-Host "      $m" }
function Fail($m) { Write-Host ''; Write-Host "ERROR: $m" -ForegroundColor Red; exit 1 }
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

Write-Host '==========================================================' -ForegroundColor Yellow
Write-Host ' Charlie Murder -> PS3 PKG builder (cil2c port)'            -ForegroundColor Yellow
Write-Host '==========================================================' -ForegroundColor Yellow

# ---------------------------------------------------------------- inputs
if (-not $Game) { $Game = Pick-File 'Select your Charlie Murder Xbox Live Arcade package' 'All files (*.*)|*.*' }
if (-not $Game -or -not (Test-Path $Game)) { Fail 'drag your Charlie Murder package (or the folder extracted from it) onto "Make Charlie Murder PKG.bat".' }
$Game = (Resolve-Path $Game).Path
if (Test-Path $Game -PathType Container) {
    if (-not (Test-Path "$Game\game.exe.xex")) {
        # a folder that holds the package file: take the largest file in it
        $cand = Get-ChildItem $Game -File | Sort-Object Length -Descending | Select-Object -First 1
        if (-not $cand) { Fail "$Game has neither game.exe.xex nor a package file in it." }
        $Game = $cand.FullName
    }
}
if (-not $OutDir) { $OutDir = Split-Path -Parent $Game }
Say "game:   $Game"

$drive = Get-PSDrive ($Home_.Substring(0, 1))
if ($drive.Free -lt 8GB) { Fail ("about 8 GB of free space is needed on {0}: (only {1:N1} GB free)." -f $drive.Name, ($drive.Free / 1GB)) }

if (-not $XexTool) {
    $found = @(Get-ChildItem $Root, "$Root\xextool" -File -ErrorAction SilentlyContinue |
               Where-Object { $_.Name -match '^(xextool\.exe|xexunpack(\.py|\.exe)?)$' } | Select-Object -First 1)
    if ($found) { $XexTool = $found[0].FullName }
    elseif ($Settings.xex_tool -and (Test-Path $Settings.xex_tool)) { $XexTool = $Settings.xex_tool }
    else {
        Write-Host ''
        Write-Host 'The game''s executable is encrypted. Select your XEX unpacker (XexTool.exe, or an'
        Write-Host 'xexunpack-compatible tool). Tip: put XexTool.exe next to this builder to skip this step.'
        $XexTool = Pick-File 'Select your XEX unpacker (XexTool.exe)' 'XEX unpacker (*.exe;*.py)|*.exe;*.py|All files (*.*)|*.*'
        if (-not $XexTool) { Fail 'a XEX unpacker is needed (this builder ships no keys).' }
    }
}
Save-Setting 'xex_tool' $XexTool
Say "unpacker: $XexTool"

if (-not $Python) { $Python = "$Builder\python\python.exe" }
if (-not (Test-Path $Python)) { $Python = (Get-Command python -ErrorAction SilentlyContinue).Source }
if (-not $Python) { Fail 'Python not found (the release zip has its own in builder\python).' }
$Cil2C = "$Builder\bin\cil2c.exe"
if (-not (Test-Path $Cil2C)) { Fail "missing $Cil2C (use the release zip, or run builder\package-release.ps1)." }

$Work = "$Home_\work"
$stamp = "{0}|{1}|{2}" -f $Game, (Get-Item $Game).Length, (Get-Item $Game).LastWriteTimeUtc.Ticks
if ((Test-Path "$Work\input.txt") -and ((Get-Content "$Work\input.txt" -Raw).Trim() -ne $stamp)) {
    Say 'a different game file than last time: starting over'
    Remove-Item -Recurse -Force $Work
}
New-Item -ItemType Directory -Force $Work | Out-Null
Set-Content "$Work\input.txt" $stamp
$started = Get-Date

# ---------------------------------------------------------------- 1. toolchain
Step 1 'PS3 toolchain (WSL)'
& powershell -NoProfile -ExecutionPolicy Bypass -File "$Builder\setup-wsl.ps1" -Distro $Distro -Home_ $Home_
if ($LASTEXITCODE -eq 3) { exit 3 }
if ($LASTEXITCODE) { Fail 'setting up the PS3 toolchain failed (see above).' }

# ---------------------------------------------------------------- 2. extract
Step 2 'extract the package and the game code'
$GameFiles = if (Test-Path $Game -PathType Container) { $Game } else { "$Work\game" }
if (-not (Test-Path "$Work\managed\game.exe")) {
    & $Python "$Root\tools\extract_package.py" $Game $Work --xexunpack $XexTool
    if ($LASTEXITCODE) { Fail 'extraction failed: is this the Charlie Murder XBLA package, and does your XEX unpacker work?' }
} else { Say 'already done' }
if (-not (Test-Path "$GameFiles\Content")) { Fail "$GameFiles has no Content folder: this does not look like Charlie Murder." }

# ---------------------------------------------------------------- 3. content
Step 3 'convert the content for the PS3 (the longest step)'
$Content = "$Work\content"
if (-not (Test-Path "$Content\_report.json")) {
    $args3 = @("$Root\tools\convert_content.py", '--game', "$GameFiles\Content", '--out', $Content)
    $ff = $null
    if (-not $NoAudio) {
        $ff = (Get-Command ffmpeg -ErrorAction SilentlyContinue).Source
        if ($ff -and -not ((& $ff -hide_banner -decoders 2>$null) -match '\bxma2\b')) { $ff = $null }
    }
    if ($ff) { $args3 += @('--audio-build', '--ffmpeg', $ff); Say "audio: decoding the XMA sound with $ff" }
    else { Say 'audio: FFmpeg (with the XMA2 decoder) not found, so the game will be silent. Install FFmpeg and run again for sound.' }
    & $Python @args3
    if ($LASTEXITCODE) { Fail 'content conversion failed.' }
} else { Say 'already done' }

# ---------------------------------------------------------------- 4. cil2c
Step 4 'cil2c: compile the game''s .NET code to C'
$Gen = "$Work\gen"
# the XNA layer (netplay, CellLink) is compiled to C with the game: a newer builder makes it again
$binStamp = (@("$Cil2C", "$Builder\bin\Cil2C.Xna.dll", "$Builder\bin\Cil2C.Corlib.dll") | ForEach-Object { (Get-FileHash $_ -Algorithm SHA256).Hash }) -join ','
if ((Test-Path "$Gen\game.h") -and -not ((Test-Path "$Gen\builder.txt") -and (Get-Content "$Gen\builder.txt" -Raw).Trim() -eq $binStamp)) {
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
    if (Test-Path $banner) {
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
Get-ChildItem $GameFiles -Directory | Where-Object { $_.Name -notin @('Content', 'Runtime') } | ForEach-Object {
    robocopy $_.FullName "$PkgRoot\USRDIR\$($_.Name)" /E /NJH /NJS /NFL /NDL /NP | Out-Null
}
Copy-Item "$GameFiles\*.resources" "$PkgRoot\USRDIR\"
robocopy $Content "$PkgRoot\USRDIR\Content" /E /NJH /NJS /NFL /NDL /NP /XF '_*' | Out-Null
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
    $results += ("PS3:   {0} ({1:N0} MB)" -f $final, ((Get-Item $final).Length / 1MB))
}
if ($Target -in 'both', 'rpcs3') {
    # RPCS3 boots the same game folder (its EBOOT.BIN is an NPDRM SELF with a free licence)
    $rp = Join-Path $OutDir $RpcsName
    if (Test-Path $rp) { Remove-Item -Recurse -Force $rp }
    New-Item -ItemType Directory -Force "$rp\dev_hdd0\game" | Out-Null
    Move-Item "$Work\pkgroot\$AppId" "$rp\dev_hdd0\game\$AppId"
    @('Charlie Murder for RPCS3, made by the Charlie Murder builder', '',
      'Copy dev_hdd0 into your RPCS3 folder (the one with rpcs3.exe), then start Charlie Murder from RPCS3''s game list.',
      'Online play: the CellLink app sets up this RPCS3 for Quick Match and invites.',
      'Everything here contains the game: keep it for yourself, never share or upload it.') | Set-Content "$rp\README.txt" -Encoding ascii
    $results += "RPCS3: $rp"
    if ($Rpcs3Dir) {
        if (-not (Test-Path "$Rpcs3Dir\rpcs3.exe")) { Fail "$Rpcs3Dir has no rpcs3.exe." }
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

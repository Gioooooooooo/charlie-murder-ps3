<#
.SYNOPSIS
  Builds Charlie Murder for the PS3 (ppu-gcc in the WSL1 Arch distro), installs it as a game
  folder in RPCS3's dev_hdd0 and boots it.

.DESCRIPTION
  Stages (default: build, install):
    build    ps3/build_game.sh over <Work>\gen (cil2c --split output (from tools\build_game.ps1 -Stage c)
             -> <Work>\ps3\charlie.elf, .self, .fake.self, .debug.elf, PARAM.SFO
    install  <Rpcs3Dir>\dev_hdd0\game\CMUR00001\PARAM.SFO and USRDIR\EBOOT.BIN, plus the
             title files (the game's data and the converted content) in USRDIR
    run      boot USRDIR\EBOOT.BIN in RPCS3 with ps3\rpcs3-game.yml; RPCS3's TTY log and the
             game's own log (USRDIR\cm_log.txt) are the output
  Nothing produced here goes into the repository.

.EXAMPLE
  .\ps3\build_game.ps1
  .\ps3\build_game.ps1 -Stage run
#>
param(
    [ValidateSet('build', 'install', 'run')]
    [string[]]$Stage = @('build', 'install'),
    [string]$Work = '',
    [string]$GameOpt = '-O1',
    [string]$Distro = 'Arch',
    [string]$Rpcs3Dir = "$env:USERPROFILE\Desktop\rpcs3",
    [string]$AppId = 'CMUR00001',
    [string]$Config = ''
)
$ErrorActionPreference = 'Continue'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$repo = Split-Path -Parent $here
if (-not $Work) { $Work = (Resolve-Path "$repo\..\cm360-work\boot").Path }
if (-not $Config) { $Config = "$here\rpcs3-game.yml" }
function WslPath($p) { $d = $p.Substring(0, 1).ToLower(); return "/mnt/$d" + ($p.Substring(2) -replace '\\', '/') }
$out = "$Work\ps3"
$game = "$Rpcs3Dir\dev_hdd0\game\$AppId"

if ($Stage -contains 'build') {
    New-Item -ItemType Directory -Force $out | Out-Null
    wsl -d $Distro -u root -- bash (WslPath "$here\build_game.sh") (WslPath "$Work\gen") (WslPath $out) $GameOpt
    if ($LASTEXITCODE -ne 0) { throw "PS3 build failed ($LASTEXITCODE)" }
}

if ($Stage -contains 'install') {
    New-Item -ItemType Directory -Force "$game\USRDIR" | Out-Null
    Copy-Item "$out\PARAM.SFO" "$game\PARAM.SFO" -Force
    Copy-Item "$out\EBOOT.BIN" "$game\USRDIR\EBOOT.BIN" -Force
    # XMB icons
    foreach ($icon in @('ICON0.PNG', 'PIC0.PNG', 'PIC1.PNG')) {
        if (Test-Path "$out\$icon") { Copy-Item "$out\$icon" "$game\$icon" -Force }
    }
    $title = "$Work\title"
    Get-ChildItem $title -Directory | Where-Object { $_.Name -notin @('Content', 'shots', 'save') } | ForEach-Object {
        robocopy $_.FullName "$game\USRDIR\$($_.Name)" /E /NJH /NJS /NFL /NDL | Out-Null
    }
    Copy-Item "$title\*.resources" "$game\USRDIR\" -Force
    # the converted content (~650 MB) is copied once and then kept in sync
    $content = (Get-Item "$title\Content").Target
    if (-not $content) { $content = "$title\Content" }
    robocopy $content "$game\USRDIR\Content" /E /NJH /NJS /NFL /NDL /XO | Out-Null
    Write-Output "installed $game"
}

if ($Stage -contains 'run') {
    $rp = "$Rpcs3Dir\rpcs3.exe"
    Remove-Item "$game\USRDIR\cm_log.txt" -ErrorAction SilentlyContinue
    Start-Process -FilePath $rp -ArgumentList @('--no-gui', '--config', "`"$Config`"", "`"$game\USRDIR\EBOOT.BIN`"") -WorkingDirectory $Rpcs3Dir
    Write-Output "RPCS3 started: $game\USRDIR\EBOOT.BIN"
}

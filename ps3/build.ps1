<#
.SYNOPSIS
  Builds the PS3 programs with the PSL1GHT toolchain installed in a WSL1 distro.

.EXAMPLE
  .\ps3\build.ps1                 # build everything -> ps3\build\<program>\
  .\ps3\build.ps1 -Action pkg     # also make NPDRM .pkg files
  .\ps3\build.ps1 -Action runtime-check   # compile runtime\*.c with ppu-gcc (objects only)
  .\ps3\build.ps1 -Run            # build, then boot hello_rsx in RPCS3
#>
param(
    [ValidateSet('all', 'pkg', 'clean', 'runtime-check')]
    [string]$Action = 'all',
    [string]$Distro = 'Arch',
    [switch]$Run,
    [string]$Rpcs3 = "$env:USERPROFILE\Desktop\rpcs3\rpcs3.exe"
)
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path

# C:\foo\bar -> /mnt/c/foo/bar
$drive = $here.Substring(0, 1).ToLower()
$wslPath = "/mnt/$drive" + ($here.Substring(2) -replace '\\', '/')

wsl -d $Distro -u root -- bash "$wslPath/build.sh" $Action
if ($LASTEXITCODE -ne 0) { throw "PS3 build failed ($LASTEXITCODE)" }

if ($Run) {
    $elf = Join-Path $here 'build\hello_rsx\hello_rsx.elf'
    if (-not (Test-Path $Rpcs3)) { throw "RPCS3 not found at $Rpcs3" }
    # per-boot override (ps3\rpcs3-homebrew.yml); the global RPCS3 config is left alone.
    $cfg = Join-Path $here 'rpcs3-homebrew.yml'
    Start-Process -FilePath $Rpcs3 -ArgumentList @('--no-gui', '--config', "`"$cfg`"", "`"$elf`"") -WorkingDirectory (Split-Path $Rpcs3)
}

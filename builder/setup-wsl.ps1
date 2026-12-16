<#
.SYNOPSIS
  Creates the WSL distro that holds the PS3 toolchain for the Charlie Murder PKG builder.

.DESCRIPTION
  No Docker and no Microsoft Store distro needed. The pinned layers of the Docker Hub image
  hldtux/ps3dev (Debian trixie + build tools + ppu/spu GCC, PSL1GHT and its tools) are
  downloaded straight from the registry, each checked against its SHA-256 digest, and imported
  as a WSL distro of its own. NVIDIA's libCg.so (cgcomp's shader compiler) is added the same way.

  If WSL itself is missing, Windows' own installer is started (administrator prompt) and a
  restart is needed before running again.
#>
param(
    [string]$Distro = 'CharlieMurderPS3',
    [string]$Home_ = "$env:LOCALAPPDATA\CharlieMurderPS3"
)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'   # Invoke-WebRequest is many times slower with the progress bar

$Image = 'hldtux/ps3dev'
# linux/amd64 manifest of hldtux/ps3dev:latest as pulled on 2026-12-13 (see ps3/toolchain/install-toolchain.sh)
$Layers = @(
    @{ Digest = 'sha256:6310eb16bf4251731feab01e8f633bf5e2d75a657ccad97f420b1f83cce457be'; What = 'Debian base (30 MB)' },
    @{ Digest = 'sha256:ce6d0fef9e38dd88194d292efc58f1880cc6f9aef1aa0b659c16b7b47453e326'; What = 'build tools (210 MB)' },
    @{ Digest = 'sha256:8c1a2eae874c77832f27e92ab8d24457cd2b0fbba7a3fac273a7cad6cafa534c'; What = 'PS3 toolchain (243 MB)' }
)
$CgUrl = 'https://developer.download.nvidia.com/cg/Cg_3.1/Cg-3.1_April2012_x86_64.tgz'
$CgSha = 'e8ff01e6cc38d1b3fd56a083f5860737dbd2f319a39037528fb1a74a89ae9878'

function Say($m) { Write-Host "  $m" }
function WslPath($p) { return '/mnt/' + $p.Substring(0, 1).ToLower() + ($p.Substring(2) -replace '\\', '/') }
function Distros { return @((wsl.exe --list --quiet 2>$null) -replace "`0", '' | Where-Object { $_.Trim() } | ForEach-Object { $_.Trim() }) }
function Check-Sha($file, $hex) {
    $h = (Get-FileHash $file -Algorithm SHA256).Hash.ToLower()
    if ($h -ne $hex) { Remove-Item $file -Force; throw "checksum mismatch for $file (got $h)" }
}

# ---- WSL itself
$wslOk = $false
if (Get-Command wsl.exe -ErrorAction SilentlyContinue) {
    wsl.exe --status *> $null
    $wslOk = ($LASTEXITCODE -eq 0)
}
if (-not $wslOk) {
    Write-Host ''
    Write-Host 'WSL (Windows Subsystem for Linux) is not installed. It is needed to run the PS3 compiler.'
    Write-Host 'Windows will now ask for administrator rights to install it.'
    Start-Process wsl.exe -ArgumentList '--install --no-distribution' -Verb RunAs -Wait
    Write-Host ''
    Write-Host 'Restart your PC, then drag your game onto "Make Charlie Murder PKG.bat" again.'
    exit 3
}

# ---- already set up?
if ((Distros) -contains $Distro) {
    wsl.exe -d $Distro -u root -- test -x /usr/local/ps3dev/bin/pkg -a -s /usr/local/ps3dev/cg/lib64/libCg.so
    if ($LASTEXITCODE -eq 0) { Say "PS3 toolchain ready (WSL distro $Distro)"; exit 0 }
    Say "WSL distro $Distro is incomplete: setting it up again"
    wsl.exe --unregister $Distro | Out-Null
}

Write-Host 'Setting up the PS3 toolchain (first run only, about 500 MB to download)...'
$dl = Join-Path $Home_ 'downloads'
New-Item -ItemType Directory -Force $dl | Out-Null

$tok = (Invoke-RestMethod "https://auth.docker.io/token?service=registry.docker.io&scope=repository:${Image}:pull").token
$files = @()
foreach ($l in $Layers) {
    $hex = $l.Digest.Substring(7)
    $f = Join-Path $dl "$hex.tgz"
    if (-not (Test-Path $f) -or (Get-FileHash $f -Algorithm SHA256).Hash.ToLower() -ne $hex) {
        Say "downloading $($l.What)"
        Invoke-WebRequest -UseBasicParsing -Headers @{ Authorization = "Bearer $tok" } -OutFile $f `
            "https://registry-1.docker.io/v2/$Image/blobs/$($l.Digest)"
        Check-Sha $f $hex
    }
    $files += $f
}
$cg = Join-Path $dl 'Cg-3.1_April2012_x86_64.tgz'
if (-not (Test-Path $cg) -or (Get-FileHash $cg -Algorithm SHA256).Hash.ToLower() -ne $CgSha) {
    Say 'downloading NVIDIA Cg 3.1 (shader compiler library)'
    Invoke-WebRequest -UseBasicParsing -OutFile $cg $CgUrl
    Check-Sha $cg $CgSha
}

$root = Join-Path $Home_ 'wsl'
New-Item -ItemType Directory -Force $root | Out-Null
Say "creating WSL distro $Distro"
wsl.exe --import $Distro $root $files[0] *> "$Home_\wsl-import.log"
if ($LASTEXITCODE) {
    # no virtualization (WSL2 cannot start): WSL1 needs none, and is what the builder is tested on
    Say 'WSL2 is not available here: using WSL1'
    wsl.exe --unregister $Distro *> $null
    wsl.exe --import $Distro $root $files[0] --version 1
    if ($LASTEXITCODE) { throw "wsl --import failed ($LASTEXITCODE); see $Home_\wsl-import.log" }
}

foreach ($f in $files[1..($files.Count - 1)]) {
    Say "unpacking $(Split-Path $f -Leaf)"
    wsl.exe -d $Distro -u root -- tar -xzf (WslPath $f) -C /
    if ($LASTEXITCODE) { throw "unpacking $f failed" }
}
# OCI whiteouts (none expected in these layers, but never leave one behind)
wsl.exe -d $Distro -u root -- sh -c 'find / -xdev -name ".wh.*" -delete 2>/dev/null; true'
wsl.exe -d $Distro -u root -- sh -c ("mkdir -p /tmp/cg /usr/local/ps3dev/cg/lib64 && tar -xzf '" + (WslPath $cg) + "' -C /tmp/cg ./usr/lib64/libCg.so && cp /tmp/cg/usr/lib64/libCg.so /usr/local/ps3dev/cg/lib64/ && rm -rf /tmp/cg")
if ($LASTEXITCODE) { throw 'installing libCg.so failed' }

$ver = wsl.exe -d $Distro -u root -- /usr/local/ps3dev/ppu/bin/ppu-gcc --version
if ($LASTEXITCODE) { throw 'the PS3 compiler does not run in the new distro' }
Say ($ver | Select-Object -First 1)
Say "PS3 toolchain ready (WSL distro $Distro). The downloads in $dl can be deleted."
exit 0

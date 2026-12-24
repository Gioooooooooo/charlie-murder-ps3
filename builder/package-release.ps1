<#
.SYNOPSIS
  Assembles the PKG builder release zip (developer side; needs the .NET 9 SDK).

.DESCRIPTION
  dist\CharlieMurderPS3-PKG-Builder\
    Make Charlie Murder PKG.bat   drag the game onto it
    README.txt, LICENSE
    builder\  build-pkg.ps1, setup-wsl.ps1, python\ (embeddable CPython),
              bin\ (cil2c.exe self-contained, Cil2C.Corlib.dll, Cil2C.Xna.dll)
    tools\, content\              package extraction, content conversion and effect programs (Python)
    runtime\, xna\native\, ps3\   sources the PS3 build compiles
    web\                          sources and script of the build for the browser (-Target web, with the CellLink Game Builder)
  No game data: the builder works from the user's own copy.
#>
param(
    [string]$Out = '',
    [string]$PythonVersion = '3.13.14',
    [string]$PythonSha256 = '90b4e5b9898b72d744650524bff92377c367f44bd5fbd09e3148656c080ad907'      # of that version's zip; its programs are signed by the PSF
)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$repo = Split-Path -Parent $PSScriptRoot
if (-not $Out) { $Out = "$repo\dist" }
$name = 'CharlieMurderPS3-PKG-Builder'
$dst = "$Out\$name"
if (Test-Path $dst) { Remove-Item -Recurse -Force $dst }
New-Item -ItemType Directory -Force "$dst\builder\bin" | Out-Null

Write-Host '== cil2c (self-contained single file)'
dotnet publish "$repo\compiler\Cil2C\Cil2C.csproj" -c Release -r win-x64 --self-contained `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none `
    -o "$Out\obj\cil2c" --nologo -v q
if ($LASTEXITCODE) { throw 'cil2c publish failed' }
Copy-Item "$Out\obj\cil2c\cil2c.exe" "$dst\builder\bin\"

Write-Host '== corlib and XNA layer'
dotnet build "$repo\xna\Xna\Cil2C.Xna.csproj" -c Release -o "$Out\obj\xna" --nologo -v q
if ($LASTEXITCODE) { throw 'XNA layer build failed' }
Copy-Item "$Out\obj\xna\Cil2C.Xna.dll", "$Out\obj\xna\Cil2C.Corlib.dll" "$dst\builder\bin\"

Write-Host "== embeddable Python $PythonVersion"
$pyZip = "$Out\obj\python-$PythonVersion-embed-amd64.zip"
if (-not (Test-Path $pyZip)) {
    Invoke-WebRequest -UseBasicParsing -OutFile $pyZip "https://www.python.org/ftp/python/$PythonVersion/python-$PythonVersion-embed-amd64.zip"
}
$sha = (Get-FileHash $pyZip -Algorithm SHA256).Hash.ToLower()
if ($sha -ne $PythonSha256) { Remove-Item $pyZip; throw "python-$PythonVersion-embed-amd64.zip is not the expected file (sha256 $sha)" }
Expand-Archive $pyZip "$dst\builder\python"
Write-Host "   sha256 ${sha}: OK"

Write-Host '== sources'
function Put($rel) {
    $s = Join-Path $repo $rel
    $d = Join-Path $dst $rel
    if (Test-Path $s -PathType Container) {
        robocopy $s $d /E /NJH /NJS /NFL /NDL /NP /XD __pycache__ /XF *.pyc | Out-Null
    } else {
        New-Item -ItemType Directory -Force (Split-Path -Parent $d) | Out-Null
        Copy-Item $s $d
    }
}
'builder\build-pkg.ps1', 'builder\setup-wsl.ps1',
'tools\extract_package.py', 'tools\stfs_extract.py', 'tools\convert_content.py', 'tools\build_effects.py',
'web\build.py', 'web\charlie_web.c', 'web\charlie_web.h', 'web\cmaudio_web.c', 'web\cmgfx_web.c', 'web\net_web.c',
'content', 'runtime', 'ps3\build_game.sh', 'ps3\charlie',
'xna\native\xna_native.c', 'xna\native\xna_native.h', 'xna\native\xna_net.c', 'xna\native\xna_crypto.c', 'xna\native\xna_crypto.h', 'xna\native\xna_celllink.c', 'xna\native\xna_celllink.h', 'xna\native\monocypher', 'xna\native\xbox_pad.c', 'xna\native\xbox_pad.h',
'xna\native\rsx', 'xna\native\audio', 'LICENSE' | ForEach-Object { Put $_ }
Copy-Item "$PSScriptRoot\Make Charlie Murder PKG.bat" $dst
Copy-Item "$PSScriptRoot\README.txt" $dst

# bash and make read these on Linux: LF line endings whatever git did on checkout
Get-ChildItem $dst -Recurse -File -Include *.sh, Makefile | ForEach-Object {
    $t = [IO.File]::ReadAllText($_.FullName) -replace "`r`n", "`n"
    [IO.File]::WriteAllText($_.FullName, $t)
}

# never ship game data: fail if anything game-like slipped in, or anything from a folder made for the browser
$bad = @(Get-ChildItem $dst -Recurse -File -Include *.xex, *.xnb, *.xwb, *.xsb, *.xgs, *.rsxt, *.cmwb, *.img, *.pkg, *.wasm, *.glsl, *.params, game*.c, game.h, charlie.js, celllink-web*) +
       @(Get-ChildItem $dst -Recurse -File | Where-Object { $_.FullName.Substring($dst.Length) -match '\\Web Games\\| \(Web\)\\' })
if ($bad) { throw "game data in the release: $($bad.FullName -join ', ')" }

$zip = "$Out\$name.zip"
Remove-Item $zip -ErrorAction SilentlyContinue
Compress-Archive -Path $dst -DestinationPath $zip -CompressionLevel Optimal
Write-Host ("== {0} ({1:N1} MB)" -f $zip, ((Get-Item $zip).Length / 1MB))

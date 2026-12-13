<#
.SYNOPSIS
  Runs one cil2c test program on the PS3 (in RPCS3) and diffs its TTY output with .NET's.

.DESCRIPTION
  1. needs tests\cil2c\run_tests.py to have built the test (tests\cil2c\build\tests\<Test>.release\)
  2. cil2c -> ps3\cil2c-smoke\generated\program.c; copies runtime\ to generated\runtime
  3. ps3\build.ps1 (ppu-gcc + PSL1GHT) -> ps3\build\cil2c-smoke\cil2c-smoke.elf
  4. boots the ELF in RPCS3 (--no-gui, ps3\rpcs3-homebrew.yml), waits for the end marker
     the runtime prints on the PPU ("cil2c: exit code N"), then stops that RPCS3 process
  5. compares the TTY output with expected.txt from the .NET run (line endings normalised)

.EXAMPLE
  .\ps3\cil2c-smoke\run.ps1 -Test 02_int_arith
#>
param(
    [string]$Test = '02_int_arith',
    [string]$Rpcs3 = "$env:USERPROFILE\Desktop\rpcs3\rpcs3.exe",
    [int]$TimeoutSec = 180,
    [switch]$NoBuild
)
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$repo = (Resolve-Path (Join-Path $here '..\..')).Path
$tdir = Join-Path $repo "tests\cil2c\build\tests\$Test.release"
$dll = Join-Path $tdir "$Test.dll"
$cil2c = Join-Path $repo 'tests\cil2c\build\cil2c-bin\cil2c.dll'
$corlib = Join-Path $repo 'tests\cil2c\build\corlib-bin\Cil2C.Corlib.dll'
foreach ($f in $dll, $cil2c, $corlib) { if (-not (Test-Path $f)) { throw "missing $f (run tests\cil2c\run_tests.py first)" } }

$gen = Join-Path $here 'generated'
if (-not $NoBuild) {
    if (Test-Path $gen) { Remove-Item -Recurse -Force $gen }
    New-Item -ItemType Directory -Force $gen | Out-Null
    & dotnet $cil2c -o (Join-Path $gen 'program.c') $dll $corlib
    if ($LASTEXITCODE -ne 0) { throw "cil2c failed" }
    Copy-Item -Recurse (Join-Path $repo 'runtime') (Join-Path $gen 'runtime')
    Get-ChildItem -Recurse (Join-Path $gen 'runtime') | Where-Object { $_.Name -like '*.backup-*' } | Remove-Item -Force
    & (Join-Path $here '..\build.ps1')
}
$elf = Join-Path $repo 'ps3\build\cil2c-smoke\cil2c-smoke.elf'
if (-not (Test-Path $elf)) { throw "no ELF at $elf" }

# RPCS3 writes one TTY.log; another RPCS3 instance (another program being tested) would
# collide with this run, so wait until none is running.
$waitUntil = (Get-Date).AddSeconds(900)
while (Get-Process rpcs3 -ErrorAction SilentlyContinue) {
    if ((Get-Date) -gt $waitUntil) { throw "another RPCS3 instance is still running" }
    Start-Sleep -Seconds 5
}
$tty = Join-Path (Split-Path $Rpcs3) 'log\TTY.log'
if (Test-Path $tty) { Remove-Item -Force $tty -ErrorAction SilentlyContinue }
$cfg = Join-Path $repo 'ps3\rpcs3-homebrew.yml'
$p = Start-Process -FilePath $Rpcs3 -ArgumentList @('--no-gui', '--config', "`"$cfg`"", "`"$elf`"") -WorkingDirectory (Split-Path $Rpcs3) -PassThru
$marker = 'cil2c: exit code '
$deadline = (Get-Date).AddSeconds($TimeoutSec)
$out = ''
while ((Get-Date) -lt $deadline) {
    Start-Sleep -Milliseconds 500
    if (Test-Path $tty) {
        try { $out = [IO.File]::ReadAllText($tty) } catch { }
        if ($out.Contains($marker)) { Start-Sleep -Milliseconds 300; $out = [IO.File]::ReadAllText($tty); break }
    }
    if ($p.HasExited) { break }
}
if (-not $p.HasExited) { Stop-Process -Id $p.Id -Force }
$out = $out.Replace("`r", "")
New-Item -ItemType Directory -Force $gen | Out-Null
[IO.File]::WriteAllText((Join-Path $gen "tty-$Test.txt"), $out)
$i = $out.IndexOf($marker)
if ($i -lt 0) { Write-Output $out; Write-Output "PS3 FAIL $Test (no end marker in TTY.log: timeout or crash)"; exit 1 }
$rest = $out.Substring($i + $marker.Length)
$nl = $rest.IndexOf("`n"); if ($nl -lt 0) { $nl = $rest.Length }
$code = $rest.Substring(0, $nl)
$actual = $out.Substring(0, $i)
$expected = ([IO.File]::ReadAllText((Join-Path $tdir 'expected.txt'))).Replace("`r", "")
if ($actual -eq $expected) {
    Write-Output "PS3 PASS $Test ($(($actual -split "`n").Count - 1) lines identical to .NET, exit code $code)"
} else {
    $a = $expected -split "`n"; $b = $actual -split "`n"
    for ($k = 0; $k -lt [Math]::Max($a.Count, $b.Count); $k++) {
        if ($k -ge $a.Count -or $k -ge $b.Count -or $a[$k] -ne $b[$k]) {
            Write-Output "first difference at line $($k + 1):"
            Write-Output "  dotnet: $(if ($k -lt $a.Count) { $a[$k] } else { '<end>' })"
            Write-Output "  ps3   : $(if ($k -lt $b.Count) { $b[$k] } else { '<end>' })"
            break
        }
    }
    Write-Output "PS3 FAIL $Test"
    exit 1
}

<#
.SYNOPSIS
  Saves a PNG of a top-level window (by process name) with PrintWindow, which also works when
  the window is covered or the screen is locked. Used for RPCS3 proof screenshots.
.EXAMPLE
  .\tools\capture_window.ps1 -Process rpcs3 -Out shot.png
#>
param([string]$Process = 'rpcs3', [string]$TitleMatch = 'FPS', [Parameter(Mandatory = $true)][string]$Out)
Add-Type -AssemblyName System.Drawing
Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class Win32Capture {
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);
    public delegate bool EnumProc(IntPtr h, IntPtr p);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc f, IntPtr p);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, System.Text.StringBuilder s, int n);
}
'@
[void][Win32Capture]::SetProcessDPIAware()   # window rectangles in physical pixels
$pids = @(Get-Process $Process -ErrorAction Stop | ForEach-Object Id)
$found = [IntPtr]::Zero
$cb = [Win32Capture+EnumProc]{
    param($h, $p)
    $wpid = 0
    [void][Win32Capture]::GetWindowThreadProcessId($h, [ref]$wpid)
    if ($pids -contains [int]$wpid -and [Win32Capture]::IsWindowVisible($h)) {
        $sb = New-Object System.Text.StringBuilder 512
        [void][Win32Capture]::GetWindowText($h, $sb, 512)
        if ($sb.ToString() -match $TitleMatch) { $script:found = $h; return $false }
    }
    return $true
}
[void][Win32Capture]::EnumWindows($cb, [IntPtr]::Zero)
if ($found -eq [IntPtr]::Zero) { throw "no visible window of $Process with a title matching '$TitleMatch'" }
$r = New-Object Win32Capture+RECT
[void][Win32Capture]::GetWindowRect($found, [ref]$r)
$w = $r.Right - $r.Left; $h = $r.Bottom - $r.Top
$bmp = New-Object System.Drawing.Bitmap $w, $h
$g = [System.Drawing.Graphics]::FromImage($bmp)
$hdc = $g.GetHdc()
[void][Win32Capture]::PrintWindow($found, $hdc, 2)   # PW_RENDERFULLCONTENT
$g.ReleaseHdc($hdc); $g.Dispose()
$bmp.Save($Out, [System.Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
Write-Output "saved $Out ($w x $h)"

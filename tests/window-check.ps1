<#
Opens every window of LocalSend Drop at many sizes and scalings, checks that each is whole and readable, and saves a picture
of each. Look at the pictures before a release.

  tests\window-check.ps1          pretend screens, 1366x768 to 4K at 100 to 300%. Changes nothing in Windows. About a minute.
  tests\window-check.ps1 -Real    the real monitors at different scalings, and Windows text size 225%. About a minute.
  tests\window-check.ps1 -Live    windows that stay open while the scaling changes. About half a minute.

-Real and -Live change the display scaling and text size of Windows and put them back at the end, also when they are stopped.
Your own LocalSend Drop settings are not touched. The exit code is the number of runs with a fault.
#>
param([switch]$Real, [switch]$Live, [string]$Exe = "", [string]$Out = "", [string]$Restore = "", [int]$After = 0)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$access = 'HKCU:\Software\Microsoft\Accessibility'

Add-Type -TypeDefinition @'
using System; using System.Collections.Generic; using System.Runtime.InteropServices;
public static class DisplayScale {
  [StructLayout(LayoutKind.Sequential)] public struct LUID { public uint Low; public int High; }
  [StructLayout(LayoutKind.Sequential)] public struct SRC { public LUID adapterId; public uint id; public uint modeInfoIdx; public uint statusFlags; }
  [StructLayout(LayoutKind.Sequential)] public struct RAT { public uint n, d; }
  [StructLayout(LayoutKind.Sequential)] public struct TGT { public LUID adapterId; public uint id; public uint modeInfoIdx; public uint tech; public uint rot; public uint scaling; public RAT refresh; public uint scan; public int avail; public uint statusFlags; }
  [StructLayout(LayoutKind.Sequential)] public struct PATH { public SRC src; public TGT tgt; public uint flags; }
  [StructLayout(LayoutKind.Sequential, Size = 64)] public struct MODE { public uint a; }
  [StructLayout(LayoutKind.Sequential)] public struct HDR { public int type; public uint size; public LUID adapterId; public uint id; }
  [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] public struct NAME { public HDR h; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string gdi; }
  [StructLayout(LayoutKind.Sequential)] public struct GETS { public HDR h; public int min, cur, max; }
  [StructLayout(LayoutKind.Sequential)] public struct SETS { public HDR h; public int rel; }
  [DllImport("user32.dll")] static extern int GetDisplayConfigBufferSizes(uint f, out uint p, out uint m);
  [DllImport("user32.dll")] static extern int QueryDisplayConfig(uint f, ref uint p, [Out] PATH[] ps, ref uint m, [Out] MODE[] ms, IntPtr t);
  [DllImport("user32.dll")] static extern int DisplayConfigGetDeviceInfo(ref NAME n);
  [DllImport("user32.dll")] static extern int DisplayConfigGetDeviceInfo(ref GETS n);
  [DllImport("user32.dll")] static extern int DisplayConfigSetDeviceInfo(ref SETS n);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SendMessageTimeout(IntPtr h, int msg, IntPtr w, string l, int flags, int ms, out IntPtr r);
  public static void TellEveryone() { IntPtr r; SendMessageTimeout((IntPtr)0xffff, 0x1A, IntPtr.Zero, "Accessibility", 2, 1000, out r); }
  static readonly int[] V = { 100,125,150,175,200,225,250,300,350,400,450,500 };
  static IEnumerable<PATH> Paths() {
    uint p, m; GetDisplayConfigBufferSizes(2, out p, out m); var ps = new PATH[p]; var ms = new MODE[m];
    int r = QueryDisplayConfig(2, ref p, ps, ref m, ms, IntPtr.Zero); if (r != 0) throw new Exception("QueryDisplayConfig " + r);
    for (int i = 0; i < p; i++) yield return ps[i];
  }
  static string Gdi(PATH p) { var n = new NAME(); n.h.type = 1; n.h.size = (uint)Marshal.SizeOf(typeof(NAME)); n.h.adapterId = p.src.adapterId; n.h.id = p.src.id; DisplayConfigGetDeviceInfo(ref n); return n.gdi; }
  static GETS Get(PATH p) { var g = new GETS(); g.h.type = -3; g.h.size = (uint)Marshal.SizeOf(typeof(GETS)); g.h.adapterId = p.src.adapterId; g.h.id = p.src.id; int r = DisplayConfigGetDeviceInfo(ref g); if (r != 0) throw new Exception("get " + r); return g; }
  public static string[] Now() { var l = new List<string>(); foreach (var p in Paths()) { var g = Get(p); l.Add(Gdi(p) + "=" + V[g.cur - g.min]); } return l.ToArray(); }
  public static int Set(string gdi, int percent) { foreach (var p in Paths()) if (Gdi(p) == gdi) { var g = Get(p); int i = Array.IndexOf(V, percent); if (i < 0 || i > g.max - g.min) throw new Exception(percent + "% is not offered on " + gdi);
      var s = new SETS(); s.h.type = -4; s.h.size = (uint)Marshal.SizeOf(typeof(SETS)); s.h.adapterId = p.src.adapterId; s.h.id = p.src.id; s.rel = i + g.min; return DisplayConfigSetDeviceInfo(ref s); } throw new Exception("no monitor " + gdi); }
}
'@

function Get-TextSize { $v = (Get-ItemProperty $access -ErrorAction SilentlyContinue).TextScaleFactor; if ($null -eq $v) { 'none' } else { $v } }
function Set-TextSize($v) {
    if ("$v" -eq "$(Get-TextSize)") { return }
    if ("$v" -eq 'none') { Remove-ItemProperty $access TextScaleFactor -ErrorAction SilentlyContinue }
    else { if (-not (Test-Path $access)) { New-Item $access | Out-Null }; Set-ItemProperty $access TextScaleFactor ([int]$v) -Type DWord }
    [DisplayScale]::TellEveryone()
}
function Set-Scaling([string[]]$wanted) {
    $changed = $false
    foreach ($x in $wanted) {
        if ([DisplayScale]::Now() -contains $x) { continue }
        $a = $x.Split('=')
        [void][DisplayScale]::Set($a[0], [int]$a[1]); $changed = $true
    }
    if ($changed) { Start-Sleep -Milliseconds 1500 }
}
function Restore-Windows($state) { Set-Scaling $state.Scaling; Set-TextSize $state.Text }

# The safety net: a second copy waits until the first has ended, however it ended, and puts Windows back.
if ($Restore) {
    Wait-Process -Id $After -ErrorAction SilentlyContinue
    Restore-Windows (Get-Content $Restore -Raw | ConvertFrom-Json)
    return
}

if (-not $Exe) {
    $Exe = Join-Path $root 'bin\Debug\net9.0-windows10.0.19041.0\win-x64\LocalSendDrop.exe'
    dotnet build (Join-Path $root 'LocalSendDrop.csproj') -c Debug -v q -nologo | Select-String ' error ' | ForEach-Object { throw $_ }
}
if (-not $Out) { $Out = Join-Path $env:TEMP "localsend-drop-window-check\$(Get-Date -Format yyyyMMdd-HHmmss)" }
New-Item -ItemType Directory -Force $Out | Out-Null
$script:bad = 0

function Start-Check([string]$name, [string]$mode) {
    $dir = Join-Path $Out $name
    New-Item -ItemType Directory -Force $dir | Out-Null
    $line = '--window-check "' + $dir + '"'
    if ($mode) { $line += " $mode" }
    Start-Process $Exe $line -PassThru
}
function Complete-Check([string]$name, $process) {
    [void]$process.Handle   # or the exit code is lost
    if (-not $process.WaitForExit(150000)) { $process.Kill(); "$name : FAIL  still running after 150 s"; $script:bad++; return }
    if ($process.ExitCode -ne 0) { $script:bad++ }
    Get-Content (Join-Path $Out "$name\result.txt") -Encoding UTF8 | ForEach-Object { "$name : $_" }
}

if ($Real -or $Live) {
    $state = @{ Scaling = @([DisplayScale]::Now()); Text = "$(Get-TextSize)" }
    "Windows now: scaling $($state.Scaling -join ', '), text size $($state.Text)"
    $file = Join-Path $Out 'windows-before.json'
    $state | ConvertTo-Json | Out-File $file -Encoding utf8
    Start-Process powershell -WindowStyle Hidden -ArgumentList '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$PSCommandPath`"", '-Restore', "`"$file`"", '-After', $PID
    Add-Type -AssemblyName System.Windows.Forms
    $main = [System.Windows.Forms.Screen]::PrimaryScreen.DeviceName
    $all = $state.Scaling | ForEach-Object { $_.Split('=')[0] }
    function Get-Scaling($mainAt, $othersAt) { $all | ForEach-Object { if ($_ -eq $main) { "$_=$mainAt" } else { "$_=$othersAt" } } }
    try {
        if ($Real) {
            foreach ($pair in @(@(150, 100), @(100, 150), @(300, 300))) {
                Set-Scaling (Get-Scaling $pair[0] $pair[1])
                $name = "main $($pair[0]), others $($pair[1])"
                Complete-Check $name (Start-Check $name 'real')
            }
            Set-Scaling $state.Scaling
            Set-TextSize 225
            Complete-Check 'text size 225' (Start-Check 'text size 225' 'real')
        }
        if ($Live) {
            $p = Start-Check 'live' 'live'
            Start-Sleep -Milliseconds 5000
            foreach ($pair in @(@(100, 150), @(100, 200), @(200, 100))) { Set-Scaling (Get-Scaling $pair[0] $pair[1]); Start-Sleep -Milliseconds 3000 }
            Set-Scaling $state.Scaling
            Complete-Check 'live' $p
        }
    }
    finally {
        Restore-Windows $state
        "Windows put back: scaling $([DisplayScale]::Now() -join ', '), text size $(Get-TextSize)"
    }
}
else { Complete-Check 'pretend' (Start-Check 'pretend' '') }

"Pictures: $Out"
exit $script:bad

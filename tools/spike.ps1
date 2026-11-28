# Thử gắn thanh MExplorer vào cửa sổ Explorer thật, chụp ảnh trước / sau (in ra log dạng base64).
param([string]$Dll)
$ErrorActionPreference = 'Continue'
Add-Type -AssemblyName System.Drawing
Add-Type @"
using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Collections.Generic;
public static class W {
  public delegate bool EnumProc(IntPtr h, IntPtr l);
  [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc cb, IntPtr l);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetClassName(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
  [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)] public static extern IntPtr LoadLibraryW(string p);
  [DllImport("kernel32.dll")] public static extern IntPtr GetProcAddress(IntPtr m, string n);
  [DllImport("user32.dll", SetLastError=true)] public static extern IntPtr SetWindowsHookEx(int id, IntPtr fn, IntPtr mod, uint tid);
  [DllImport("user32.dll")] public static extern bool UnhookWindowsHookEx(IntPtr h);
  [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
  [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint f);
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
  [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int c);
  [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
  public static List<IntPtr> Frames() {
    var list = new List<IntPtr>();
    EnumWindows((h, l) => { var sb = new StringBuilder(64); GetClassName(h, sb, 64); if (sb.ToString() == "CabinetWClass" && IsWindowVisible(h)) list.Add(h); return true; }, IntPtr.Zero);
    return list;
  }
}
"@

function Shot([IntPtr]$h, [string]$label) {
  [W]::ShowWindow($h, 9) | Out-Null
  [W]::SetWindowPos($h, [IntPtr](-1), 0, 0, 0, 0, 0x3) | Out-Null   # tạm để trên cùng
  [W]::SetForegroundWindow($h) | Out-Null
  Start-Sleep -Milliseconds 800
  $r = New-Object W+RECT; [W]::GetWindowRect($h, [ref]$r) | Out-Null
  $w = $r.R - $r.L; $hh = [Math]::Min(420, $r.B - $r.T)
  $bmp = New-Object System.Drawing.Bitmap $w, $hh
  $g = [System.Drawing.Graphics]::FromImage($bmp); $g.CopyFromScreen($r.L, $r.T, 0, 0, $bmp.Size); $g.Dispose()
  $sw = 900; $sh = [int]($hh * $sw / $w)
  $small = New-Object System.Drawing.Bitmap $bmp, $sw, $sh
  $codec = [System.Drawing.Imaging.ImageCodecInfo]::GetImageEncoders() | Where-Object MimeType -eq 'image/jpeg'
  $ep = New-Object System.Drawing.Imaging.EncoderParameters 1
  $ep.Param[0] = New-Object System.Drawing.Imaging.EncoderParameter ([System.Drawing.Imaging.Encoder]::Quality), 55L
  $ms = New-Object System.IO.MemoryStream; $small.Save($ms, $codec, $ep)
  Write-Host "-----IMG $label BEGIN ($($r.L),$($r.T) ${w}x$($r.B - $r.T))-----"
  Write-Host ([Convert]::ToBase64String($ms.ToArray()))
  Write-Host "-----IMG $label END-----"
  [W]::SetWindowPos($h, [IntPtr](-2), 0, 0, 0, 0, 0x3) | Out-Null
}

Start-Process explorer.exe -ArgumentList 'C:\Windows'
$h = [IntPtr]::Zero
for ($i = 0; $i -lt 30 -and $h -eq [IntPtr]::Zero; $i++) { Start-Sleep -Milliseconds 500; $f = [W]::Frames(); if ($f.Count) { $h = $f[0] } }
if ($h -eq [IntPtr]::Zero) { Write-Host 'NO EXPLORER WINDOW'; exit 0 }
[W]::SetWindowPos($h, [IntPtr]::Zero, 40, 40, 1100, 700, 0x4) | Out-Null
Start-Sleep -Seconds 2
Shot $h 'before'

Write-Host "dll path: $Dll exists=$(Test-Path $Dll)"
$mod = [W]::LoadLibraryW($Dll); $err = [Runtime.InteropServices.Marshal]::GetLastWin32Error(); Write-Host "LoadLibrary=$mod err=$err"
$fn = [W]::GetProcAddress($mod, 'MxGetMsgProc')
$pid0 = 0; $tid = [W]::GetWindowThreadProcessId($h, [ref]$pid0)
$hook = [W]::SetWindowsHookEx(3, $fn, $mod, $tid); Write-Host "hookErr=$([Runtime.InteropServices.Marshal]::GetLastWin32Error())"
Write-Host "dll=$mod fn=$fn tid=$tid hook=$hook"
[W]::PostMessage($h, 0, [IntPtr]::Zero, [IntPtr]::Zero) | Out-Null
Start-Sleep -Seconds 3
Shot $h 'after'
[W]::ShowWindow($h, 3) | Out-Null; Start-Sleep -Seconds 2
Shot $h 'maximized'
[W]::ShowWindow($h, 9) | Out-Null; Start-Sleep -Seconds 1
[W]::SetWindowPos($h, [IntPtr]::Zero, 60, 60, 900, 600, 0x4) | Out-Null; Start-Sleep -Seconds 1
Shot $h 'resized'
[W]::UnhookWindowsHookEx($hook) | Out-Null
$log = Join-Path $env:APPDATA 'MExplorer\hook.log'
if (Test-Path $log) { Get-Content $log } else { Write-Host 'no hook log' }
